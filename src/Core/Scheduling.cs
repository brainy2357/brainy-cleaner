using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace BrainyCleaner.Core;

public enum Frequency { Daily, Weekly, Monthly }

public sealed record Schedule(Frequency Frequency, DayOfWeek Weekday, int DayOfMonth, int Hour, string[] Categories)
{
    public string Describe() => (Frequency switch
    {
        Frequency.Daily => "매일",
        Frequency.Weekly => "매주 " + WeekdayText(Weekday),
        _ => $"매월 {DayOfMonth}일",
    }) + " " + HourText(Hour);

    public static string WeekdayText(DayOfWeek d) => new[] { "일요일", "월요일", "화요일", "수요일", "목요일", "금요일", "토요일" }[(int)d];
    public static string HourText(int h) => (h < 12 ? "오전 " : "오후 ") + (h % 12 == 0 ? 12 : h % 12) + "시";
}

/// <summary>윈도우 작업 스케줄러에 등록한다. 상주 프로그램을 따로 두지 않는다.</summary>
public static class Scheduling
{
    public const string TaskName = "Brainy Cleaner 예약 정리";
    public const string Switch = "--scheduled-clean";

    /// <summary>예약 작업은 확인창 없이 관리자 권한으로 돈다. 다른 프로그램이 실행 파일을 바꿔치기하지 못하도록 Program Files의 사본만 등록한다.</summary>
    public static string InstalledExe =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Brainy Cleaner", "BrainyCleaner.exe");

    /// <summary>휴지통과 방문 기록은 되돌릴 수 없는 개인 자료이므로 예약 대상에서 뺀다.</summary>
    public static IEnumerable<TempCategory> Allowed => TempCleaner.Categories.Where(c => !c.IsRecycleBin && !c.IsHistory);

    /// <summary>예약이 쓰는 사본의 버전. 사본이 없으면 null.</summary>
    public static string? InstalledVersion => File.Exists(InstalledExe) ? FileVersionInfo.GetVersionInfo(InstalledExe).ProductVersion : null;

    /// <summary>예전 버전에서 저장한 예약에서 지금은 지원하지 않는 항목을 뺀다.</summary>
    public static Schedule Supported(Schedule s) => s with { Categories = s.Categories.Where(id => Allowed.Any(c => c.Id == id)).ToArray() };

    public static void Enable(Schedule s, BackupStore store, string currentExe)
    {
        if (!currentExe.Equals(InstalledExe, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(InstalledExe)!);
            File.Copy(currentExe, InstalledExe, true);
        }
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var xml = Path.Combine(store.Folder, "task.xml");
        File.WriteAllText(xml, BuildXml(s, sid, InstalledExe, FirstDay(s, DateTime.Now)), Encoding.Unicode);
        try { Run("/Create", "/TN", TaskName, "/XML", xml, "/F"); }
        finally { File.Delete(xml); }
        store.SaveSchedule(s);
    }

    public static void Disable(BackupStore store)
    {
        if (Exists()) Run("/Delete", "/TN", TaskName, "/F");
        store.SaveSchedule(null);
    }

    public static bool Exists()
    {
        using var p = Start("/Query", "/TN", TaskName);
        return p.ExitCode == 0;
    }

    /// <summary>오늘 그 시각이 이미 지났으면 내일부터 시작한다. 놓친 예약은 바로 실행하도록 해 두었으므로, 오늘로 적으면 저장하자마자 정리할 수 있다.</summary>
    public static DateTime FirstDay(Schedule s, DateTime now) => now.Date.AddDays(now >= now.Date.AddHours(s.Hour) ? 1 : 0);

    public static string BuildXml(Schedule s, string sid, string exe, DateTime startDay)
    {
        var start = startDay.Date.AddHours(s.Hour).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var when = s.Frequency switch
        {
            Frequency.Daily => "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>",
            Frequency.Weekly => $"<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><{s.Weekday} /></DaysOfWeek></ScheduleByWeek>",
            _ => $"<ScheduleByMonth><DaysOfMonth><Day>{s.DayOfMonth}</Day></DaysOfMonth><Months>"
                + string.Concat(CultureInfo.InvariantCulture.DateTimeFormat.MonthNames.Where(m => m.Length > 0).Select(m => $"<{m} />")) + "</Months></ScheduleByMonth>",
        };
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><CalendarTrigger><StartBoundary>{start}</StartBoundary><Enabled>true</Enabled>{when}</CalendarTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <ExecutionTimeLimit>PT1H10M</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>{Switch}</Arguments></Exec></Actions>
            </Task>
            """;
    }

    /// <summary>예약 시각에 화면 없이 실행된다. 결과는 기록 파일에만 남겨 화면낭독기 사용자의 작업을 끊지 않는다.</summary>
    public static void RunNow(BackupStore store) => RunNow(store, TimeSpan.FromHours(1));

    /// <summary>윈도우가 강제로 끝내면 기록을 남길 수 없으므로, 그보다 먼저 스스로 멈추고 적는다.</summary>
    public static void RunNow(BackupStore store, TimeSpan limit)
    {
        using var stop = new CancellationTokenSource(limit);
        while (store.TakeProblem() is { } p) Log(store, p.ReplaceLineEndings(" "));
        try { if (store.LoadSchedule() is { } s) Log(store, Clean(s, limit, stop.Token)); }
        catch (Exception e)
        {
            // 화면 없이 도는 작업이라 기록에 남기지 않으면 실패한 것을 알 수 없다.
            Log(store, "정리하지 못했습니다. " + ErrorText.Of(e) + (e is System.Text.Json.JsonException ? " 예약 설정 창에서 예약을 다시 저장해 주세요." : ""));
            throw;
        }
    }

    private static string Clean(Schedule s, TimeSpan limit, CancellationToken ct)
    {
        long n = 0, b = 0; var notes = new List<string>();
        foreach (var c in Allowed.Where(c => s.Categories.Contains(c.Id)))
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var r = TempCleaner.Clean(c, ct);
                n += r.Files; b += r.Bytes;
                if (r.Blocked) notes.Add(c.Name + "은(는) 브라우저가 실행 중이라 건너뜀");
                if (TempCleaner.SkippedRoots(c) is { Count: > 0 } linked) notes.Add(c.Name + ": 다른 위치로 연결되었거나 읽을 수 없어 건너뜀, " + string.Join(", ", linked));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { notes.Add(c.Name + ": " + ErrorText.Of(e)); }
            catch (OperationCanceledException) { notes.Add($"{limit.TotalMinutes:0}분이 지나 {c.Name}에서 멈춤. 나머지는 다음 예약 때 정리"); break; }
        }
        return $"파일 {n:N0}개, {Format.Bytes(b)} 정리" + (notes.Count > 0 ? ". " + string.Join(", ", notes) : "");
    }

    private static void Log(BackupStore store, string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm} {text}";
        for (var tries = 0; ; tries++)
            try
            {
                var old = File.Exists(store.ScheduleLog) ? File.ReadLines(store.ScheduleLog).Take(99).ToList() : [];
                File.WriteAllLines(store.ScheduleLog, old.Prepend(line));
                return;
            }
            catch (IOException) when (tries < 5) { Thread.Sleep(500); } // 기록을 보고 있는 프로그램이 잠깐 잡고 있을 수 있다.
    }

    private static void Run(params string[] args)
    {
        using var p = Start(args);
        if (p.ExitCode != 0) throw new IOException($"윈도우 작업 스케줄러가 요청을 거부했습니다. (종료 코드 {p.ExitCode})");
    }

    private static Process Start(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new IOException("작업 스케줄러를 실행하지 못했습니다.");
        p.WaitForExit();
        return p;
    }
}
