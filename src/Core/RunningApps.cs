using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BrainyCleaner.Core;

public sealed record AppProcess(int Id, DateTime Started);
/// <summary>실행 파일이 같은 프로세스를 하나로 묶은 것. Blocked가 null이 아니면 종료할 수 없는 이유다.</summary>
public sealed record RunningApp(string Name, string Path, long Memory, double Cpu, IReadOnlyList<AppProcess> Processes, string? Blocked)
{
    public string? Caution => AssistiveTech.Caution([Name, System.IO.Path.GetFileName(Path)]);
}

public static class RunningApps
{
    private sealed record Sample(int Id, string ProcessName, int Session, long Memory, TimeSpan? Cpu, DateTime? Started, string? Path, bool Critical, bool UiAccess);

    /// <summary>1초 간격으로 두 번 재어 그동안의 CPU 사용률을 구한다.</summary>
    public static List<RunningApp> List(CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var before = CpuTimes();
        ct.WaitHandle.WaitOne(1000);
        ct.ThrowIfCancellationRequested();
        var now = Snapshot();
        var span = clock.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
        var mySession = Session();
        return now.GroupBy(s => s.Path ?? s.ProcessName, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var path = g.First().Path;
            var (title, company) = Describe(path);
            var name = title.Length > 0 ? title : g.First().ProcessName;
            var cpu = g.Sum(s => s.Cpu is { } c && s.Started is { } t && before.TryGetValue((s.Id, t), out var old) ? (c - old).TotalMilliseconds : 0);
            return new RunningApp(name, path ?? "", g.Sum(s => s.Memory), Math.Clamp(cpu * 100 / span, 0, 100),
                g.Where(s => s.Started is not null).Select(s => new AppProcess(s.Id, s.Started!.Value)).ToList(),
                g.Select(s => WhyBlocked(s, mySession, title, company)).FirstOrDefault(w => w is not null));
        }).OrderByDescending(a => a.Memory).ToList();
    }

    /// <summary>확실히 사용자가 연 일반 프로그램일 때만 null을 돌려준다.</summary>
    private static string? WhyBlocked(Sample s, int mySession, string title, string company)
    {
        if (s.Id == Environment.ProcessId || string.Equals(s.Path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return "이 프로그램";
        // 화면낭독기는 다른 프로그램의 화면을 다루는 권한(uiAccess)으로 실행되는 일이 많아, 이름을 몰라도 알아볼 수 있다.
        if (s.UiAccess || AssistiveTech.Matches(s.ProcessName, s.Path, title, company)) return "화면낭독기 또는 보조 프로그램";
        if (s.Path is null || s.Started is null || s.Critical || IsUnder(s.Path, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) && !IsPlainApp(s.Path)) return "윈도우 필수";
        if (IsSystemPart(s.Path, title)) return "윈도우 보안 또는 구성 요소";
        if (s.Session != mySession) return "서비스";
        return null;
    }

    /// <summary>윈도우 폴더 밖에 설치되는 Defender와, WindowsApps에 있는 윈도우 기본 구성 요소(MicrosoftWindows로 시작하는 꾸러미).</summary>
    public static bool IsSystemPart(string path, string title) =>
        title.Contains("Defender", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\Windows Defender", StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\WindowsApps\MicrosoftWindows.", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\WindowsApps\Microsoft.SecHealthUI", StringComparison.OrdinalIgnoreCase);

    /// <summary>윈도우 폴더에 있지만 사용자가 여닫는 일반 프로그램. 윈도우 10의 메모장과 그림판이 그렇다.</summary>
    public static bool IsPlainApp(string path)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return new[] { "notepad.exe", "mspaint.exe" }.Any(n => new[] { "", "System32", "SysWOW64" }.Any(d => path.Equals(System.IO.Path.Combine(win, d, n), StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsUnder(string path, string folder) => path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static int Session() { using var p = Process.GetCurrentProcess(); return p.SessionId; }

    private static Dictionary<(int, DateTime), TimeSpan> CpuTimes()
    {
        var d = new Dictionary<(int, DateTime), TimeSpan>();
        foreach (var p in Process.GetProcesses())
            using (p) if (Try(() => p.TotalProcessorTime) is { } c && Try(() => p.StartTime) is { } t) d[(p.Id, t)] = c;
        return d;
    }

    private static List<Sample> Snapshot()
    {
        var list = new List<Sample>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                if (p.Id is 0) continue; // 유휴 시간
                var (path, critical, ui) = Inspect(p.Id);
                list.Add(new(p.Id, p.ProcessName, p.SessionId, p.PrivateMemorySize64, Try(() => p.TotalProcessorTime), Try(() => p.StartTime), path, critical, ui));
            }
        return list;
    }

    private static T? Try<T>(Func<T> read) where T : struct
    {
        try { return read(); } catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { return null; } // 보호된 프로세스이거나 방금 끝남
    }

    private static (string Title, string Company) Describe(string? path)
    {
        if (path is null) return ("", "");
        try { var v = FileVersionInfo.GetVersionInfo(path); return (v.FileDescription?.Trim() ?? "", v.CompanyName?.Trim() ?? ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ("", ""); }
    }

    private static (string? Path, bool Critical, bool UiAccess) Inspect(int id)
    {
        var h = OpenProcess(0x1000, false, id);
        if (h == 0) return (null, false, false);
        try
        {
            var buf = new char[32768]; var n = buf.Length;
            var path = QueryFullProcessImageName(h, 0, buf, ref n) ? new string(buf, 0, n) : null;
            // 확인하지 못하면 필수로 본다.
            bool critical;
            try { critical = !IsProcessCritical(h, out var c) || c; } catch (EntryPointNotFoundException) { critical = false; } // Wine에는 이 함수가 없다.
            var ui = false;
            if (OpenProcessToken(h, 8, out var token))
            {
                if (GetTokenInformation(token, 26, out var flag, 4, out _)) ui = flag != 0;
                CloseHandle(token);
            }
            return (path, critical, ui);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>목록을 만든 뒤 번호가 다른 프로그램에 다시 쓰였을 수 있으므로, 시작 시각과 경로가 같고 지금도 막히지 않은 것만 돌려준다.</summary>
    private static List<Process> Alive(RunningApp app)
    {
        var list = new List<Process>();
        var (title, company) = Describe(app.Path);
        var mySession = Session();
        foreach (var a in app.Processes)
        {
            Process p;
            try { p = Process.GetProcessById(a.Id); } catch (ArgumentException) { continue; }
            // 여기서 Handle을 열어 두면 그 뒤로는 번호가 재사용되지 않는다.
            if (Try(() => p.Handle) is not null && Try(() => p.StartTime) == a.Started && Inspect(a.Id) is var (path, critical, ui) && string.Equals(path, app.Path, StringComparison.OrdinalIgnoreCase)
                && Try(() => p.HasExited) == false
                && WhyBlocked(new(a.Id, p.ProcessName, p.SessionId, 0, null, a.Started, path, critical, ui), mySession, title, company) is null) list.Add(p);
            else p.Dispose();
        }
        return list;
    }

    private static void Guard(RunningApp app)
    {
        if (app.Blocked is not null || app.Path.Length == 0) throw new InvalidOperationException($"{app.Name}은(는) 종료할 수 없습니다.");
    }

    /// <summary>창을 닫아 달라고 부탁하고 기다린다. 부탁할 창이 하나도 없었으면 false.</summary>
    public static bool Close(RunningApp app, TimeSpan wait, CancellationToken ct)
    {
        Guard(app);
        var ps = Alive(app);
        try
        {
            var asked = ps.Count(p => Try(() => p.CloseMainWindow()) == true);
            var until = Stopwatch.StartNew();
            while (asked > 0 && until.Elapsed < wait && ps.Any(p => Try(() => p.HasExited) == false)) { ct.ThrowIfCancellationRequested(); ct.WaitHandle.WaitOne(200); }
            return asked > 0;
        }
        finally { foreach (var p in ps) p.Dispose(); }
    }

    /// <summary>강제로 끝낸다. 남아 있는 프로세스 수를 돌려준다.</summary>
    public static int Kill(RunningApp app)
    {
        Guard(app);
        var ps = Alive(app);
        try
        {
            foreach (var p in ps) try { p.Kill(); } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            foreach (var p in ps) Try(() => p.WaitForExit(3000));
            return ps.Count(p => Try(() => p.HasExited) == false);
        }
        finally { foreach (var p in ps) p.Dispose(); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] private static extern bool QueryFullProcessImageName(nint h, uint flags, [Out] char[] buf, ref int len);
    [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(nint h, out bool critical);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(nint h, uint access, out nint token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(nint token, int cls, out int info, int len, out int got);
}
