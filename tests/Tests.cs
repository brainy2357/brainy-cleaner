using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BrainyCleaner.App;
using BrainyCleaner.Core;
using Microsoft.Win32;

/// <summary>윈도우(또는 Wine)에서 실행하는 통합 테스트. 레지스트리와 임시 폴더를 실제로 바꾸므로 버려도 되는 환경에서만 실행한다.</summary>
internal static class Tests
{
    private static int _fail, _ok;
    private static string _root = "";
    private static readonly List<string> _links = [];
    /// <summary>OneDrive처럼 동기화하는 폴더를 윈도우의 기능으로 만들어, 그 안의 파일은 찾고 정션은 따라가지 않는지 본다.</summary>
    private static void Cloud()
    {
        var root = Fresh() + @"\Cloud"; var away = Fresh(); Make(away + @"\away.bin", 0, 9000);
        var file = Make(root + @"\Docs\film.bin", 0, 9000); var gone = Make(root + @"\Docs\online.bin", 0, 9000);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{root}\\Docs\\link\" \"{away}\"") { UseShellExecute = false, CreateNoWindow = true })!) p.WaitForExit();
        Is(LargeFiles.Find(root, 1000, default).Files.Count == 2, "junctions are not followed");
        var id = Marshal.StringToHGlobalUni("bctest");
        try
        {
            _ = RtlSetProcessPlaceholderCompatibilityMode(2); // 동기화 속성을 숨기지 않고 보여 달라고 한다.
            var reg = new SyncRegistration { Size = Marshal.SizeOf<SyncRegistration>(), Name = "bctest", Version = "1", Id = Guid.NewGuid() };
            var pol = new SyncPolicies { Size = Marshal.SizeOf<SyncPolicies>(), Hydration = 2, Population = 3 };
            Marshal.ThrowExceptionForHR(CfRegisterSyncRoot(root, ref reg, ref pol, 2));
            try
            {
                foreach (var (path, flags) in new[] { (root + @"\Docs", 1u), (file, 1u), (gone, 3u) })
                {
                    using var h = CreateFile(path, 0xC0000000, 7, 0, 3, 0x02200000, 0); if (h.IsInvalid) throw new System.ComponentModel.Win32Exception();
                    Marshal.ThrowExceptionForHR(CfConvertToPlaceholder(h, id, 14, flags, 0, 0));
                }
                Console.WriteLine($"  synced folder: {(int)File.GetAttributes(root + @"\Docs"):X}, file {(int)File.GetAttributes(file):X}, online only {(int)File.GetAttributes(gone):X}");
                Is((File.GetAttributes(root + @"\Docs") & FileAttributes.ReparsePoint) != 0 && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0, "synced items carry the link attribute");
                Is(LargeFiles.Find(root, 1000, default).Files is [var one] && one.Path == file, "synced files are found, online-only files and junctions are not");
            }
            finally { _ = CfUnregisterSyncRoot(root); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { Console.WriteLine("  synced folders: not available here"); }
        finally { Marshal.FreeHGlobal(id); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct SyncRegistration { public int Size; public string Name, Version; public nint Root; public int RootSize; public nint File; public int FileSize; public Guid Id; }
    [StructLayout(LayoutKind.Sequential)] private struct SyncPolicies { public int Size; public ushort Hydration, HydrationModifier, Population, PopulationModifier; public int InSync, HardLink, Management; }
    [DllImport("ntdll.dll")] private static extern sbyte RtlSetProcessPlaceholderCompatibilityMode(sbyte mode);
    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] private static extern int CfRegisterSyncRoot(string path, ref SyncRegistration registration, ref SyncPolicies policies, uint flags);
    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] private static extern int CfUnregisterSyncRoot(string path);
    [DllImport("cldapi.dll")] private static extern int CfConvertToPlaceholder(Microsoft.Win32.SafeHandles.SafeFileHandle file, nint identity, int size, uint flags, nint usn, nint overlapped);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")] private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint how, uint flags, nint template);

    private static bool _verbose;
    private static void Is(bool ok, string what) { if (_verbose) Console.WriteLine($"  {DateTime.Now:mm:ss} {what}"); if (ok) _ok++; else { _fail++; Console.WriteLine("FAIL " + what); } }
    private static void Eq<T>(T want, T got, string what) => Is(EqualityComparer<T>.Default.Equals(want, got), $"{what}: want <{want}> got <{got}>");
    private static void Throws<E>(Action a, string what) where E : Exception { try { a(); Is(false, what); } catch (E) { _ok++; } }

    [STAThread]
    private static int Main(string[] args)
    {
        MainForm.Settle = TimeSpan.Zero;
        if (args is ["--sleep"]) { Thread.Sleep(60000); return 0; } // 종료 시험에 쓰는 대역
        if (args is ["--online"]) { Online().GetAwaiter().GetResult(); return _fail; }
        // 창을 띄우므로 평소 쓰는 PC에서는 보이지 않는 데스크톱에서 실행한다. 동기화 폴더는 개인 폴더 아래에 시험용으로 만들었다가 지운다.
        if (args is ["--pc"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8; _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "brainy-test-" + Environment.ProcessId);
            try { BrainyCleaner.App.Program.Setup(); Cloud(); using var f = new MainForm(new BackupStore(Fresh(), false), false); f.Show(); Wait(3000); SmallWindow(f); f.Close(); }
            catch (Exception e) { _fail++; Console.WriteLine("FAIL threw " + e); }
            finally { foreach (var l in Directory.Exists(_root) ? Directory.GetDirectories(_root, "link", SearchOption.AllDirectories) : []) Directory.Delete(l); if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            Console.WriteLine($"{_ok} passed, {_fail} failed"); return _fail;
        }
        // --safe는 새로 만든 폴더와 자기가 띄운 프로세스만 다루고 창도 열지 않아 평소 쓰는 PC에서도 실행할 수 있다.
        var safe = args.Contains("--safe");
        _verbose = args.Contains("--verbose"); // 멈춘 곳을 찾을 때 쓴다.
        if (!safe && !args.Contains("--i-know-this-changes-the-system")) { Console.WriteLine("평소 쓰는 PC에서는 --safe, 버려도 되는 환경에서는 --i-know-this-changes-the-system 을 붙여 실행하세요."); return 2; }
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        _root = safe ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "brainy-test-" + Environment.ProcessId) : @"C:\bctest";
        foreach (var (n, t) in new (string, Action)[] { ("commands", Commands), ("regdata", RegData), ("paths", Paths), ("temp", Temp), ("history", History), ("registry", Registry_),
            ("startup", Startup_), ("services", Services_), ("large", Large), ("schedule", Schedule_), ("programs", Programs_), ("status", Status), ("apps", Apps), ("tuning", Tuning_), ("updates", Updates_), ("ui", Ui), ("ui2", Ui2), ("f6", StatusCell), ("jobs", Jobs), ("store", Store_) })
        {
            if (safe && n is not ("commands" or "regdata" or "paths" or "temp" or "status" or "apps" or "updates" or "store")) continue;
            if (args.FirstOrDefault(x => x.StartsWith("--only=")) is { } only && !only[7..].Split(',').Contains(n)) continue;
            try { t(); Console.WriteLine("done " + n); } catch (Exception e) { _fail++; Console.WriteLine($"FAIL {n} threw {e}"); }
        }
        // 연결을 먼저 지워 그 안쪽을 따라가지 않게 한다.
        foreach (var l in _links) if (Directory.Exists(l)) Directory.Delete(l, false);
        if (safe && Directory.Exists(_root)) Directory.Delete(_root, true);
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
        // 따옴표나 확장자가 빠진 명령
        var d = Fresh() + @"\My App"; Make(d + @"\uninstall.exe"); Make(Path.GetDirectoryName(d) + @"\My.exe"); Make(d + @"\noext");
        Eq(new Command(d + @"\uninstall.exe", "/x y"), CommandLine.ForUninstall(d + @"\uninstall /x y") ?? default, "no quotes, no extension: the longest real path wins");
        Eq(new Command(d + @"\uninstall.exe", "/S"), CommandLine.ForUninstall($"\"{d}\\uninstall\" /S") ?? default, "quoted, no extension");
        Eq(new Command(d + @"\noext", ""), CommandLine.ForUninstall($"\"{d}\\noext\"") ?? default, "a file that really has no extension");
        Is(CommandLine.ForUninstall(Path.GetDirectoryName(d) + @"\Gone App\remove -x") is null, "nothing there: not guessed"); Is(CommandLine.ForUninstall(@"C:\gone\un.exe /S") is { Exe: @"C:\gone\un.exe" }, "a clear path stays so that it can be reported missing");
        Is(CommandLine.ForUninstall("RunDll32 C:\\x\\y.dll,Z") is { Args: @"C:\x\y.dll,Z" } rd && rd.Exe.EndsWith(@"\RunDll32.exe", StringComparison.OrdinalIgnoreCase), "system tool without extension");
        Is(AssistiveTech.Matches("NVDA") && AssistiveTech.Matches("센스리더 9.0") && !AssistiveTech.Matches("Notepad++", null), "assistive tech match");
        Eq("화면낭독기", AssistiveTech.Caution(["NVDA"]), "caution reader"); Eq("화면낭독기", AssistiveTech.Caution(["x"], "NVDA helper"), "caution by description");
        foreach (var n in new[] { "Realtek Audio Universal Service", "한소네 점자 연결", "Bluetooth Support", "Acme TTS 2" }) Is(AssistiveTech.Caution([n]) is { } w && w.Contains("소리"), "caution " + n);
        foreach (var n in new[] { "Battsvc", "Himself", "7-Zip", null }) Is(AssistiveTech.Caution([n]) is null, "no caution " + n);
        Eq("권한이 없어 접근하지 못했습니다.", ErrorText.Of(new UnauthorizedAccessException()), "error text");
        Eq("직접 쓴 문구", ErrorText.Of(new IOException("직접 쓴 문구")), "own message kept");
        Is(ErrorText.Of(new IOException("english", unchecked((int)0x80070020))) != "english", "windows error number becomes windows text");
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

    private static string Fresh() { var d = Path.Combine(_root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    private static void Temp()
    {
        Throws<InvalidOperationException>(() => TempCleaner.Clean(new("x-history", "", "", false, TimeSpan.Zero, () => [Fresh()]), default), "history without a name list is refused");
        var root = Fresh(); var outside = Fresh();
        var old = Make(root + @"\sub\old.tmp", 3); var fresh = Make(root + @"\sub\new.tmp"); var ro = Make(root + @"\ro.tmp", 3);
        var victim = Make(outside + @"\victim.txt", 30);
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var locked = Make(root + @"\locked.tmp", 3);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{root}\\link\" \"{outside}\"") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!) p.WaitForExit();
        var link = new DirectoryInfo(root + @"\link"); var linked = link.Exists && (link.Attributes & FileAttributes.ReparsePoint) != 0; // Wine에서는 만들어지지 않는다.
        if (linked) _links.Add(link.FullName);
        Console.WriteLine("  junction created: " + linked);
        var c = new TempCategory("t", "t", "", true, TimeSpan.FromDays(1), () => [root]);
        Is(TempCleaner.Scan(c, default).Files == 3, "scan counts only old files");
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = TempCleaner.Clean(c, default);
            Eq(2L, r.Files, "cleaned"); Eq(1L, r.Skipped, "locked skipped");
        }
        Is(!File.Exists(old) && !File.Exists(ro) && File.Exists(fresh) && File.Exists(locked), "right files remain");
        Is(File.Exists(victim), "link target untouched");
        Is(Directory.Exists(root), "root kept"); Is(!Directory.Exists(root + @"\sub") == !File.Exists(fresh), "folder with a fresh file kept");
        if (linked)
        {
            // 검사한 뒤 중간 폴더가 링크로 바뀐 상황
            Is(File.Exists(root + @"\link\victim.txt"), "link works"); Throws<IOException>(() => SafeDelete.Remove(root + @"\link\victim.txt"), "path through a link is refused"); Is(File.Exists(victim), "victim survives a swapped folder");
            Throws<IOException>(() => SafeDelete.Remove(root + @"\link"), "link itself is refused");
            var c2 = c with { Roots = () => [root + @"\link"], MinAge = TimeSpan.Zero };
            Is(TempCleaner.Scan(c2, default) is { Files: 0, Skipped: [_] } && TempCleaner.Scan(c, default).Skipped.Count == 0, "linked folder is reported, not called empty");
            TempCleaner.Clean(c2, default); Is(File.Exists(victim), "linked root is skipped");
            Directory.CreateDirectory(outside + @"\in"); Make(outside + @"\in\v2.txt", 30);
            TempCleaner.Clean(c with { Roots = () => [root + @"\link\in"] }, default); Is(File.Exists(outside + @"\in\v2.txt"), "root below a link is skipped");
        }
        var full = Fresh(); Make(full + @"\a\keep.txt");
        Throws<IOException>(() => SafeDelete.Remove(full + @"\a"), "non-empty folder is refused"); Is(File.Exists(full + @"\a\keep.txt"), "its file is kept");
        Throws<FileNotFoundException>(() => SafeDelete.Remove(full + @"\none"), "missing file");
        Make(full + @"\b.txt", 9, 500); Make(full + @"\c.txt", 9, 900);
        Is(TempCleaner.Preview(new("t", "t", "", true, TimeSpan.FromDays(7), () => [full]), 1, default) is [{ Bytes: 900 }], "preview: biggest first, limited");
        Is(TempCleaner.Categories.Where(x => x.Id is "usertemp" or "wintemp").All(x => x.MinAge == TimeSpan.FromDays(7)), "temp age is a week");
        Is(TempCleaner.Categories.All(x => x.Id is not ("update" or "thumbs")), "removed categories");
    }

    private static void History()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data\Profile 1");
        string[] gone = ["History", "History-journal", "Top Sites", "Visited Links", "Favicons"], kept = ["Bookmarks", @"Sessions\Tabs_1", "Login Data", "Cookies", @"Network\Cookies", "Preferences", @"Sub\History"];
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
        Put(Un + "NoExt", "No Extension", @"C:\Program Files\App\remove -x");
        using (var k = lm.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs")) k.SetValue(@"C:\gone\shared.dll", 1);
        using (var k = cu.CreateSubKey(Run)) { k.SetValue("Ghost", @"C:\gone\ghost.exe -tray"); k.SetValue("Real", @"C:\windows\system32\notepad.exe"); }

        var all = RegistryCleaner.Scan();
        bool Has(string t) => all.Any(i => i.Title == t);
        Is(Has("죽은 프로그램") && Has("Dead 32") && Has("Ghost"), "finds dead entries");
        Is(!Has("Alive") && !Has("On USB") && !Has("Real"), "skips uncertain entries");
        Is(!Has("No Extension") && !Has("shared.dll"), "skips unsplittable command and shared files");

        var store = new BackupStore(Fresh());
        var pick = all.Where(i => i.Title is "죽은 프로그램" or "Dead 32" or "Ghost").ToList();
        var stale = new RegIssue("x", Reg.Hklm, Un + "Alive", null, "Alive", "x");
        var r = RegistryCleaner.Clean([.. pick, stale], store);
        Eq(3, r.Deleted, "deleted: " + string.Join("|", r.Failures)); Eq(1, r.Failures.Count, "stale selection refused");
        Is(lm.OpenSubKey(Un + "Dead") is null && lm.OpenSubKey(Un + "Alive") is not null, "keys after clean");
        using (var k = cu.OpenSubKey(Run)!) Is(k.GetValue("Ghost") is null && k.GetValue("Real") is not null, "values after clean");
        Is(store.List() is [{ Items: 3, Keys: 4, PerUser: true, BelongsToOther: false, User: not null }], "backup listed with its item count and account: " + store.List()[0]);
        string Save(string body, string user) { var file = store.SaveRegistry("Windows Registry Editor Version 5.00\r\n" + body, 1); File.WriteAllText(file, File.ReadAllText(file).Replace(store.List().First(x => x.File == file).User!, user), System.Text.Encoding.Unicode); return file; }
        BackupInfo Of(string file) => store.List().Single(x => x.File == file);
        Is(Of(Save("\r\n[HKEY_CURRENT_USER\\Software\\X]\r\n", "S-1-5-21-1-1-1-1009")).BelongsToOther, "another account's own entries"); Is(!Of(Save("\r\n[HKEY_LOCAL_MACHINE\\Software\\X]\r\n", "S-1-5-21-1-1-1-1009")).BelongsToOther, "entries for everyone can be restored by any administrator");
        var older = Path.Combine(store.Folder, "registry-20260101-000000-000.reg"); File.WriteAllText(older, "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\A]\r\n[HKEY_CURRENT_USER\\B]\r\n", System.Text.Encoding.Unicode);
        Is(Of(older) is { Items: null, Keys: 2, User: null, PerUser: true, BelongsToOther: false }, "backup of an older version");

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
        Throws<InvalidOperationException>(() => Services.SetStart("Appinfo", StartMode.Disabled, store), "Appinfo is protected");
        Is(all.Where(x => x.IsMicrosoft).All(x => x.IsProtected), "microsoft services are read-only");
        store.RememberService("Spooler", StartMode.Manual);
        if (all.Any(x => x.Name.Equals("Spooler", StringComparison.OrdinalIgnoreCase)))
        { Services.RestoreStart("Spooler", store); Eq(StartMode.Manual, Services.ReadStart("Spooler"), "read-only service can still be restored"); }
        else store.ForgetService("Spooler");
        using (var p = System.Diagnostics.Process.Start("sc.exe", $"create BcTest binPath= {Environment.ProcessPath} start= auto")!) p.WaitForExit();
        Eq(StartMode.Automatic, Services.ReadStart("BcTest"), "initial");
        Services.SetStart("BcTest", StartMode.Manual, store); Services.SetStart("BcTest", StartMode.Disabled, store);
        Eq(StartMode.Disabled, Services.ReadStart("BcTest"), "disabled");
        Eq<StartMode?>(StartMode.Automatic, Services.List(store).Single(x => x.Name == "BcTest").Original, "original shown in the list");
        Services.RestoreStart("BcTest", store); Eq(StartMode.Automatic, Services.ReadStart("BcTest"), "restored to first original");
        Is(store.LoadServices().Count == 0, "record cleared");
    }

    private static void Large()
    {
        var r = Fresh(); var big = Make(r + @"\big.bin", 0, 5000); Make(r + @"\small.bin"); Make(r + @"\AppData\x.bin", 0, 9000);
        var sys = Make(r + @"\page.sys", 0, 9000); File.SetAttributes(sys, FileAttributes.System | FileAttributes.Hidden);
        var f = LargeFiles.Find(r, 1000, default).Files;
        Is(f.Count == 1 && f[0].Path.EndsWith("big.bin"), "finds only the user's big file");
        Is(LargeFiles.IsExcluded(@"C:\Windows\System32") && LargeFiles.IsExcluded(@"c:\program files") && !LargeFiles.IsExcluded(@"C:\WindowsBackup"), "exclusions");
        Is(LargeFiles.Recycle(big, 0), "recycled");
        var many = Enumerable.Range(0, 3).Select(i => Make($@"{r}\many{i}.bin", 0, 100)).ToList(); using var stop = new CancellationTokenSource(); var steps = new Steps(n => { if (n == 2) stop.Cancel(); });
        Is(LargeFiles.RecycleAll(many, 0, steps, stop.Token).Gone.SequenceEqual(many.Take(2)) && File.Exists(many[2]), "cancel keeps the rest"); Is(LargeFiles.RecycleAll([many[2], r + @"\none.bin"], 0, null, default) is { Gone: [var last], Missing: [var none] } && last == many[2] && none.EndsWith("none.bin"), "reports only what is gone");
        Make(r + @"\MyGame\data.pak", 0, 9000); Make(r + @"\MyGame2\movie.bin", 0, 9000);
        using var lm = Reg.Hive(Reg.Hklm);
        using (var k = lm.CreateSubKey(Un + "Game")) k.SetValue("InstallLocation", $"\"{r}\\MyGame\\\"");
        using (var k = lm.CreateSubKey(Un + "Wide")) k.SetValue("InstallLocation", @"C:\");
        using (var k = lm.CreateSubKey(Un + "Wide2")) k.SetValue("InstallLocation", @"C:\users");
        Is(LargeFiles.Find(r, 1000, default).Files is [var only] && only.Path.EndsWith("movie.bin"), "installed program folder excluded, similar name kept");
        Is(!Programs.InstallFolders().Any(f => f.Length <= 3 || f.Equals(@"C:\users", StringComparison.OrdinalIgnoreCase)), "too wide install folders ignored");
        // 직접 입력한 위치
        var cwd = Environment.CurrentDirectory;
        try { Environment.CurrentDirectory = r; Eq(@"C:\", LargeFiles.FullRoot("C:"), "a bare drive letter means the whole drive"); }
        finally { Environment.CurrentDirectory = cwd; }
        Eq(@"C:\", LargeFiles.FullRoot(" c:\\ ")!.ToUpperInvariant(), "drive with a slash"); Eq(r, LargeFiles.FullRoot($"\"{r}\""), "quoted"); Is(LargeFiles.FullRoot("C:foo") is null && LargeFiles.FullRoot("foo") is null && LargeFiles.FullRoot("") is null && LargeFiles.FullRoot(@"\foo") is null, "incomplete paths are refused");
        Cloud();
        // 다른 계정
        var me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); var home = Path.GetDirectoryName(me)!; var other = home + @"\someone else";
        Make(other + @"\Videos\big.bin", 0, 9000); var mine = Make(me + @"\bctest-mine.bin", 0, 9000); var open = Make(home + @"\Public\bctest-open.bin", 0, 9000);
        var scan = LargeFiles.Find(home, 1000, default, int.MaxValue);
        Is(!scan.Files.Any(x => x.Path.StartsWith(other)) && scan.Files.Any(x => x.Path == mine) && scan.Files.Any(x => x.Path == open), "another account's files are skipped, mine and public ones are found");
        Is(scan.OtherAccounts.Contains(other, StringComparer.OrdinalIgnoreCase) && !scan.OtherAccounts.Contains(me, StringComparer.OrdinalIgnoreCase), "and it is reported");
        Is(LargeFiles.Find(other, 1000, default).Files is [var theirs] && theirs.Path.EndsWith("big.bin"), "chosen on purpose: searched");
        using (var k = lm.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\S-1-5-21-9-9-9-1009")) k.SetValue("ProfileImagePath", r + @"\Moved\kim");
        Is(LargeFiles.OtherAccount(r + @"\Moved\kim\a", LargeFiles.OtherProfiles()) is not null && LargeFiles.OtherAccount(r + @"\Moved\kimchi", LargeFiles.OtherProfiles()) is null && LargeFiles.OtherAccount(me + @"\x", LargeFiles.OtherProfiles()) is null, "registered account folder elsewhere");
        File.Delete(mine); File.Delete(open); Directory.Delete(other, true);
        // 게임
        var g = Fresh(); Make(g + @"\Epic Games\A\data.pak", 0, 9000); Make(g + @"\Library\B\Content\data.pak", 0, 9000); var odd = Make(g + @"\Odd\C\Content\data.pak", 0, 9000); Make(g + @"\Odd\C\c.exe"); Make(g + @"\Odd\C\c.dll"); var film = Make(g + @"\Films\x.mkv", 0, 9000);
        var items = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests"); Directory.CreateDirectory(items);
        File.WriteAllText(items + @"\b.item", System.Text.Json.JsonSerializer.Serialize(new { InstallLocation = g + "/Library/B" })); File.WriteAllText(items + @"\bad.item", "{"); File.WriteAllText(items + @"\odd.item", "{\"InstallLocation\":7}");
        Is(LargeFiles.Find(g, 1000, default).Files.Select(x => x.Path).Order().SequenceEqual(new[] { odd, film }.Order()), "known game folders are excluded"); Directory.Delete(items, true);
        Is(LargeFiles.NearProgram(odd) && !LargeFiles.NearProgram(film), "files of an unknown game are recognised for the warning");
    }

    private static void Schedule_()
    {
        foreach (var f in Enum.GetValues<Frequency>())
        {
            var x = System.Xml.Linq.XDocument.Parse(Scheduling.BuildXml(new(f, DayOfWeek.Monday, 15, 12, []), "S-1-5-18", @"C:\a & b\x.exe", new(2026, 1, 5)));
            Is(x.Descendants().Any(e => e.Name.LocalName == "Command" && e.Value == @"C:\a & b\x.exe"), "xml " + f);
        }
        var noon = new Schedule(Frequency.Daily, DayOfWeek.Monday, 1, 12, []);
        Eq(new DateTime(2026, 1, 5), Scheduling.FirstDay(noon, new(2026, 1, 5, 11, 59, 0)), "starts today"); Eq(new DateTime(2026, 1, 6), Scheduling.FirstDay(noon, new(2026, 1, 5, 12, 0, 0)), "time has passed: starts tomorrow");
        Eq("매주 월요일 오후 12시", new Schedule(Frequency.Weekly, DayOfWeek.Monday, 1, 12, []).Describe(), "describe");
        Is(Scheduling.Allowed.All(c => !c.IsRecycleBin && !c.IsHistory) && Scheduling.Allowed.Any(), "recycle bin and history never scheduled");
        Is(Scheduling.Supported(new(Frequency.Daily, 0, 1, 1, ["wer", "update", "chrome-history"])).Categories is ["wer"], "old schedule loses unsupported items");
        var store = new BackupStore(Fresh());
        store.SaveSchedule(new(Frequency.Daily, DayOfWeek.Monday, 1, 3, ["wer"]));
        Scheduling.RunNow(store); Scheduling.RunNow(store);
        Eq(2, File.ReadAllLines(store.ScheduleLog).Length, "log lines");
        Scheduling.RunNow(store, TimeSpan.Zero); Is(File.ReadAllLines(store.ScheduleLog) is { Length: 3 } cut && cut[0].Contains("오류 보고서에서 멈춤"), "stops by itself and logs it");
        using (var hold = new FileStream(store.ScheduleLog, FileMode.Open, FileAccess.Read, FileShare.Read)) { var free = new System.Threading.Timer(_ => hold.Dispose(), null, 700, -1); Scheduling.RunNow(store); free.Dispose(); } Eq(4, File.ReadAllLines(store.ScheduleLog).Length, "waits for a log file in use");
        foreach (var bad in new[] { "{broken", "null", "{}", "{\"Frequency\":0,\"Weekday\":1,\"DayOfMonth\":99,\"Hour\":3,\"Categories\":[]}" })
        {
            File.WriteAllText(Path.Combine(store.Folder, "schedule.json"), bad); var lines = File.ReadAllLines(store.ScheduleLog).Length;
            Throws<System.Text.Json.JsonException>(() => Scheduling.RunNow(store), "damaged schedule fails: " + bad);
            var log = File.ReadAllLines(store.ScheduleLog); Is(log.Length == lines + 1 && log[0].Contains("정리하지 못했습니다") && log[0].Contains("다시 저장"), "and is logged: " + log[0]);
        }
        store.SaveSchedule(null); Scheduling.RunNow(store);
    }

    private static void Programs_()
    {
        var l = Programs.List();
        Is(l.Any(p => p.Name == "Alive") && l.Any(p => p.Name == "Dead 32"), "lists 64 and 32 bit"); Is(Programs.StillInstalled(l[0]), "still installed");
        // 일반 권한으로 실행. 탐색기가 없는 환경에서는 이유를 알리고 멈추며, 관리자 권한으로 대신 실행하지 않는다.
        try { using var p = UserLauncher.Start(Environment.ProcessPath!, "--sleep", ""); Is(p is { HasExited: false }, "started as the user"); p!.Kill(); Console.WriteLine("  user launch: started"); }
        catch (IOException e) { Is(e.Message.Length > 0, "refused with a reason"); Console.WriteLine("  user launch: " + e.Message); }
    }

    private static void Status()
    {
        var s = PcStatus.Read(); Is(s.MemoryTotal > s.MemoryFree && s.MemoryFree > 0 && s.LastBoot < DateTime.Now, "reads status");
        const long g = 1L << 30;
        var t = new PcStatus(16 * g, 4 * g, [new("C", 5 * g, 100 * g), new("D", 50 * g, 100 * g, "Google Drive")], 2, 5, new(2026, 12, 30, 0, 5, 0)).Describe(new(2027, 1, 1, 9, 0, 0));
        Eq("메모리: 전체 16 GB 중 12 GB 사용, 75퍼센트. 남은 메모리 4 GB.", t[0], "memory text");
        Eq("C 드라이브: 전체 100 GB 중 5 GB 남음, 5퍼센트. 남은 공간이 적습니다.", t[1], "low drive"); Eq("D 드라이브, Google Drive: 전체 100 GB 중 50 GB 남음, 50퍼센트.", t[2], "drive");
        Eq("시작 프로그램: 5개 중 2개 사용.", t[3], "startup"); Eq("마지막 재부팅: 2026년 12월 30일 오전 12시 5분, 2일 전.", t[4], "boot");
    }

    private static void Apps()
    {
        var dir = Fresh();
        foreach (var n in new[] { "plain", "nvda" }) File.Copy(Environment.ProcessPath!, $@"{dir}\{n}.exe");
        static System.Diagnostics.Process Start(string exe) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--sleep") { UseShellExecute = false, CreateNoWindow = true })!;
        using var a = Start(dir + @"\plain.exe"); using var a2 = Start(dir + @"\plain.exe"); using var b = Start(dir + @"\nvda.exe");
        try
        {
            var l = RunningApps.List();
            RunningApp Find(string end) => l.Single(x => x.Path.EndsWith(end, StringComparison.OrdinalIgnoreCase));
            var plain = Find(@"\plain.exe");
            Is(plain.Blocked is null && plain.Processes.Count == 2, $"plain app can be closed: {plain}"); Is(Find(@"\nvda.exe").Blocked is not null, "reader is blocked");
            Is(l.Single(x => x.Processes.Any(p => p.Id == Environment.ProcessId)).Blocked == "이 프로그램", "self is blocked");
            Is(RunningApps.IsSystemPart(@"C:\x\DefenderSessionHelper.exe", "Microsoft Defender Session Helper") && RunningApps.IsSystemPart(@"C:\Program Files\WindowsApps\MicrosoftWindows.Client.WebExperience_1\WidgetBoard.exe", "")
                && !RunningApps.IsSystemPart(@"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11\Notepad.exe", "Notepad"), "defender and windows parts");
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
            var open = l.Where(x => x.Path.StartsWith(win, StringComparison.OrdinalIgnoreCase) && x.Blocked is null && !RunningApps.IsPlainApp(x.Path)).Select(x => x.Path).ToList();
            Is(open.Count == 0, "windows programs are blocked: " + string.Join(", ", open));
            Is(RunningApps.IsPlainApp(win + @"System32\NOTEPAD.exe") && RunningApps.IsPlainApp(win + "notepad.exe") && !RunningApps.IsPlainApp(win + @"Temp\notepad.exe") && !RunningApps.IsPlainApp(win + "explorer.exe") && !RunningApps.IsPlainApp(@"C:\x\notepad.exe"), "only the real notepad and paint");
            Throws<InvalidOperationException>(() => RunningApps.Kill(Find(@"\nvda.exe")), "blocked app is refused");
            Eq(0, RunningApps.Kill(Find(@"\nvda.exe") with { Blocked = null }), "nothing to end"); Is(!b.HasExited, "forged entry is checked again");
            RunningApps.Kill(plain with { Processes = plain.Processes.Select(p => p with { Started = p.Started.AddHours(1) }).ToList() }); Is(!a.HasExited, "reused process number is not ended");
            Is(!RunningApps.Close(plain, TimeSpan.FromSeconds(1), default) && !a.HasExited, "no window to close"); Eq(0, RunningApps.Kill(plain), "ended"); Is(a.HasExited && a2.HasExited, "both processes gone");
        }
        finally { foreach (var p in new[] { a, a2, b }) { if (!p.HasExited) p.Kill(); p.WaitForExit(); } }
    }

    /// <summary>백업 폴더 바꿔치기 막기, 손상된 기록, 윈도우 10 방식의 전원 모드. 새로 만든 폴더만 다룬다.</summary>
    private static void Store_()
    {
        var rules = new System.Security.AccessControl.DirectorySecurity(); rules.SetAccessRuleProtection(true, false);
        rules.AddAccessRule(new(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit, 0, System.Security.AccessControl.AccessControlType.Allow));
        bool Ok(FileSystemInfo i) => i is DirectoryInfo ? !File.Exists(Path.Combine(i.FullName, "planted")) : !File.ReadAllText(i.FullName).StartsWith("bad");
        var b = Path.Combine(Fresh(), "B"); Is(BackupStore.Prepare(b, rules, Ok).Count == 0 && Directory.Exists(b), "new folder");
        File.WriteAllText(b + @"\registry-1.reg", "good"); File.WriteAllText(b + @"\registry-2.reg", "bad"); File.WriteAllText(b + @"\task.xml", "bad");
        Is(BackupStore.Prepare(b, rules, Ok) is { Count: 2 } m && m.All(File.Exists), "planted files are set aside");
        var s = new BackupStore(b, false); Is(s.List() is [var one] && one.File.EndsWith("registry-1.reg") && !File.Exists(b + @"\task.xml"), "only our own backup is offered"); Is(BackupStore.Prepare(b, rules, Ok).Count == 0, "set aside once");
        File.WriteAllText(b + @"\planted", ""); Is(BackupStore.Prepare(b, rules, Ok) is [var old] && File.Exists(old + @"\registry-1.reg") && !Directory.EnumerateFileSystemEntries(b).Any(), "planted folder is replaced by an empty one");
        Throws<IOException>(() => BackupStore.Prepare(b, rules, _ => false), "gives up instead of using an untrusted folder");
        var real = Fresh(); var mine = Make(real + @"\mine.txt"); Is(BackupStore.IsTrusted(new FileInfo(mine)) && BackupStore.IsTrusted(new DirectoryInfo(real)), "our own files are trusted");
        var explorer = new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")); // Wine은 파일의 주인과 권한을 윈도우처럼 다루지 않는다.
        if (!System.Runtime.InteropServices.NativeLibrary.TryGetExport(System.Runtime.InteropServices.NativeLibrary.Load("ntdll.dll"), "wine_get_version", out _))
        { Is(!BackupStore.IsTrusted(explorer), "another owner is not trusted"); Is(new DirectoryInfo(b).GetAccessControl().AreAccessRulesProtected, "the new folder does not inherit permissions"); }

        // 손상된 기록
        s = new BackupStore(Fresh(), false); var file = Path.Combine(s.Folder, "services.json");
        foreach (var bad in new[] { "", "\0\0\0\0", "{broken", "null", "{\"A\":77}", "{\"A\":4}" })
        {
            File.WriteAllText(file, bad); Is(s.LoadServices().Count == 0 && !File.Exists(file), "damaged service record is set aside: " + bad.Length);
            Is(s.TakeProblem() is { } t && t.Contains("서비스의 원래 시작 유형") && File.Exists(t[(t.LastIndexOf('\n') + 1)..]) && !s.HasProblem, "and told once");
        }
        s.RememberService("X", StartMode.Manual); Eq(StartMode.Manual, s.LoadServices()["x"], "recording works again"); Is(!s.HasProblem, "no more notices");
        s.SaveTuning(new(null, new() { ["Menu"] = true })); var tune = Directory.GetFiles(s.Folder, "tuning-*.json").Single(); File.WriteAllText(tune, "{"); Is(s.LoadTuning() is { Power: null, Effects: null } && s.TakeProblem() is not null, "damaged tuning record");

        // 윈도우 10: 전원 연결과 배터리의 모드가 따로 있고 지금 쓰는 쪽만 바뀐다.
        Guid eco = PowerMode.Choices[0].Id, fast = PowerMode.Choices[2].Id, ac = Guid.Empty, dc = eco; var battery = false;
        var pc = new CurrentPower(() => battery, () => battery ? dc : ac, v => { if (battery) dc = v; else ac = v; });
        Tuning.SetCurrentPower(pc, fast, false, s); Is(ac == fast && dc == eco, "only the current side changes"); Tuning.SetCurrentPower(pc, eco, false, s);
        Throws<InvalidOperationException>(() => Tuning.SetCurrentPower(pc, fast, true, s), "power cable changed meanwhile"); Throws<ArgumentException>(() => Tuning.SetCurrentPower(pc, Guid.NewGuid(), false, s), "unknown mode");
        battery = true; Tuning.SetCurrentPower(pc, fast, true, s); Is(s.LoadTuning() is { PluggedInOnly: { } x, BatteryOnly: { } y } && x == Guid.Empty && y == eco, "first value of each side is kept");
        Eq("전원 연결 시 전원 모드(균형), 배터리 사용 시 전원 모드(최고 전원 효율성).", TuningPage.Originals(s.LoadTuning()), "what can be restored");
        Is(Tuning.Restore(s, true, pc) is { Done: ["전원 모드"], Failed: [var left] } && left.Contains("전원을 연결한 뒤") && dc == eco && ac == eco, "restores this side and explains the other");
        battery = false; Is(Tuning.Restore(s, true, pc) is { Done: ["전원 모드"], Failed: [] } && ac == Guid.Empty && dc == eco && Directory.GetFiles(s.Folder, "tuning-*.json").Length == 0, "then the other side");
    }

    private static void Tuning_()
    {
        // 실제로 쓰는 규칙으로 없던 폴더를 만들고, 만든 폴더를 다시 열 수 있는지
        var made = Path.Combine(Fresh(), "New"); var first = new BackupStore(made); first.SaveRegistry("x\r\n", 1); var again = new BackupStore(made); Is(!first.HasProblem && !again.HasProblem && again.List().Count == 1, "secured folder is created and reused");
        var store = new BackupStore(Fresh()); VisualEffects.Apply(VisualEffects.Read().ToDictionary(x => x.Key, x => x.Key != "Menu")); var before = VisualEffects.Read();
        Console.WriteLine($"  effects: {string.Join(", ", before)}; power: {PowerMode.Read()}");
        Is(before.Count > 3 && before.Values.Contains(true) && before.Values.Contains(false), "reads and sets effects"); Is(Tuning.Restore(store) is { Done: [], Failed: [] }, "nothing to restore");
        Tuning.ReduceEffects(store); Is(VisualEffects.Read().Values.All(v => !v), "effects off"); Tuning.ReduceEffects(store);
        Is(Tuning.Restore(store, effects: false) is { Done: [], Failed: [] } && store.LoadTuning().Effects is not null, "another account leaves effects alone");
        // 전원 모드를 되돌릴 수 없어도(Wine에는 기능이 없다) 시각 효과는 되돌리고, 전원 모드 기록은 남긴다.
        store.SaveTuning(store.LoadTuning() with { Power = new(Guid.NewGuid(), Guid.Empty) });
        Is(Tuning.Restore(store) is { Done: ["시각 효과"], Failed: [_] } && store.LoadTuning() is { Power: not null, Effects: null }, "one failure does not block the other");
        Is(Tuning.Restore(store, balanced: false) is { Done: [], Failed: [var plan] } && plan.Contains("균형 조정") && store.LoadTuning().Power is not null, "without the balanced plan the power mode is not reported as restored, and stays recorded"); store.SaveTuning(new(null, null));
        Is(VisualEffects.Read().OrderBy(x => x.Key).SequenceEqual(before.OrderBy(x => x.Key)), "first original restored");
        Is(store.LoadTuning() is { Power: null, Effects: null }, "record cleared");
        var p = new BrainyCleaner.Core.PowerModes(PowerMode.Choices[2].Id, Guid.Empty); store.SaveTuning(new(p, before)); Eq(p, store.LoadTuning().Power, "power record round trip");
        Is(PowerMode.IsChoice(Guid.Empty) && !PowerMode.IsChoice(Guid.NewGuid()), "known modes"); store.SaveTuning(new(null, null));
        if (PowerMode.Read() is not { } was) Throws<InvalidOperationException>(() => Tuning.SetPower(p, store), "power mode not supported here");
        else if (PowerMode.HasSeparateModes) { Tuning.SetPower(p, store); Eq(p, PowerMode.Read(), "both power modes are set"); Is(Tuning.Restore(store) is { Done: ["전원 모드"], Failed: [] }, "power mode restored"); Eq(was, PowerMode.Read(), "to the first values"); }
        else
        {
            var now = PowerMode.Current!; var battery = now.OnBattery(); var old = now.Get(); var other = PowerMode.Choices.First(c => c.Id != old).Id; Console.WriteLine($"  Windows 10 power mode: battery {battery}, {old}, balanced plan {PowerMode.UsesBalancedPlan()}"); // 전원 관리 옵션이 균형 조정이 아니면 윈도우가 모드를 적용하지 않는다.
            Tuning.SetCurrentPower(now, other, battery, store); Eq(other, now.Get(), "current side is set"); Is(Tuning.Restore(store, true, now) is { Done: ["전원 모드"], Failed: [] }, "and restored"); Eq(old, now.Get(), "to the first value");
        }
        Throws<ArgumentException>(() => DriveOptimizer.Run("C /X", default), "odd drive name refused");
        Console.WriteLine("  drives: " + string.Join("; ", DriveOptimizer.List()));
    }

    /// <summary>실제 GitHub의 최신 릴리스를 임시 폴더에 내려받아 검사한 뒤 지운다.</summary>
    private static async Task Online()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8; var u = new Updates(); var dir = Directory.CreateTempSubdirectory("brainy-online").FullName;
        try
        {
            var n = await u.Check(new(0, 0, 1), default); Console.WriteLine("latest: " + n); Is(n?.Url is not null, "the published release can be downloaded");
            Is(await u.Check(n!.Version, default) is null, "the published version itself is not new");
            var f = await u.Download(n, dir, new Steps(p => Console.Write(p + "% ")), default); Console.WriteLine(); Is(new FileInfo(f).Length == n.Bytes && File.ReadAllText(f + ":Zone.Identifier").Contains("ZoneId=3"), "downloaded and marked");
            Console.WriteLine("downloads folder: " + Directory.Exists(Updates.DownloadsFolder()));
        }
        finally { Directory.Delete(dir, true); }
        Console.WriteLine($"{_ok} passed, {_fail} failed");
    }

    private sealed class Steps(Action<int> f) : IProgress<int> { public void Report(int n) => f(n); }

    /// <summary>인터넷 대신 정해 둔 답을 준다.</summary>
    private sealed class FakeWeb(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct) { ct.ThrowIfCancellationRequested(); Asked.Add(q); return Task.FromResult(f(q)); }
    }

    private const string FileUrl = "https://github.com/brainy2357/brainy-cleaner/releases/download/v9.1.0/BrainyCleaner-9.1.0.exe";
    private static string ReleaseJson(byte[] body, string tag = "v9.1.0", string url = FileUrl, string? digest = null) =>
        $$"""{"tag_name":"{{tag}}","assets":[{"name":"THIRD-PARTY-NOTICES.txt","size":1,"digest":null,"browser_download_url":"x"},{"name":"BrainyCleaner-9.1.0.exe","size":{{body.Length}},"digest":{{digest ?? $"\"sha256:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)).ToLowerInvariant()}\""}},"browser_download_url":"{{url}}"}]}""";
    private static FakeWeb Web(byte[] body, string? json = null, byte[]? sent = null) => new(q =>
        new(System.Net.HttpStatusCode.OK) { Content = q.RequestUri!.Host == "api.github.com" ? new StringContent(json ?? ReleaseJson(body)) : new ByteArrayContent(sent ?? body) });

    private static void Updates_()
    {
        var body = new byte[300_000]; new Random(1).NextBytes(body); var now = new Version(0, 1, 6);
        var n = Updates.Parse(ReleaseJson(body), now)!;
        Is(n is { Url: FileUrl, Bytes: 300_000, FileName: "BrainyCleaner-9.1.0.exe" }, "reads the release");
        Is(Updates.Parse(ReleaseJson(body, "v0.1.6"), now) is null && Updates.Parse(ReleaseJson(body, "v0.1.2"), now) is null && Updates.Parse(ReleaseJson(body, "test"), now) is null, "same, older and odd tags are not new");
        Is(Updates.Parse(ReleaseJson(body, "v0.1.10"), now) is { Url: null }, "0.1.10 is newer than 0.1.6; no matching file, no download");
        Is(Updates.Parse(ReleaseJson(body, url: "https://github.com/other/x/releases/download/v9.1.0/BrainyCleaner-9.1.0.exe"), now) is { Url: null }, "another repository's file is refused");
        Is(Updates.Parse(ReleaseJson(body, digest: "null"), now) is { Url: null } && Updates.Parse(ReleaseJson(body, digest: "\"sha256:12\""), now) is { Url: null }, "no usable checksum, no download");
        foreach (var bad in new[] { "{", "[]", "{}", "{\"tag_name\":\"v9.0\"}", "{\"tag_name\":5}" }) Throws<IOException>(() => Updates.Parse(bad, now), "odd answer: " + bad);

        T Do<T>(Task<T> t) => t.GetAwaiter().GetResult();
        var web = Web(body); var u = new Updates(web); var dir = Fresh(); var seen = new List<int>();
        Eq(n, Do(u.Check(now, default)), "check"); Is(web.Asked[0].Headers.ToString().Trim() == "User-Agent: BrainyCleaner", "sends nothing but the program name: " + web.Asked[0].Headers);
        var file = Do(u.Download(n, dir, new Steps(seen.Add), default));
        Is(file == Path.Combine(dir, n.FileName) && File.ReadAllBytes(file).SequenceEqual(body), "downloaded"); Is(seen.Count > 1 && seen[^1] == 100, "progress: " + string.Join(",", seen));
        try { Is(File.ReadAllText(file + ":Zone.Identifier").Contains("ZoneId=3"), "marked as from the internet"); } catch (Exception e) when (e is IOException or NotSupportedException) { Console.WriteLine("  no zone mark on this drive"); }
        var asked = web.Asked.Count; Eq(file, Do(u.Download(n, dir, null, default)), "the same file is not downloaded twice"); Eq(asked, web.Asked.Count, "no request");
        File.WriteAllText(file, "mine"); Eq(Path.Combine(dir, "BrainyCleaner-9.1.0 (1).exe"), Do(u.Download(n, dir, null, default)), "another file with that name is kept"); Eq("mine", File.ReadAllText(file), "its content");
        var changed = (byte[])body.Clone(); changed[5] ^= 1;
        foreach (var sent in new[] { changed, body[..1000], [.. body, 1] })
        { var d = Fresh(); Throws<IOException>(() => Do(new Updates(Web(body, sent: sent)).Download(n, d, null, default)), $"wrong file of {sent.Length} is refused"); Is(Directory.GetFiles(d).Length == 0, "nothing left behind"); }
        using var stop = new CancellationTokenSource(); var d2 = Fresh();
        Throws<OperationCanceledException>(() => Do(u.Download(n, d2, new Steps(_ => stop.Cancel()), stop.Token)), "cancel"); Is(Directory.GetFiles(d2).Length == 0, "partial file removed");
        Is(Do(new Updates(new FakeWeb(_ => new(System.Net.HttpStatusCode.NotFound))).Check(now, default)) is null, "no release yet");
        Throws<HttpRequestException>(() => Do(new Updates(new FakeWeb(_ => new(System.Net.HttpStatusCode.Forbidden))).Check(now, default)), "refused by GitHub");
        Is(ErrorText.Of(new HttpRequestException("x")).StartsWith("GitHub에 연결"), "korean network error");
        var store = new BackupStore(Fresh(), false); Is(store.ChecksUpdates, "on by default"); store.ChecksUpdates = false; Is(!store.ChecksUpdates, "off"); store.ChecksUpdates = true; Is(store.ChecksUpdates, "on again");
    }

    /// <summary>화면낭독기가 읽을 이름, 겹치는 Alt 단축키, 키보드로 갈 수 없는 컨트롤을 점검한다.</summary>
    private static void Ui()
    {
        Program.Setup();
        using var form = new MainForm(new BackupStore(Fresh()), false);
        form.Show(); Application.DoEvents();
        Eq("PC 상태|임시 파일과 브라우저|큰 파일 찾기|프로그램 제거|시작 프로그램|서비스|성능 설정", string.Join("|", form.Pages.Select(p => p.Title)), "tab order");
        var letters = new Dictionary<char, HashSet<string>>();
        for (var i = 0; i < form.Pages.Count; i++) { form.GoTo(i); Wait(); Eq(form.Pages[i], form.Current, "go to tab"); Check(form, letters); }
        foreach (var page in new Func<ShellForm, ToolPage>[] { f => new SchedulePage(f), f => new RegistryPage(f), f => new RestorePage(f) })
        {
            using var w = new ToolWindow(form, page);
            w.Show(); Wait(); Check(w, letters);
            Is(w.Text.Contains(w.Current.Title) && w.Text.Contains(Application.ProductVersion), "window title: " + w.Text);
            Is(w.ActiveControl is ListView or Panel, "window focuses its list"); w.Close(); Is(!w.Visible, "window closes");
        }
        // 단추로 연 창을 Esc로 닫으면 그 단추로 돌아오고, 창 안에서 연 창도 마찬가지다.
        form.GoTo(3); Wait();
        Button Find(Control c, string t) => All(c).OfType<Button>().Single(b => b.Text.StartsWith(t));
        void After(Action a) { var t = new System.Windows.Forms.Timer { Interval = 700 }; t.Tick += (_, _) => { t.Dispose(); a(); }; t.Start(); }
        ToolWindow Top() => Application.OpenForms.OfType<ToolWindow>().Last();
        void Esc(Control c) => PostMessage(c.Handle, 0x100, (nint)Keys.Escape, 1);
        var inner = false;
        After(() =>
        {
            var reg = Top(); var back = Find(reg, "백업에서");
            After(() => Esc(Top().Current.Body.Controls.OfType<ListView>().Single()));
            back.PerformClick();
            inner = Top() == reg && reg.ActiveControl == back;
            Esc(back);
        });
        var open = Find(form.Current.Body, "남은 정보"); open.PerformClick();
        Is(inner, "inner window returns to its button"); Is(!Application.OpenForms.OfType<ToolWindow>().Any() && form.ActiveControl == open, "Esc closes the window and returns to the button");
        form.GoTo(6); Wait(); Eq("성능 설정", form.Current.Title, "tabs still work after closing");
        // 무언가를 바꾸는 단추의 글자는 어느 화면에서나 같은 뜻이어야 한다.
        var allowed = new Dictionary<char, string[]>
        {
            ['D'] = ["선택한 항목 정리", "휴지통으로 보내기"], ['U'] = ["제거"], ['E'] = ["사용", "예약 저장"], ['X'] = ["사용 안 함", "예약 끄기"], ['K'] = ["프로그램 종료"],
            ['S'] = ["시작"], ['P'] = ["중지"], ['T'] = ["시작 유형 바꾸기"], ['B'] = ["백업에서 되돌리기", "되돌리기", "원래 시작 유형으로", "원래 설정으로"],
            ['C'] = ["전원 모드 적용"], ['J'] = ["시각 효과 줄이기"], ['Z'] = ["드라이브 최적화"], ['R'] = ["검사", "찾기", "새로 고침"],
        };
        foreach (var (k, names) in allowed) Is(letters[k].SetEquals(names), $"Alt+{k} keeps one meaning: {string.Join(", ", letters[k])}");
    }

    private static T Private<T>(object o, Type t, string name) => (T)t.GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(o)!;
    private static string StatusOf(ShellForm f) => Private<TextBox>(f, typeof(ShellForm), "_status").Text;

    /// <summary>다음에 뜨는 안내창에 답하고, 그 창이 실제로 떴는지 돌려준다.</summary>
    private static bool Answer(int button, Action open, int times = 1)
    {
        var seen = 0; using var t = new System.Windows.Forms.Timer { Interval = 200 };
        t.Tick += (_, _) => { if (FindWindow("#32770", "Brainy Cleaner") is var h and not 0) { if (++seen == times) t.Stop(); PostMessage(h, 0x111, GetDlgItem(h, button) != 0 ? button : 2, 0); } }; // 확인 단추만 있는 안내창은 실제 윈도우에서 단추 번호가 2다.
        t.Start(); open(); Wait(); return seen == times;
    }

    // F6 상태 칸: 탭마다 자기 안내를 보여 주고, 이름과 돌아올 자리도 그 탭에 맞는지
    private static void StatusCell()
    {
        WindowsFormsSynchronizationContext.AutoInstall = false; SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var f = new MainForm(new BackupStore(Fresh()), false); f.Show(); Wait(2500);
        var box = Private<TextBox>(f, typeof(ShellForm), "_status"); var tabs = All(f).OfType<TabButton>().ToList();
        void Key(Keys k) { var m = new Message(); typeof(MainForm).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(f, [m, k]); }
        ListView L() => f.Current.Body.Controls.OfType<ListView>().Single();
        void Until(Func<bool> ok) { for (var k = 0; k < 200 && !ok(); k++) Wait(50); }
        string[] start = ["메모리", "준비됐습니다.", "준비됐습니다.", "설치된 프로그램", "시작 프로그램", "서비스", "전원 모드"];
        string[] names = ["PC 상태 탭 상태", "임시 파일과 브라우저 상태", "큰 파일 찾기 상태", "프로그램 제거 상태", "시작 프로그램 상태", "서비스 상태", "성능 설정 상태"];
        foreach (var round in new[] { "first", "again" })
            for (var i = 0; i < 7; i++)
            {
                f.GoTo(i); Wait(100); Until(() => box.Text.StartsWith(start[i]));
                Is(box.Text.StartsWith(start[i]), $"{round}: tab {i + 1} shows its own status: {box.Text}"); Eq(names[i], box.AccessibilityObject.Name, "status name");
                Key(Keys.F6); Is(box.Focused, "F6 goes to the status"); Key(Keys.F6); Is(tabs[i].Focused, "F6 returns to the tab");
            }
        f.GoTo(3); Wait(100); var b = All(f.Current.Body).OfType<Button>().First(x => x.Text.StartsWith("새로")); b.Focus(); Key(Keys.F6); Key(Keys.F6); Is(b.Focused, "F6 returns to the button");
        Key(Keys.F6); f.GoTo(4); Wait(100); box.Focus(); Key(Keys.F6); Is(L().Focused, "without a remembered place F6 goes to the list");
        // 검색한 개수
        f.GoTo(3); Wait(100); var all = Private<List<InstalledProgram>>(f.Current, typeof(ProgramsPage), "_all"); all.Clear();
        foreach (var n in new[] { "가", "나", "다" }) all.Add(new(Reg.Hklm, n, n, "", "", 1, null, "", false));
        var search = All(f.Current.Body).OfType<TextBox>().Single(); search.Text = "나"; Eq("설치된 프로그램 3개 중 검색에 맞는 1개를 표시합니다.", box.Text, "count after search"); search.Text = ""; Eq("설치된 프로그램 3개를 찾았습니다.", box.Text, "count without search");
        // 새로 고치는 중에 탭을 옮김
        f.Current.Reload(); f.GoTo(2); Wait(100); Eq("준비됐습니다.", box.Text, "refresh note stays on its tab"); Wait(3000); Eq("준비됐습니다.", box.Text, "the result does not show on another tab");
        f.GoTo(3); Wait(100); Is(box.Text.StartsWith("설치된 프로그램"), "the result is kept: " + box.Text);
        // 다른 탭에서 끝난 작업
        f.GoTo(1); Wait(100); var go = new ManualResetEventSlim();
        _ = f.Run(f.Pages[1], "검사하는 중입니다.", _ => { go.Wait(); return 1; }, _ => f.Say(f.Pages[1], "검사를 마쳤습니다.")); Eq("검사하는 중입니다.", box.Text, "job message on its tab");
        L().Items[0].Checked ^= true; Eq("검사하는 중입니다.", box.Text, "selection does not hide the job"); L().Items[0].Checked ^= true;
        f.GoTo(4); Wait(300); Is(box.Text.StartsWith("시작 프로그램") && box.Text.EndsWith(" 임시 파일과 브라우저 탭에서 시작한 작업이 진행 중입니다."), "job on another tab is named: " + box.Text);
        go.Set(); Wait(400); Is(box.Text.StartsWith("시작 프로그램") && box.Text.EndsWith(" 임시 파일과 브라우저: 검사를 마쳤습니다."), "result names its tab: " + box.Text); Is(tabs[4].Focused, "focus stays");
        f.GoTo(5); Wait(100); Is(box.Text.StartsWith("서비스") && !box.Text.Contains("검사를"), "named once"); f.GoTo(1); Wait(100); Eq("검사를 마쳤습니다.", box.Text, "and kept on its own tab");
        // 손상된 기록이 있어도 목록이 나오고 한 번 알린다.
        File.WriteAllText(Path.Combine(f.Store.Folder, "services.json"), "{"); f.GoTo(5); Wait(200); Is(Answer(1, () => { f.Current.Reload(); Wait(2500); }), "damaged record is told"); Is(L().Items.Count > 3 && box.Text.StartsWith("서비스"), "and the services are still listed: " + box.Text); f.GoTo(1); Wait(100);
        // 선택한 크기
        var sizes = Private<Dictionary<TempCategory, long>>(f.Current, typeof(TempPage), "_sizes"); foreach (ListViewItem i in L().Items) { i.Checked = false; sizes[(TempCategory)i.Tag!] = 1024; }
        L().Items[0].Checked = true; L().Items[1].Checked = true; Eq($"선택한 항목 2개, 모두 {Format.Bytes(2048)}입니다.", box.Text, "size follows the selection");
        sizes.Remove((TempCategory)L().Items[1].Tag!); L().Items[1].Checked = false; Eq($"선택한 항목 1개, 모두 {Format.Bytes(1024)}입니다.", box.Text, "after unchecking"); L().Items[0].Checked = false; Eq("선택한 항목이 없습니다.", box.Text, "nothing selected");
    }

    // 작업 중의 안내, 취소, 모두 선택, 켠 직후의 질문
    private static void Jobs()
    {
        WindowsFormsSynchronizationContext.AutoInstall = false; SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        const int no = 7; var store = new BackupStore(Fresh()); using var f = new MainForm(store, false); f.Show(); Wait(1500); f.GoTo(1); Wait(200);
        void Key(Keys k) { var m = new Message(); typeof(MainForm).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(f, [m, k]); }
        Button B(string t) => All(f.Current.Body).OfType<Button>().Single(x => x.Text.StartsWith(t)); ListView L() => f.Current.Body.Controls.OfType<ListView>().Single();
        var cancel = Private<Button>(f, typeof(ShellForm), "_cancel"); var go = new ManualResetEventSlim(); var done = 0;
        // 멈출 수 없는 작업
        _ = f.Run(f.Current, "서비스를 중지하는 중입니다.", () => { go.Wait(); return 1; }, _ => { done++; f.Say(f.Pages[1], "중지했습니다."); }); Is(!cancel.Enabled, "no cancel button for a job that cannot stop");
        Key(Keys.Escape); Eq("서비스를 중지하는 중입니다. 이 작업은 도중에 멈출 수 없습니다. 끝날 때까지 기다려 주세요.", StatusOf(f), "Esc explains"); Key(Keys.F5); Eq("서비스를 중지하는 중입니다. 다른 작업이 진행 중입니다. 끝난 뒤에 다시 시도해 주세요.", StatusOf(f), "another button keeps the progress");
        go.Set(); Wait(300); Is(done == 1 && StatusOf(f) == "중지했습니다.", "finished: " + StatusOf(f));
        // 작업 중에 새로 고치거나 선택을 바꿔도 진행 안내가 남는지
        foreach (var i in new[] { 0, 3, 4, 5, 6 })
        {
            f.GoTo(i); Wait(2500); go.Reset(); _ = f.Run(f.Current, "진행 안내.", () => { go.Wait(); return 1; }, _ => { });
            Key(Keys.F5); Wait(1500); Is(StatusOf(f).StartsWith("진행 안내. 다른 작업이"), $"{f.Current.Title}: F5 keeps the progress: {StatusOf(f)}");
            if (i == 6) Is(!Answer(no, () => B("시각 효과").PerformClick()), "no question while busy");
            if (i == 5) { All(f.Current.Body).OfType<CheckBox>().Single().Checked = false; Is(StatusOf(f).StartsWith("진행 안내. 서비스"), "filter keeps the progress: " + StatusOf(f)); }
            go.Set(); Wait(300);
        }
        f.GoTo(1); Wait(200); go.Reset(); _ = f.Run(f.Current, "진행 안내.", () => { go.Wait(); return 1; }, _ => { }); B("모두 선택").PerformClick(); Is(StatusOf(f).StartsWith("진행 안내. ") && StatusOf(f).Contains("선택했습니다."), "select all keeps the progress: " + StatusOf(f)); go.Set(); Wait(300);
        f.GoTo(2); Wait(300); var place = All(f.Current.Body).OfType<TextBox>().Single(); place.Text = "사진"; Is(Answer(1, () => B("찾기").PerformClick()), "incomplete folder is explained");
        Make(@"C:\bctest\typed\x.bin", 0, 10); place.Text = "\"C:\\bctest\\typed\""; B("찾기").PerformClick(); Wait(900); Eq(@"C:\bctest\typed", place.Text, "shows where it searches"); f.GoTo(1); Wait(200);
        // 멈추는 데 시간이 걸리는 작업
        go.Reset(); _ = f.Run(f.Current, "찾는 중입니다.", ct => { go.Wait(); ct.ThrowIfCancellationRequested(); return 1; }, _ => done++); Is(cancel.Enabled, "cancel button"); B("검사").PerformClick(); Eq("찾는 중입니다. 다른 작업이 진행 중입니다. 끝난 뒤에 다시 시도해 주세요. 취소는 Esc 키입니다.", StatusOf(f), "busy reminder");
        f.Note(f.Current, "찾는 중입니다. 50퍼센트."); Is(StatusOf(f).StartsWith("찾는 중입니다. 50퍼센트. 다른"), "progress goes on behind the reminder"); Key(Keys.Escape); Wait(900); Eq("찾는 중입니다. 50퍼센트. 취소하는 중입니다. 지금 처리하던 것만 마치고 멈춥니다.", StatusOf(f), "says it is stopping");
        go.Set(); Wait(300); Is(StatusOf(f) == "취소했습니다." && done == 1 && !f.Busy, "stopped: " + StatusOf(f));
        // 모두 선택
        B("모두 해제").PerformClick(); B("모두 선택").PerformClick(); var open = L().CheckedItems.Cast<ListViewItem>().Select(i => (TempCategory)i.Tag!).ToList(); Is(open.Count > 5 && open.All(c => !c.IsHistory && !c.IsRecycleBin), "select all leaves history and recycle bin out"); Is(StatusOf(f).StartsWith($"{open.Count}개 항목을 선택했습니다. 방문 기록과 휴지통은 빼고"), "and says so: " + StatusOf(f));
        var bin = L().Items.Cast<ListViewItem>().Single(i => i.Tag is TempCategory { IsRecycleBin: true }); bin.Checked = true; B("모두 선택").PerformClick(); Is(bin.Checked, "what was picked by hand stays"); B("모두 해제").PerformClick(); Eq(0, L().CheckedItems.Count, "select none");
        // 정리하다 취소
        var temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"); for (var i = 0; i < 4000; i++) Make($@"{temp}\bccancel\{i}.tmp", 30, 10); Make(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\WER\ReportArchive\a.wer"), 30, 10);
        foreach (var c in new[] { "wer", "usertemp" }) L().Items.Cast<ListViewItem>().Single(i => ((TempCategory)i.Tag!).Id == c).Checked = true;
        var order = new List<TempCategory> { TempCleaner.Categories.Single(c => c.Id == "wer"), TempCleaner.Categories.Single(c => c.Id == "usertemp") };
        Is(Answer(1, () => { _ = (Task)typeof(TempPage).GetMethod("Delete", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(f.Current, [order])!; var dir = temp + @"\bccancel"; for (var k = 0; k < 2000 && Directory.GetFiles(dir).Length == 4000; k++) Thread.Sleep(1); Key(Keys.Escape); Wait(1500); }), "cancelled cleaning reports");
        string Cell(string id) => L().Items.Cast<ListViewItem>().Single(i => ((TempCategory)i.Tag!).Id == id).SubItems[1].Text; Is(Cell("wer") == "정리함" && Cell("usertemp").StartsWith("취소함"), $"list shows what was done: {Cell("wer")}, {Cell("usertemp")}"); Is(StatusOf(f).StartsWith("취소했습니다. 사용자 임시 파일에서"), StatusOf(f));
        Directory.Delete(temp + @"\bccancel", true);
        // 다른 계정의 백업
        var file = store.SaveRegistry("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\BcOther]\r\n\"a\"=\"b\"\r\n", 1); var who = store.List()[0].User!; File.WriteAllText(file, File.ReadAllText(file).Replace(who, "S-1-5-21-1-1-1-1009"), System.Text.Encoding.Unicode);
        using (var w = new ToolWindow(f, s => new RestorePage(s))) { w.Show(); Wait(1200); var row = w.Current.Body.Controls.OfType<ListView>().Single().Items[0]; Is(row.SubItems[1].Text == "1개" && row.SubItems[2].Text == "다른 계정", "backup row"); Is(Answer(1, () => All(w.Current.Body).OfType<Button>().First(x => x.Text.StartsWith("되돌리기")).PerformClick()), "explains"); w.Close(); }
        using (var k = Reg.Open(Reg.Hkcu, @"Software\BcOther")) Is(k is null, "another account's entries are not put into this one");
        // 잠긴 기록
        File.WriteAllText(store.ScheduleLog, "x"); using (var w = new ToolWindow(f, s => new SchedulePage(s))) { w.Show(); Wait(1200); using (new FileStream(store.ScheduleLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Is(Answer(1, () => All(w.Current.Body).OfType<Button>().Single(x => x.Text.StartsWith("실행 기록")).PerformClick()), "locked log is explained"); w.Close(); }
        // 지원하지 않는 전원 모드
        using (var fresh = new MainForm(store, false)) { fresh.Show(); fresh.GoTo(6); Is(All(fresh.Current.Body).OfType<ComboBox>().All(c => c.SelectedIndex == -1 && !c.Enabled), "no mode is shown before the first read"); Wait(2500); } f.GoTo(6); Wait(300);
        if (PowerMode.Read() is null) Is(All(f.Current.Body).OfType<ComboBox>().All(c => c.SelectedIndex == -1 && !c.Enabled), "nor when unsupported");
        // 켠 직후에는 묻지 않는다.
        MainForm.Settle = TimeSpan.FromSeconds(4); try { using var g = new MainForm(store, false, new Updates(Web(new byte[10]))); Is(!Answer(no, () => { g.Show(); g.Activate(); Wait(2500); }), "quiet right after the start"); Is(Answer(no, () => Wait(5000), 2), "asks a little later"); } finally { MainForm.Settle = TimeSpan.Zero; }
        // 도움말 창
        var size = Size.Empty; var t = new System.Windows.Forms.Timer { Interval = 500 }; t.Tick += (_, _) => { t.Dispose(); var h = Application.OpenForms.Cast<Form>().Last(); size = h.Size; h.Close(); }; f.Font = new Font(f.Font.FontFamily, 22F); t.Start(); Key(Keys.F1); Is(size.Height > 640 || size.Height >= Screen.PrimaryScreen!.WorkingArea.Height - 80, $"help grows with the text: {size}");
    }

    private static void Ui2()
    {
        // 안내창이 닫힐 때 화면 스레드로 돌아오는 장치가 풀리지 않게 한다. 실제 앱에서는 Application.Run이 지켜 준다.
        WindowsFormsSynchronizationContext.AutoInstall = false; SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        const int yes = 6, no = 7; var store = new BackupStore(Fresh());
        using var form = new MainForm(store, false);
        form.Show(); Application.DoEvents(); Eq("읽는 중입니다.", StatusOf(form), "first tab is loading");
        form.GoTo(1); Wait(3000); Eq("준비됐습니다.", StatusOf(form), "loading note is cleared on another tab");
        form.GoTo(6); form.GoTo(1); Wait(3000); Eq("준비됐습니다.", StatusOf(form), "tuning tab clears its note too");
        form.GoTo(0); Wait(); form.Current.Reload(); Eq("새로 고치는 중입니다.", StatusOf(form), "refresh is announced"); for (var i = 0; i < 300 && StatusOf(form).StartsWith("새로"); i++) Wait(60); Is(StatusOf(form).StartsWith("메모리"), "result after refresh: " + StatusOf(form));
        // 정렬, 검색, 새로 읽기 뒤에도 고른 프로그램이 그대로인지
        form.GoTo(3); Wait(); var page = form.Current; var list = page.Body.Controls.OfType<ListView>().Single();
        InstalledProgram P(string n, long s) => new(Reg.Hklm, n, n, "", "", s, null, "", false);
        var all = Private<List<InstalledProgram>>(page, typeof(ProgramsPage), "_all"); all.Clear(); all.AddRange([P("가", 1), P("나", 2), P("다", 3), P("라", 4)]);
        var sort = All(page.Body).OfType<ComboBox>().Single(); var search = All(page.Body).OfType<TextBox>().Single();
        sort.SelectedIndex = 1; list.Items[3].Selected = true; Eq("가", list.SelectedItems[0].Text, "picked the smallest"); sort.SelectedIndex = 0;
        Eq("가", list.SelectedItems[0].Text, "sorting keeps the program"); list.Focus(); Is(list.Items[0].Focused, "focus follows"); list.Items[2].Selected = true; search.Text = "다"; search.Text = ""; Eq("다", list.SelectedItems[0].Text, "searching keeps the program");
        // 예약 창
        store.SaveSchedule(new(Frequency.Weekly, DayOfWeek.Friday, 1, 9, ["usertemp"]));
        ToolWindow Open() { var w = new ToolWindow(form, s => new SchedulePage(s)); w.Show(); Wait(1500); return w; }
        ComboBox Hour(ToolWindow w) => All(w.Current.Body).OfType<ComboBox>().Last();
        var w1 = Open(); Eq(9, Hour(w1).SelectedIndex, "saved schedule is shown"); Is(!Answer(yes, w1.Close) && !w1.Visible, "nothing changed: closes without asking");
        var w2 = Open(); Hour(w2).SelectedIndex = 20;
        Is(Answer(no, w2.Close) && w2.Visible && Hour(w2).SelectedIndex == 20, "no keeps the window and the value");
        Is(Answer(no, w2.Current.Reload) && Hour(w2).SelectedIndex == 20, "F5 and no keeps the value");
        Is(Answer(yes, () => { w2.Current.Reload(); }), "F5 asks"); Wait(1500); Eq(9, Hour(w2).SelectedIndex, "F5 and yes reads the saved schedule");
        Hour(w2).SelectedIndex = 21; Is(Answer(yes, w2.Close) && !w2.Visible, "yes closes");
        // 탭 이름 낭독: 초점이 탭에 온 뒤에 화면을 바꾸고, 처음 여는 탭의 안내는 상태 칸에만 쓴다.
        store.SaveSchedule(null); // 예약이 남아 있으면 새 창이 예약을 바꿀지 묻는다.
        using (var f = new MainForm(store, false))
        {
            f.Show(); Wait(1500); var tabs = All(f).OfType<TabButton>().ToList(); Is(tabs[0].Focused, "starts on the first tab"); Is(!All(f).OfType<TabControl>().Any(), "no tab group"); Is(All(f).Where(c => c is FlowLayoutPanel or TableLayoutPanel && c != tabs[0].Parent).All(c => c.AccessibilityObject.Name is "조건" or "단추" or "상태 영역"), "areas do not borrow another page's description");
            void Key(Keys k) { var m = new Message(); typeof(MainForm).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(f, [m, k]); }
            void At(int i, string what) => Is(tabs[i].Focused && tabs[i].Checked && tabs.Count(t => t.Checked) == 1 && tabs.Count(t => t.TabStop) == 1 && tabs[i].TabStop && f.Current == f.Pages[i], what);
            for (var i = 1; i < 7; i++)
            {
                var entered = 0; EventHandler seen = (_, _) => entered++; foreach (var c in All(f)) c.GotFocus += seen;
                Key(Keys.Right); At(i, $"right: tab {i + 1}"); Is(!f.Pages[i].Body.Visible && f.Pages[i - 1].Body.Visible, "the page changes after the focus");
                Wait(600); Is(f.Pages.Count(p => p.Body.Visible) == 1 && f.Pages[i].Body.Visible && tabs[i].Focused, "one page is shown"); Eq(1, entered, "focus moved once"); foreach (var c in All(f)) c.GotFocus -= seen;
                var l = f.Current.Body.Controls.OfType<ListView>().Single(); for (var k = 0; k < 200 && StatusOf(f).StartsWith("읽는"); k++) Wait(60);
                if (l.Items.Count > 0) { Is(l.FocusedItem is null, "filling the list does not take the focus mark"); l.Focus(); Is(l.Items[0].Focused && l.Items[0].Selected, "entering the list does"); tabs[i].Focus(); }
            }
            Key(Keys.Right); At(0, "wraps to the first"); Key(Keys.Left); At(6, "and back"); Key(Keys.Home); At(0, "home"); Key(Keys.End); At(6, "end"); Key(Keys.Down); At(6, "down stays"); Key(Keys.Control | Keys.D3); At(2, "Ctrl+3"); Key(Keys.Control | Keys.D8); At(2, "no eighth tab");
            Wait(200); f.Current.Body.Controls.OfType<ListView>().Single().Focus(); Key(Keys.Control | Keys.Tab); At(3, "Ctrl+Tab from the content"); Key(Keys.Control | Keys.Shift | Keys.Tab); At(2, "back"); Key(Keys.Control | Keys.PageDown); At(3, "Ctrl+PageDown"); Wait(300); Is(f.Pages[3].Body.Visible && f.Pages.Count(p => p.Body.Visible) == 1, "fast moves end on the right page");
            var o = tabs[3].AccessibilityObject; Is(o.Role == AccessibleRole.PageTab && o.Name == "프로그램 제거" && o.State.HasFlag(AccessibleStates.Selected) && !o.State.HasFlag(AccessibleStates.Checked) && !tabs[1].AccessibilityObject.State.HasFlag(AccessibleStates.Selected), $"tab information: {o.Role} {o.Name} {o.State}");
            tabs[1].PerformClick(); Wait(300); Is(f.Current == f.Pages[1] && f.Pages[1].Body.Visible, "mouse click");
            f.Close();
        }
        // 저장된 예약이 없을 때 F5
        store.SaveSchedule(null); var w3 = Open(); Hour(w3).SelectedIndex = 5; var sp = w3.Current; typeof(SchedulePage).GetField("_saved", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(sp, typeof(SchedulePage).GetMethod("Entered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(sp, null));
        Is(!Answer(yes, sp.Reload), "nothing to lose, no question"); Wait(1500); Eq(5, Hour(w3).SelectedIndex, "values stay after the schedule was turned off");
        Hour(w3).SelectedIndex = 6; Is(Answer(yes, sp.Reload), "changed values: asks"); Wait(1500); Eq(12, Hour(w3).SelectedIndex, "discarded values go back to the default"); w3.Close();
        // 더 작은 모니터
        var was = (form.Size, form.MinimumSize); typeof(ShellForm).GetMethod("FitToScreen", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(form, [new Size(600, 400)]);
        Is(form.Width <= 600 && form.Height <= 400, $"window shrinks to a smaller screen: {form.Size}"); Wait(); form.MinimumSize = was.Item2; form.Size = was.Item1;
        // 전원 모드를 읽기 전
        using (var w4 = new ToolWindow(form, s => new TuningPage(s)))
        {
            w4.Show(); Is(Answer(1, () => { try { typeof(TuningPage).GetMethod("SetPower", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w4.Current, null); } catch (Exception e) { Console.WriteLine(e); } }), "says something before the first read");
            w4.Close();
        }
        // 시작할 때의 새 버전 확인
        var web = Web(new byte[10]); store.ChecksUpdates = false;
        using (var f = new MainForm(store, false, new Updates(web))) { f.Show(); Wait(1500); Eq(0, web.Asked.Count, "turned off: no request at start"); Is(Answer(no, () => { f.CheckUpdates(false); Wait(1500); }), "asks before downloading"); Eq(1, web.Asked.Count, "only the check"); }
        store.ChecksUpdates = true;
        using (var f = new MainForm(store, false, new Updates(web))) { Is(Answer(no, () => { f.Show(); f.Activate(); Wait(4000); }, 2), "asks at start, then whether to remind"); Eq(2, web.Asked.Count, "one request at start"); Eq("9.1.0", store.SkippedVersion, "remembered"); }
        using (var f = new MainForm(store, false, new Updates(web))) { Is(!Answer(no, () => { f.Show(); f.Activate(); Wait(2500); }), "the declined version is not offered again"); Is(Answer(no, () => { f.CheckUpdates(false); Wait(1500); }), "the button still offers it"); }
        var none = Web([], "{\"tag_name\":\"v0.0.1\",\"assets\":[]}");
        using (var f = new MainForm(store, false, new Updates(none))) { Is(!Answer(1, () => { f.Show(); f.Activate(); Wait(2500); }), "silent when up to date"); Eq(1, none.Asked.Count, "checked"); Is(Answer(1, () => { f.CheckUpdates(false); Wait(1500); }), "button answers when up to date"); }
        // 모드가 세 가지에 없을 때
        form.GoTo(6); Wait(2000); var power = All(form.Current.Body).OfType<ComboBox>().First(); var pick = typeof(TuningPage).GetMethod("Pick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        pick.Invoke(null, [power, Guid.NewGuid()]); Eq("지금 설정 그대로", power.Text, "other mode is not shown as one of the three"); pick.Invoke(null, [power, Guid.NewGuid()]); Eq(4, power.Items.Count, "added once");
        pick.Invoke(null, [power, Guid.Empty]); Is(power.Text == "균형" && power.Items.Count == 3, "known mode");
        SmallWindow(form);
    }

    /// <summary>가장 작은 창에서도 목록이 보이는지</summary>
    private static void SmallWindow(MainForm form)
    {
        form.Size = form.MinimumSize;
        for (var i = 0; i < form.Pages.Count; i++)
        { form.GoTo(i); Wait(300); var l = form.Current.Body.Controls.OfType<ListView>().Single(); var row = l.Font.Height; Is(l.Height > row * 4, $"{form.Current.Title}: small window shows the list ({l.Height} for rows of {row}, {form.Size}, dpi {form.DeviceDpi})"); }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint h, int m, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")] private static extern nint FindWindow(string cls, string title);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint h, int id);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint h, int m, nint w, nint l);
    private static void Wait(int ms = 750) { for (var i = 0; i < ms / 30; i++) { Application.DoEvents(); Thread.Sleep(30); } }

    private static void Check(ShellForm form, Dictionary<char, HashSet<string>> letters)
    {
        var page = form.Current; var keys = new HashSet<char> { 'Q' }; var stops = new List<string>();
        foreach (var c in All(page.Body))
        {
            if (c is ListView or ButtonBase or TextBoxBase or ComboBox)
            {
                Is(!string.IsNullOrWhiteSpace(c.AccessibilityObject.Name), $"{page.Title}: {c.GetType().Name} has a name");
                Is(c.TabStop, $"{page.Title}: {c.Text} is reachable by keyboard");
            }
            if (c is ButtonBase or Label && Regex.Match(c.Text, "&([A-Z])") is { Success: true } m)
            {
                var k = m.Groups[1].Value[0]; Is(keys.Add(k), $"{page.Title}: duplicate Alt+{k}");
                if (!letters.TryGetValue(k, out var set)) letters[k] = set = [];
                set.Add(c.Text[..c.Text.IndexOf('(')]);
            }
            if (c is Button) Is(c.Text.Contains('&'), $"{page.Title}: {c.Text} has a shortcut");
        }
        for (var c = form.GetNextControl(page.Body, true); c is not null && page.Body.Contains(c); c = form.GetNextControl(c, true))
            if (c.TabStop && c.Enabled && c is ListView or ButtonBase or TextBoxBase or ComboBox) stops.Add(c.AccessibilityObject.Name ?? "");
        Console.WriteLine($"  {page.Title}: {string.Join(" > ", stops)}");
        Is(page.Body.Controls.OfType<ListView>().Single().Bounds.Height > 150, page.Title + ": list is visible");
    }

    private static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));
}
