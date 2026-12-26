using Microsoft.Win32;

namespace BrainyCleaner.Core;

public sealed record StartupItem(string Name, string Command, string Location, bool Enabled, string ApprovedHive, string ApprovedKey, string ApprovedName)
{
    public bool IsAssistiveTech => AssistiveTech.Matches(Name, Command);
}

/// <summary>작업 관리자와 같은 방식(StartupApproved)으로 켜고 끈다. 항목을 지우지 않으므로 언제든 되돌릴 수 있다.</summary>
public static class Startup
{
    private const string Cv = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    private const string Approved = Cv + @"\Explorer\StartupApproved\";

    public static List<StartupItem> List()
    {
        var list = new List<StartupItem>();
        FromRun(list, Reg.Hkcu, Cv + @"\Run", "Run", "현재 사용자");
        FromRun(list, Reg.Hklm, Cv + @"\Run", "Run", "모든 사용자");
        FromRun(list, Reg.Hklm, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "모든 사용자, 32비트");
        FromFolder(list, Reg.Hkcu, Environment.SpecialFolder.Startup, "현재 사용자 시작 폴더");
        FromFolder(list, Reg.Hklm, Environment.SpecialFolder.CommonStartup, "모든 사용자 시작 폴더");
        return list.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void FromRun(List<StartupItem> list, string hive, string path, string approved, string location)
    {
        using var k = Reg.Open(hive, path);
        foreach (var n in k?.GetValueNames() ?? [])
            if (n.Length > 0 && k!.Str(n) is { Length: > 0 } cmd)
                list.Add(new(n, cmd, location, IsEnabled(hive, approved, n), hive, approved, n));
    }

    private static void FromFolder(List<StartupItem> list, string hive, Environment.SpecialFolder folder, string location)
    {
        var dir = Environment.GetFolderPath(folder);
        if (dir.Length == 0 || !Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir))
        {
            var n = Path.GetFileName(f);
            if (!n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                list.Add(new(Path.GetFileNameWithoutExtension(f), f, location, IsEnabled(hive, "StartupFolder", n), hive, "StartupFolder", n));
        }
    }

    private static bool IsEnabled(string hive, string approved, string name)
    {
        using var k = Reg.Open(hive, Approved + approved);
        return k?.GetValue(name) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0; // 홀수면 사용 안 함
    }

    public static void SetEnabled(StartupItem item, bool enabled)
    {
        var data = new byte[12];
        data[0] = (byte)(enabled ? 2 : 3);
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        using var h = Reg.Hive(item.ApprovedHive);
        using var k = h.CreateSubKey(Approved + item.ApprovedKey);
        k.SetValue(item.ApprovedName, data, RegistryValueKind.Binary);
    }
}
