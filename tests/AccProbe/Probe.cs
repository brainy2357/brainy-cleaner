using System.Diagnostics;
using System.Runtime.InteropServices;
using Accessibility;
using BrainyCleaner.App;
using BrainyCleaner.Core;

/// <summary>화면낭독기처럼 다른 프로세스에서 접근성 이벤트를 받아, 실제 화면이 전달하는 이름, 역할, 상태를 적는다. 정리 작업은 실행하지 않는다.</summary>
internal static class Probe
{
    private delegate void Hook(nint h, uint ev, nint hwnd, int obj, int child, uint thread, uint time);

    [STAThread]
    private static void Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args is ["--watch", var pid]) { Watch(uint.Parse(pid)); return; }
        if (args is ["--uia", var hwnd]) { Uia.Dump(nint.Parse(hwnd)); return; }
        BrainyCleaner.App.Program.Setup();
        var temp = Directory.CreateTempSubdirectory("brainy-probe").FullName;
        using var f = new MainForm(new BackupStore(temp, secure: false), false);
        f.Shown += async (_, _) =>
        {
            using var w = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--watch", Environment.ProcessId.ToString()]) { UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 })!;
            var events = w.StandardOutput.ReadToEndAsync();
            var steps = new List<(uint Time, string What)>();
            await Task.Delay(3000);
            var tabs = f.Controls.OfType<TabControl>().Single();
            ListView List() => f.Current.Controls.OfType<ListView>().Single();
            async Task Step(string what, Action a) { steps.Add(((uint)Environment.TickCount, what)); a(); await Task.Delay(600); }
            void Press(Control c, Keys k) { SendMessage(c.Handle, 0x100, (nint)k, 1); if (k == Keys.Space) SendMessage(c.Handle, 0x102, 32, 1); SendMessage(c.Handle, 0x101, (nint)k, 1); }
            for (var i = 1; i < 8; i++) { var n = i; await Step($"Ctrl+{n + 1}", () => f.GoTo(n)); }
            await Step("Ctrl+1", () => f.GoTo(0));
            await Step("Right on tabs", () => Press(tabs, Keys.Right));
            await Step("Left on tabs", () => Press(tabs, Keys.Left));
            await Step("focus list", () => List().Focus());
            await Step("Down", () => Press(List(), Keys.Down));
            await Step("Space", () => Press(List(), Keys.Space));
            await Step("Space", () => Press(List(), Keys.Space));
            await Step("Ctrl+4 from list", () => f.GoTo(3));
            await Step("Ctrl+1", () => f.GoTo(0));
            await Step("focus list", () => List().Focus());
            await Step("next tab while list has focus", () => tabs.SelectedIndex = 1);
            await Step("Ctrl+1", () => f.GoTo(0));
            w.Kill();
            Report(steps, await events);
            Console.WriteLine("--- UIA");
            using var u = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--uia", f.Handle.ToString()]) { UseShellExecute = false })!;
            using var limit = new CancellationTokenSource(20000);
            try { await u.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { u.Kill(); Console.WriteLine("UIA 시간 초과"); }
            f.BeginInvoke(() => HelpText.Show(f));
            await Task.Delay(1000);
            var help = Application.OpenForms.Cast<Form>().Single(x => x != f);
            Console.WriteLine($"--- 도움말 창: 제목 '{help.Text}', 본문 첫 줄 '{help.Controls.OfType<TextBox>().Single().Lines[0]}'");
            help.Close();
            await Task.Delay(300);
            f.Close();
        };
        Application.Run(f);
        Directory.Delete(temp, true);
    }

    /// <summary>이벤트를 발생한 순서로 정렬해 단계별로 적는다. +숫자는 단계를 시작한 뒤 지난 밀리초다.</summary>
    private static void Report(List<(uint Time, string What)> steps, string events)
    {
        var all = events.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split('\t', 3))
            .Select(p => (Seq: int.Parse(p[0]), Time: uint.Parse(p[1]), Text: p[2])).OrderBy(e => e.Seq).ToList();
        for (var i = 0; i < steps.Count; i++)
        {
            Console.WriteLine("--- " + steps[i].What);
            foreach (var e in all.Where(e => e.Time >= steps[i].Time && (i + 1 == steps.Count || e.Time < steps[i + 1].Time)))
                Console.WriteLine($"    #{e.Seq} +{e.Time - steps[i].Time} {e.Text}");
        }
    }

    private static void Watch(uint pid)
    {
        var count = 0;
        Hook cb = (_, ev, hwnd, obj, child, _, time) =>
        {
            if (obj != -4 || ev is not (0x8005 or 0x800A)) return;
            var seq = ++count; // 아래 호출 중에 다음 이벤트가 먼저 끝날 수 있어, 들어온 순서를 여기서 정한다.
            var text = "(없음)";
            if (AccessibleObjectFromEvent(hwnd, (uint)obj, (uint)child, out var a, out var c) >= 0 && a is not null)
            {
                string Try(Func<object?> g) { try { return g()?.ToString() ?? "null"; } catch (Exception e) { return "!" + e.GetType().Name; } }
                text = $"name='{Try(() => a.get_accName(c))}' role={Try(() => a.get_accRole(c))} state={Try(() => a.get_accState(c) is int s ? "0x" + s.ToString("x") : null)} desc='{Try(() => a.get_accDescription(c))}'";
            }
            Console.WriteLine($"{seq}\t{time}\t{(ev == 0x8005 ? "FOCUS" : "STATE")} child {child}: {text}");
        };
        SetWinEventHook(0x8005, 0x800C, 0, cb, pid, 0, 0);
        Application.Run();
        GC.KeepAlive(cb);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint h, int m, nint w, nint l);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint mod, Hook cb, uint pid, uint tid, uint flags);
    [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromEvent(nint hwnd, uint obj, uint child, out IAccessible a, [MarshalAs(UnmanagedType.Struct)] out object c);
}
