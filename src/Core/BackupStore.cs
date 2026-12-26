using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace BrainyCleaner.Core;

public sealed record BackupInfo(string File, DateTime Created, int Entries);

/// <summary>백업은 관리자만 쓸 수 있는 폴더에 둔다. 복원할 때 관리자 권한으로 읽는 파일이라 변조를 막아야 한다.</summary>
public sealed class BackupStore
{
    public string Folder { get; }
    private string ServiceFile => Path.Combine(Folder, "services.json");

    public BackupStore(string? folder = null, bool secure = true)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BrainyCleaner");
        var dir = Directory.CreateDirectory(Folder);
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("백업 폴더가 다른 위치로 연결되어 있어 사용할 수 없습니다: " + Folder);
        if (secure) Secure(dir);
    }

    private static void Secure(DirectoryInfo dir)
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
        dir.SetAccessControl(acl);
    }

    public string SaveRegistry(string content)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var file = Path.Combine(Folder, $"registry-{stamp}.reg");
        using var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        using (var w = new StreamWriter(fs, Encoding.Unicode, leaveOpen: true)) w.Write(content);
        fs.Flush(true);
        return file;
    }

    public List<BackupInfo> List() => Directory.GetFiles(Folder, "registry-*.reg")
        .Select(f => new BackupInfo(f, File.GetCreationTime(f), File.ReadLines(f).Count(l => l.StartsWith('['))))
        .OrderByDescending(b => b.File, StringComparer.Ordinal).ToList();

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
        if (!File.Exists(ServiceFile)) return new(StringComparer.OrdinalIgnoreCase);
        var d = JsonSerializer.Deserialize<Dictionary<string, StartMode>>(File.ReadAllText(ServiceFile)) ?? [];
        return new(d, StringComparer.OrdinalIgnoreCase);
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
    public Schedule? LoadSchedule() => File.Exists(ScheduleFile) ? JsonSerializer.Deserialize<Schedule>(File.ReadAllText(ScheduleFile)) : null;
    public void SaveSchedule(Schedule? s)
    {
        if (s is null) File.Delete(ScheduleFile); else File.WriteAllText(ScheduleFile, JsonSerializer.Serialize(s));
    }

    private void Save(Dictionary<string, StartMode> d)
    {
        var tmp = ServiceFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(d));
        File.Move(tmp, ServiceFile, true);
    }
}
