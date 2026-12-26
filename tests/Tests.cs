using System.Text.RegularExpressions;
using BrainyCleaner.App;
using BrainyCleaner.Core;
using Microsoft.Win32;

/// <summary>윈도우(또는 Wine)에서 실행하는 통합 테스트. 레지스트리와 임시 폴더를 실제로 바꾸므로 버려도 되는 환경에서만 실행한다.</summary>
internal static class Tests
{
    private static int _fail, _ok;
    private static void Is(bool ok, string what) { if (ok) _ok++; else { _fail++; Console.WriteLine("FAIL " + what); } }
    private static void Eq<T>(T want, T got, string what) => Is(EqualityComparer<T>.Default.Equals(want, got), $"{what}: want <{want}> got <{got}>");
    private static void Throws<E>(Action a, string what) where E : Exception { try { a(); Is(false, what); } catch (E) { _ok++; } }

    [STAThread]
    private static int Main(string[] args)
    {
        if (!args.Contains("--i-know-this-changes-the-system")) { Console.WriteLine("버려도 되는 환경에서 --i-know-this-changes-the-system 을 붙여 실행하세요."); return 2; }
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        foreach (var (n, t) in new (string, Action)[] { ("commands", Commands), ("regdata", RegData), ("paths", Paths), ("temp", Temp), ("history", History), ("registry", Registry_),
            ("startup", Startup_), ("services", Services_), ("large", Large), ("schedule", Schedule_), ("programs", Programs_), ("ui", Ui) })
        {
            try { t(); Console.WriteLine("done " + n); } catch (Exception e) { _fail++; Console.WriteLine($"FAIL {n} threw {e}"); }
        }
        Console.WriteLine($"{_ok} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }

    private static void Commands()
    {
        Eq(new Command(@"C:\Program Files\A\un.exe", "/x"), CommandLine.Split("\"C:\\Program Files\\A\\un.exe\" /x"), "quoted");
        Eq(new Command(@"C:\Program Files\A B\un.exe", "/S"), CommandLine.Split(@"C:\Program Files\A B\un.exe /S"), "unquoted with spaces");
        Eq(new Command(@"C:\a\un.exe", ""), CommandLine.Split(@"C:\a\un.exe"), "bare");
        Eq(new Command("rundll32", "x.dll,Foo"), CommandLine.Split("rundll32 x.dll,Foo"), "no extension");
        Eq(new Command("", ""), CommandLine.Split(null), "null");
        Eq(new Command(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), "/X{11111111-1111-1111-1111-111111111111}"),
            CommandLine.ForUninstall("MsiExec.exe /I{11111111-1111-1111-1111-111111111111}")!.Value, "msi change becomes remove");
        Is(CommandLine.ForUninstall("no-such-tool.exe /x") is null, "unknown bare name is refused");
        Is(CommandLine.ForUninstall(@"..\x.exe") is null, "relative path is refused");
        Is(AssistiveTech.Matches("NVDA") && AssistiveTech.Matches("센스리더 9.0") && !AssistiveTech.Matches("Notepad++", null), "assistive tech match");
        Eq("1.5 KB", Format.Bytes(1536), "bytes");
    }

    private static void RegData()
    {
        Eq("\"a\\\\b\\\"c\"", RegFileWriter.Data(RegistryValueKind.String, "a\\b\"c"), "string");
        Eq("dword:ffffffff", RegFileWriter.Data(RegistryValueKind.DWord, -1), "dword");
        Eq("hex(2):25,00,00,00", RegFileWriter.Data(RegistryValueKind.ExpandString, "%"), "expand");
        Eq("hex(7):61,00,00,00,00,00", RegFileWriter.Data(RegistryValueKind.MultiString, new[] { "a" }), "multi");
        Throws<IOException>(() => RegFileWriter.Data(RegistryValueKind.Unknown, new byte[1]), "unknown kind blocks deletion");
    }

    private static void Paths()
    {
        Eq(Presence.Exists, PathProbe.Check(@"%windir%\system32"), "windir");
        Eq(Presence.Missing, PathProbe.Check(@"C:\nope\a.exe"), "missing");
        foreach (var p in new[] { @"\\server\share\a.exe", @"Q:\gone\a.exe", "a.exe", "", null, @"C:\a*b", @"%NOPE%\a.exe" }) Eq(Presence.Unknown, PathProbe.Check(p), "unknown " + p);
    }

    private static string Make(string path, int daysOld = 0, int size = 10)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        var t = DateTime.Now.AddDays(-daysOld);
        File.SetCreationTime(path, t); File.SetLastWriteTime(path, t);
        return path;
    }

    private static string Fresh() { var d = Path.Combine(@"C:\bctest", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    private static void Temp()
    {
        Throws<InvalidOperationException>(() => TempCleaner.Clean(new("x-history", "", "", false, TimeSpan.Zero, () => [Fresh()]), default), "history without a name list is refused");
        var root = Fresh(); var outside = Fresh();
        var old = Make(root + @"\sub\old.tmp", 3); var fresh = Make(root + @"\sub\new.tmp"); var ro = Make(root + @"\ro.tmp", 3);
        var victim = Make(outside + @"\victim.txt", 30);
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var locked = Make(root + @"\locked.tmp", 3);
        var linked = false;
        try { Directory.CreateSymbolicLink(root + @"\link", outside); linked = (new DirectoryInfo(root + @"\link").Attributes & FileAttributes.ReparsePoint) != 0; } catch (IOException) { }
        Console.WriteLine("  symlink created: " + linked);
        var c = new TempCategory("t", "t", "", true, TimeSpan.FromDays(1), () => [root]);
        Is(TempCleaner.Scan(c, default).Files == 3, "scan counts only old files");
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = TempCleaner.Clean(c, default);
            Eq(2L, r.Files, "cleaned"); Eq(1L, r.Skipped, "locked skipped");
        }
        Is(!File.Exists(old) && !File.Exists(ro) && File.Exists(fresh) && File.Exists(locked), "right files remain");
        Is(File.Exists(victim), "link target untouched");
        Is(Directory.Exists(root), "root kept");
    }

    private static void History()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data\Profile 1");
        string[] gone = ["History", "History-journal", "Top Sites", "Visited Links"], kept = ["Bookmarks", "Login Data", "Cookies", @"Network\Cookies", "Preferences", @"Sub\History"];
        foreach (var f in gone.Concat(kept)) Make(Path.Combine(p, f));
        Make(Path.Combine(p, @"Cache\Cache_Data\f_1"));
        TempCleaner.Clean(TempCleaner.Categories.Single(c => c.Id == "chrome-history"), default);
        foreach (var f in gone) Is(!File.Exists(Path.Combine(p, f)), "deleted " + f);
        foreach (var f in kept) Is(File.Exists(Path.Combine(p, f)), "kept " + f);
        Is(File.Exists(Path.Combine(p, @"Cache\Cache_Data\f_1")), "history leaves cache");
        TempCleaner.Clean(TempCleaner.Categories.Single(c => c.Id == "chrome"), default);
        Is(!File.Exists(Path.Combine(p, @"Cache\Cache_Data\f_1")), "cache deleted");
        foreach (var f in kept) Is(File.Exists(Path.Combine(p, f)), "kept after cache " + f);
        Is(TempCleaner.Categories.Where(c => c.IsHistory || c.IsRecycleBin).All(c => !c.DefaultChecked), "irreversible personal data is opt-in");
    }

    private const string Un = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\", Un32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\", Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    private static void Registry_()
    {
        using var lm = Reg.Hive(Reg.Hklm); using var cu = Reg.Hive(Reg.Hkcu);
        void Put(string key, string name, string cmd, string? loc = null)
        {
            using var k = lm.CreateSubKey(key); k.SetValue("DisplayName", name); k.SetValue("UninstallString", cmd);
            if (loc is not null) k.SetValue("InstallLocation", loc);
        }
        Put(Un + "Dead", "죽은 프로그램", "\"C:\\gone\\un.exe\" /S");
        Put(Un32 + "Dead32", "Dead 32", @"C:\Program Files (x86)\gone app\un.exe");
        Put(Un + "Alive", "Alive", @"C:\gone\un.exe", @"C:\windows");
        Put(Un + "Usb", "On USB", @"Q:\app\un.exe");
        using (var k = lm.CreateSubKey(Un + @"Dead\Child"))
        {
            k.SetValue("", "기본"); k.SetValue("dw", 7); k.SetValue("qw", 5L, RegistryValueKind.QWord); k.SetValue("bin", new byte[] { 1, 255 });
            k.SetValue("exp", "%PATH%", RegistryValueKind.ExpandString); k.SetValue("multi", new[] { "한글", "b" }); k.SetValue("q\"\\n", "line1\r\nline2");
        }
        using (var k = cu.CreateSubKey(Run)) { k.SetValue("Ghost", @"C:\gone\ghost.exe -tray"); k.SetValue("Real", @"C:\windows\system32\notepad.exe"); }

        var all = RegistryCleaner.Scan();
        bool Has(string t) => all.Any(i => i.Title == t);
        Is(Has("죽은 프로그램") && Has("Dead 32") && Has("Ghost"), "finds dead entries");
        Is(!Has("Alive") && !Has("On USB") && !Has("Real"), "skips uncertain entries");

        var store = new BackupStore(Fresh());
        var pick = all.Where(i => i.Title is "죽은 프로그램" or "Dead 32" or "Ghost").ToList();
        var stale = new RegIssue("x", Reg.Hklm, Un + "Alive", null, "Alive", "x");
        var r = RegistryCleaner.Clean([.. pick, stale], store);
        Eq(3, r.Deleted, "deleted: " + string.Join("|", r.Failures)); Eq(1, r.Failures.Count, "stale selection refused");
        Is(lm.OpenSubKey(Un + "Dead") is null && lm.OpenSubKey(Un + "Alive") is not null, "keys after clean");
        using (var k = cu.OpenSubKey(Run)!) Is(k.GetValue("Ghost") is null && k.GetValue("Real") is not null, "values after clean");
        Eq(1, store.List().Count, "backup listed");

        BackupStore.Restore(r.BackupFile!);
        using (var k = lm.OpenSubKey(Un + @"Dead\Child")!)
        {
            Eq("기본", k.GetValue("") as string, "default"); Eq(7, (int)k.GetValue("dw")!, "dword"); Eq(5L, (long)k.GetValue("qw")!, "qword");
            Is(((byte[])k.GetValue("bin")!).SequenceEqual(new byte[] { 1, 255 }), "binary");
            Eq("%PATH%", k.GetValue("exp", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, "expand kept raw");
            Is(((string[])k.GetValue("multi")!).SequenceEqual(["한글", "b"]), "multi"); Eq("line1\r\nline2", k.GetValue("q\"\\n") as string, "odd name and newline");
        }
        Eq("Dead 32", lm.OpenSubKey(Un32 + "Dead32")?.GetValue("DisplayName") as string, "32-bit key restored");
        using (var k = cu.OpenSubKey(Run)!) Eq(@"C:\gone\ghost.exe -tray", k.GetValue("Ghost") as string, "run value restored");
    }

    private static void Startup_()
    {
        var i = Startup.List().Single(x => x.Name == "Real");
        Is(i.Enabled, "enabled by default");
        Startup.SetEnabled(i, false); Is(!Startup.List().Single(x => x.Name == "Real").Enabled, "disabled");
        Startup.SetEnabled(i, true); Is(Startup.List().Single(x => x.Name == "Real").Enabled, "enabled again");
    }

    private static void Services_()
    {
        var all = Services.List(); Is(all.Count > 3, "lists services");
        var store = new BackupStore(Fresh());
        Throws<InvalidOperationException>(() => Services.SetStart("Audiosrv", StartMode.Disabled, store), "audio is protected");
        Throws<InvalidOperationException>(() => Services.Stop("rpcss"), "rpcss is protected, any case");
        using (var p = System.Diagnostics.Process.Start("sc.exe", "create BcTest binPath= C:\\windows\\system32\\notepad.exe start= auto")!) p.WaitForExit();
        Eq(StartMode.Automatic, Services.ReadStart("BcTest"), "initial");
        Services.SetStart("BcTest", StartMode.Manual, store); Services.SetStart("BcTest", StartMode.Disabled, store);
        Eq(StartMode.Disabled, Services.ReadStart("BcTest"), "disabled");
        Services.RestoreStart("BcTest", store); Eq(StartMode.Automatic, Services.ReadStart("BcTest"), "restored to first original");
        Is(store.LoadServices().Count == 0, "record cleared");
    }

    private static void Large()
    {
        var r = Fresh(); var big = Make(r + @"\big.bin", 0, 5000); Make(r + @"\small.bin"); Make(r + @"\AppData\x.bin", 0, 9000);
        var sys = Make(r + @"\page.sys", 0, 9000); File.SetAttributes(sys, FileAttributes.System | FileAttributes.Hidden);
        var f = LargeFiles.Find(r, 1000, default);
        Is(f.Count == 1 && f[0].Path.EndsWith("big.bin"), "finds only the user's big file");
        Is(LargeFiles.IsExcluded(@"C:\Windows\System32") && LargeFiles.IsExcluded(@"c:\program files") && !LargeFiles.IsExcluded(@"C:\WindowsBackup"), "exclusions");
        Is(LargeFiles.Recycle(big, 0), "recycled");
    }

    private static void Schedule_()
    {
        foreach (var f in Enum.GetValues<Frequency>())
        {
            var x = System.Xml.Linq.XDocument.Parse(Scheduling.BuildXml(new(f, DayOfWeek.Monday, 15, 12, []), "S-1-5-18", @"C:\a & b\x.exe", new(2026, 1, 5)));
            Is(x.Descendants().Any(e => e.Name.LocalName == "Command" && e.Value == @"C:\a & b\x.exe"), "xml " + f);
        }
        Eq("매주 월요일 오후 12시", new Schedule(Frequency.Weekly, DayOfWeek.Monday, 1, 12, []).Describe(), "describe");
        Is(Scheduling.Allowed.All(c => !c.IsRecycleBin), "recycle bin never scheduled");
        var store = new BackupStore(Fresh());
        store.SaveSchedule(new(Frequency.Daily, DayOfWeek.Monday, 1, 3, ["wer"]));
        Scheduling.RunNow(store); Scheduling.RunNow(store);
        Eq(2, File.ReadAllLines(store.ScheduleLog).Length, "log lines");
    }

    private static void Programs_()
    {
        var l = Programs.List();
        Is(l.Any(p => p.Name == "Alive") && l.Any(p => p.Name == "Dead 32"), "lists 64 and 32 bit"); Is(Programs.StillInstalled(l[0]), "still installed");
    }

    /// <summary>화면낭독기가 읽을 이름, 겹치는 Alt 단축키, 키보드로 갈 수 없는 컨트롤을 점검한다.</summary>
    private static void Ui()
    {
        Program.Setup();
        using var form = new MainForm(new BackupStore(Fresh()), false);
        form.Show(); Application.DoEvents();
        var n = form.Pages.Count(); Eq(8, n, "tabs");
        foreach (var page in form.Pages)
        {
            ((TabControl)page.Parent!).SelectedTab = page;
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(30); }
            var keys = new HashSet<char> { 'Q' };
            var stops = new List<string>();
            foreach (var c in All(page))
            {
                if (c is ListView or ButtonBase or TextBoxBase or ComboBox)
                {
                    Is(!string.IsNullOrWhiteSpace(c.AccessibilityObject.Name), $"{page.Text}: {c.GetType().Name} has a name");
                    Is(c.TabStop, $"{page.Text}: {c.Text} is reachable by keyboard");
                }
                if (c is ButtonBase or Label && Regex.Match(c.Text, "&([A-Z])") is { Success: true } m) Is(keys.Add(m.Groups[1].Value[0]), $"{page.Text}: duplicate Alt+{m.Groups[1].Value}");
                if (c is Button) Is(c.Text.Contains('&'), $"{page.Text}: {c.Text} has a shortcut");
            }
            for (var c = form.GetNextControl(page, true); c is not null && page.Contains(c); c = form.GetNextControl(c, true))
                if (c.TabStop && c.Enabled && c is ListView or ButtonBase or TextBoxBase or ComboBox) stops.Add(c.AccessibilityObject.Name ?? "");
            Console.WriteLine($"  {page.Text}: {string.Join(" > ", stops)}");
            Is(page.Controls.OfType<ListView>().Single().Bounds.Height > 150, page.Text + ": list is visible");
        }
    }

    private static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));
}
