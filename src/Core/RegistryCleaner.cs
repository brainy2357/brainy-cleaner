namespace BrainyCleaner.Core;

/// <summary>ValueName이 null이면 키 전체, 아니면 값 하나를 뜻한다.</summary>
public sealed record RegIssue(string Category, string Hive, string KeyPath, string? ValueName, string Title, string MissingTarget)
{
    public string FullPath => $@"{Hive}\{KeyPath}" + (ValueName is null ? "" : " : " + ValueName);
}

public sealed record RegCleanResult(int Deleted, IReadOnlyList<string> Failures, string? BackupFile);

/// <summary>가리키는 파일이 확실히 없는 항목만 찾는다. COM, 형식 라이브러리처럼 오판 위험이 큰 영역은 일부러 다루지 않는다.</summary>
public static class RegistryCleaner
{
    private const string Cv = @"Microsoft\Windows\CurrentVersion";
    private static readonly string[] SoftwareRoots = [@"SOFTWARE\", @"SOFTWARE\WOW6432Node\"];

    public static List<RegIssue> Scan(CancellationToken ct = default)
    {
        var list = new List<RegIssue>();
        foreach (var sw in SoftwareRoots)
        {
            ScanUninstall(list, Reg.Hklm, sw + Cv + @"\Uninstall", ct);
            ScanRun(list, Reg.Hklm, sw + Cv + @"\Run", ct);
            ScanSharedDlls(list, sw + Cv + @"\SharedDLLs", ct);
        }
        ScanUninstall(list, Reg.Hkcu, @"SOFTWARE\" + Cv + @"\Uninstall", ct);
        ScanRun(list, Reg.Hkcu, @"SOFTWARE\" + Cv + @"\Run", ct);
        ScanAppPaths(list, Reg.Hklm, ct);
        ScanAppPaths(list, Reg.Hkcu, ct);
        ScanMuiCache(list, ct);
        // WOW6432Node의 일부 키는 64비트 쪽과 같은 키를 가리키므로 중복을 없앤다.
        return list.DistinctBy(i => (i.Hive, i.KeyPath.ToUpperInvariant(), i.ValueName?.ToUpperInvariant())).ToList();
    }

    private static void ScanUninstall(List<RegIssue> list, string hive, string path, CancellationToken ct)
    {
        using var root = Reg.Open(hive, path);
        foreach (var sub in root?.GetSubKeyNames() ?? [])
        {
            ct.ThrowIfCancellationRequested();
            using var k = Reg.Open(hive, path + "\\" + sub);
            if (k is null) continue;
            var name = k.Str("DisplayName");
            if (string.IsNullOrWhiteSpace(name) || k.Int("WindowsInstaller") == 1 || k.Int("SystemComponent") == 1) continue;
            var exe = CommandLine.Split(k.Str("UninstallString")).Exe;
            if (PathProbe.Check(exe) != Presence.Missing) continue;
            // 제거 프로그램이 없어도 설치 폴더나 아이콘이 남아 있으면 아직 쓰는 프로그램일 수 있다.
            if (!GoneOrEmpty(k.Str("InstallLocation")) || !GoneOrEmpty(IconFile(k.Str("DisplayIcon")))) continue;
            list.Add(new("없어진 프로그램의 제거 정보", hive, path + "\\" + sub, null, name, exe));
        }
    }

    private static bool GoneOrEmpty(string? p) => string.IsNullOrWhiteSpace(p) || PathProbe.Check(p) == Presence.Missing;

    private static string? IconFile(string? icon)
    {
        if (icon is null) return null;
        var comma = icon.LastIndexOf(',');
        return comma > 0 && int.TryParse(icon[(comma + 1)..].Trim(), out _) ? icon[..comma] : icon;
    }

    private static void ScanRun(List<RegIssue> list, string hive, string path, CancellationToken ct)
    {
        using var k = Reg.Open(hive, path);
        foreach (var n in k?.GetValueNames() ?? [])
        {
            ct.ThrowIfCancellationRequested();
            var exe = CommandLine.Split(k!.Str(n)).Exe;
            // 확장자가 없으면 경로를 잘못 나눴을 수 있으므로 건너뛴다.
            if (Path.HasExtension(exe) && PathProbe.Check(exe) == Presence.Missing)
                list.Add(new("없어진 파일의 시작 프로그램 등록", hive, path, n, n.Length == 0 ? "(기본값)" : n, exe));
        }
    }

    private static void ScanSharedDlls(List<RegIssue> list, string path, CancellationToken ct)
    {
        using var k = Reg.Open(Reg.Hklm, path);
        foreach (var n in k?.GetValueNames() ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (PathProbe.Check(n) == Presence.Missing)
                list.Add(new("없어진 공유 파일 정보", Reg.Hklm, path, n, Path.GetFileName(n.TrimEnd('\\')), n));
        }
    }

    private static void ScanAppPaths(List<RegIssue> list, string hive, CancellationToken ct)
    {
        const string path = @"SOFTWARE\" + Cv + @"\App Paths";
        using var root = Reg.Open(hive, path);
        foreach (var sub in root?.GetSubKeyNames() ?? [])
        {
            ct.ThrowIfCancellationRequested();
            using var k = Reg.Open(hive, path + "\\" + sub);
            var target = k?.Str("")?.Trim().Trim('"');
            if (k is not null && k.SubKeyCount == 0 && Path.HasExtension(target) && PathProbe.Check(target) == Presence.Missing)
                list.Add(new("없어진 프로그램의 실행 경로", hive, path + "\\" + sub, null, sub, target!));
        }
    }

    private static void ScanMuiCache(List<RegIssue> list, CancellationToken ct)
    {
        const string path = @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        using var k = Reg.Open(Reg.Hkcu, path);
        foreach (var n in k?.GetValueNames() ?? [])
        {
            ct.ThrowIfCancellationRequested();
            var file = new[] { ".FriendlyAppName", ".ApplicationCompany" }
                .Where(s => n.EndsWith(s, StringComparison.OrdinalIgnoreCase)).Select(s => n[..^s.Length]).FirstOrDefault();
            if (file is not null && PathProbe.Check(file) == Presence.Missing)
                list.Add(new("없어진 프로그램의 이름 기록", Reg.Hkcu, path, n, Path.GetFileName(file), file));
        }
    }

    /// <summary>다시 검사해 여전히 문제인 항목만, 백업 파일을 디스크에 쓴 다음에 삭제한다.</summary>
    public static RegCleanResult Clean(IReadOnlyCollection<RegIssue> selected, BackupStore store)
    {
        var fresh = Scan().ToHashSet();
        var failures = new List<string>();
        var ready = new List<RegIssue>();
        var writer = new RegFileWriter();
        foreach (var i in selected)
        {
            if (!fresh.Contains(i)) { failures.Add($"{i.Title}: 검사 뒤에 바뀌어 건너뛰었습니다."); continue; }
            try
            {
                if (i.ValueName is null) writer.AddTree(i.Hive, i.KeyPath); else writer.AddValue(i.Hive, i.KeyPath, i.ValueName);
                ready.Add(i);
            }
            catch (Exception e) when (IsExpected(e)) { failures.Add($"{i.Title}: 백업하지 못해 지우지 않았습니다. {e.Message}"); }
        }
        if (ready.Count == 0) return new(0, failures, null);

        var file = store.SaveRegistry(writer.ToString()); // 실패하면 예외가 나가고 아무것도 지우지 않는다.
        var deleted = 0;
        foreach (var i in ready)
        {
            try
            {
                if (i.ValueName is null)
                {
                    var cut = i.KeyPath.LastIndexOf('\\');
                    using var parent = Reg.Open(i.Hive, i.KeyPath[..cut], true) ?? throw new IOException("키를 열 수 없습니다.");
                    parent.DeleteSubKeyTree(i.KeyPath[(cut + 1)..], true);
                }
                else
                {
                    using var k = Reg.Open(i.Hive, i.KeyPath, true) ?? throw new IOException("키를 열 수 없습니다.");
                    k.DeleteValue(i.ValueName, true);
                }
                deleted++;
            }
            catch (Exception e) when (IsExpected(e)) { failures.Add($"{i.Title}: {e.Message}"); }
        }
        return new(deleted, failures, file);
    }

    private static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException;
}
