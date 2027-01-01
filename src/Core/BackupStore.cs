using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace BrainyCleaner.Core;

/// <summary>Items는 지운 항목 수(0.1.9까지의 백업에는 없어 null), Keys는 레지스트리 키 수, User는 만든 계정의 SID(없으면 null), PerUser는 그 계정에만 속한 항목이 들어 있는지.</summary>
public sealed record BackupInfo(string File, DateTime Created, int? Items, int Keys, string? User, bool PerUser)
{
    /// <summary>다른 계정에서 지운 개인 항목이 들어 있어, 지금 되돌리면 이 계정에 들어간다.</summary>
    public bool BelongsToOther => PerUser && User is not null && User != WindowsIdentity.GetCurrent().User!.Value;
}

/// <summary>백업은 관리자만 쓸 수 있는 폴더에 둔다. 복원할 때 관리자 권한으로 읽는 파일이라 변조를 막아야 한다.</summary>
public sealed class BackupStore
{
    public string Folder { get; }
    private string ServiceFile => Path.Combine(Folder, "services.json");

    public BackupStore(string? folder = null, bool secure = true)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BrainyCleaner");
        if (secure)
        {
            foreach (var moved in Prepare(Folder, Rules(), IsTrusted))
                _problems.Enqueue($"다른 계정이 만든 백업 폴더나 파일이 있어 안전을 위해 쓰지 않습니다. 지우지 않고 이름만 바꿔 두었습니다.\n{moved}");
            return;
        }
        if ((Directory.CreateDirectory(Folder).Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("백업 폴더가 다른 위치로 연결되어 있어 사용할 수 없습니다: " + Folder);
    }

    private readonly ConcurrentQueue<string> _problems = new();
    /// <summary>사용자에게 한 번 알려야 할 일. 없으면 null.</summary>
    public string? TakeProblem() => _problems.TryDequeue(out var p) ? p : null;
    public bool HasProblem => !_problems.IsEmpty;

    /// <summary>치워 둘 때 쓸, 아직 없는 이름.</summary>
    private static string Aside(string path, string why)
    {
        var to = $"{path}.{why}-{Stamp}";
        for (var i = 2; Path.Exists(to); i++) to = $"{path}.{why}-{Stamp}-{i}";
        return to;
    }

    private static string Stamp => DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);

    /// <summary>
    /// ProgramData에는 일반 사용자도 폴더를 만들 수 있다. 먼저 만들어 둔 폴더나 파일은 권한을 바꿔도 만든 사람이 계속 고칠 수 있으므로,
    /// 믿을 수 없는 것은 옆으로 치운다. 새 폴더는 처음부터 제한된 권한으로 만들어 틈을 남기지 않는다. 치운 것의 새 위치를 돌려준다.
    /// </summary>
    public static List<string> Prepare(string folder, DirectorySecurity rules, Func<FileSystemInfo, bool> trusted)
    {
        var moved = new List<string>();
        for (var tries = 0; ; tries++)
        {
            rules.CreateDirectory(folder); // 이미 있으면 그대로 둔다.
            var d = new DirectoryInfo(folder);
            if ((d.Attributes & FileAttributes.ReparsePoint) == 0 && trusted(d)) break;
            if (tries == 2) throw new IOException("안전한 백업 폴더를 만들지 못했습니다: " + folder);
            var to = Aside(folder, "untrusted");
            Directory.Move(folder, to);
            moved.Add(to);
        }
        var dir = new DirectoryInfo(folder);
        dir.SetAccessControl(rules);
        foreach (var e in dir.GetFileSystemInfos())
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) == 0 && trusted(e)) continue;
            if (e.Name.Contains(".untrusted-", StringComparison.Ordinal)) continue; // 전에 치운 것
            var to = Aside(e.FullName, "untrusted");
            if (e is DirectoryInfo) Directory.Move(e.FullName, to); else File.Move(e.FullName, to);
            moved.Add(to);
        }
        return moved;
    }

    /// <summary>관리자 권한으로 만든 것인지. 주인이 관리자 그룹, 시스템, 지금 이 프로그램을 실행한 계정일 때만 믿는다.</summary>
    public static bool IsTrusted(FileSystemInfo i)
    {
        FileSystemSecurity acl;
        try { acl = i is DirectoryInfo d ? d.GetAccessControl(AccessControlSections.Owner) : ((FileInfo)i).GetAccessControl(AccessControlSections.Owner); }
        catch (UnauthorizedAccessException) { return false; } // 주인을 숨긴 것도 믿지 않는다.
        return acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier o
            && (o.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || o.IsWellKnown(WellKnownSidType.LocalSystemSid) || o == WindowsIdentity.GetCurrent().User);
    }

    private static DirectorySecurity Rules()
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var acl = new DirectorySecurity();
        acl.SetOwner(admins);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        return acl;
    }

    private const string Mark = "; Brainy Cleaner";

    /// <summary>되돌릴 때 계정과 항목 수를 알 수 있도록 첫 줄 아래에 설명 줄을 넣는다. reg.exe는 이 줄을 건너뛴다.</summary>
    public string SaveRegistry(string content, int items)
    {
        content = content.Insert(content.IndexOf('\n') + 1, $"{Mark} items={items} user={WindowsIdentity.GetCurrent().User!.Value}\r\n");
        var file = Path.Combine(Folder, $"registry-{Stamp}.reg");
        using var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        using (var w = new StreamWriter(fs, Encoding.Unicode, leaveOpen: true)) w.Write(content);
        fs.Flush(true);
        return file;
    }

    public List<BackupInfo> List() => Directory.GetFiles(Folder, "registry-*.reg")
        .Select(Describe).OrderByDescending(b => b.File, StringComparer.Ordinal).ToList();

    private static BackupInfo Describe(string file)
    {
        int? items = null; string? user = null; var keys = 0; var own = false;
        foreach (var l in File.ReadLines(file))
        {
            if (keys == 0 && l.StartsWith(Mark, StringComparison.Ordinal))
                foreach (var p in l[Mark.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (p.StartsWith("items=", StringComparison.Ordinal) && int.TryParse(p[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) items = n;
                    if (p.StartsWith("user=", StringComparison.Ordinal)) user = p[5..];
                }
            if (!l.StartsWith('[')) continue;
            keys++;
            own |= l.StartsWith("[" + Reg.Hkcu, StringComparison.OrdinalIgnoreCase);
        }
        return new(file, File.GetCreationTime(file), items, keys, user, own);
    }

    public static void Restore(string file)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "import", file, "/reg:64" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("복원 도구를 실행하지 못했습니다.");
        p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException($"일부 항목을 복원하지 못했습니다. (reg.exe 종료 코드 {p.ExitCode})");
    }

    public Dictionary<string, StartMode> LoadServices()
    {
        var d = ReadOrSetAside<Dictionary<string, StartMode>>(ServiceFile, x => x.Values.All(m => Enum.IsDefined(m) && m != StartMode.Unknown), "서비스의 원래 시작 유형");
        return d is null ? new(StringComparer.OrdinalIgnoreCase) : new(d, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>손상된 기록 하나 때문에 화면 전체를 못 쓰지 않도록, 손상된 파일은 이름을 바꿔 두고 기록이 없는 것으로 본다. 한 번 알린다.</summary>
    private T? ReadOrSetAside<T>(string file, Func<T, bool> valid, string what) where T : class
    {
        lock (_problems)
        {
            if (!File.Exists(file)) return null;
            try { if (JsonSerializer.Deserialize<T>(File.ReadAllText(file)) is { } x && valid(x)) return x; }
            catch (JsonException) { }
            var to = Aside(file, "damaged");
            File.Move(file, to);
            _problems.Enqueue($"{what}을 적어 둔 파일이 손상되어 읽지 못했습니다. 이 프로그램으로 전에 바꾼 것은 원래대로 되돌릴 수 없습니다. 그 밖의 기능은 그대로 쓸 수 있습니다.\n손상된 파일은 이름을 바꿔 두었습니다.\n{to}");
            return null;
        }
    }

    /// <summary>처음 바꾸기 전의 시작 유형만 기억한다.</summary>
    public void RememberService(string name, StartMode original)
    {
        var d = LoadServices();
        if (d.TryAdd(name, original)) Save(d);
    }

    public void ForgetService(string name)
    {
        var d = LoadServices();
        if (d.Remove(name)) Save(d);
    }

    private string ScheduleFile => Path.Combine(Folder, "schedule.json");
    public string ScheduleLog => Path.Combine(Folder, "schedule-log.txt");
    public Schedule? LoadSchedule()
    {
        if (!File.Exists(ScheduleFile)) return null;
        var s = JsonSerializer.Deserialize<Schedule>(File.ReadAllText(ScheduleFile));
        // 형식은 맞지만 값이 빠졌거나 범위를 벗어난 파일도 손상된 것으로 본다.
        return s is { Categories: not null, DayOfMonth: >= 1 and <= 28, Hour: >= 0 and <= 23 } && Enum.IsDefined(s.Frequency) && Enum.IsDefined(s.Weekday) ? s : throw new JsonException();
    }
    public void SaveSchedule(Schedule? s)
    {
        if (s is null) File.Delete(ScheduleFile); else Write(ScheduleFile, JsonSerializer.Serialize(s));
    }

    /// <summary>시작할 때 새 버전을 확인할지. 파일이 있으면 끈 것이다.</summary>
    public bool ChecksUpdates
    {
        get => !File.Exists(NoUpdates);
        set { if (value) File.Delete(NoUpdates); else File.WriteAllText(NoUpdates, ""); }
    }
    /// <summary>시작할 때 더 알리지 않기로 한 버전. 읽거나 쓰지 못하면 다시 물을 뿐이므로 오류로 알리지 않는다.</summary>
    public string? SkippedVersion
    {
        get { try { return File.Exists(Skipped) ? File.ReadAllText(Skipped).Trim() : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
        set { try { File.WriteAllText(Skipped, value); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
    private string Skipped => Path.Combine(Folder, "skipped-version.txt");
    private string NoUpdates => Path.Combine(Folder, "no-update-check.txt");

    // 시각 효과는 윈도우 사용자마다 다르므로 사용자별로 나눠 기억한다.
    private string TuningFile => Path.Combine(Folder, $"tuning-{WindowsIdentity.GetCurrent().User!.Value}.json");
    public TuningOriginal LoadTuning() => ReadOrSetAside<TuningOriginal>(TuningFile, _ => true, "전원 모드와 시각 효과의 원래 설정") ?? new(null, null);
    public void SaveTuning(TuningOriginal o)
    {
        if (o is { Power: null, Effects: null, PluggedInOnly: null, BatteryOnly: null }) File.Delete(TuningFile); else Write(TuningFile, JsonSerializer.Serialize(o));
    }

    private void Save(Dictionary<string, StartMode> d) => Write(ServiceFile, JsonSerializer.Serialize(d));

    private static void Write(string file, string text)
    {
        // 저장하는 도중에 전원이 꺼져도 빈 파일이 남지 않도록, 디스크에 다 쓴 다음에 이름을 바꾼다.
        using (var fs = new FileStream(file + ".tmp", FileMode.Create, FileAccess.Write)) { fs.Write(Encoding.UTF8.GetBytes(text)); fs.Flush(true); }
        File.Move(file + ".tmp", file, true);
    }
}
