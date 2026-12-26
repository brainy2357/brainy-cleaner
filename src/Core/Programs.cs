using System.Globalization;

namespace BrainyCleaner.Core;

public sealed record InstalledProgram(string Hive, string KeyPath, string Name, string Publisher, string Version, long SizeBytes,
    DateTime? Installed, string UninstallString, bool CanRemove)
{
    public bool IsAssistiveTech => AssistiveTech.Matches(Name, Publisher);
}

public static class Programs
{
    private const string Sub = @"Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledProgram> List()
    {
        var list = new List<InstalledProgram>();
        foreach (var (hive, path) in new[] { (Reg.Hklm, @"SOFTWARE\" + Sub), (Reg.Hklm, @"SOFTWARE\WOW6432Node\" + Sub), (Reg.Hkcu, @"SOFTWARE\" + Sub) })
        {
            using var root = Reg.Open(hive, path);
            foreach (var n in root?.GetSubKeyNames() ?? [])
            {
                using var k = Reg.Open(hive, path + "\\" + n);
                if (k is null) continue;
                var name = k.Str("DisplayName")?.Trim();
                var cmd = k.Str("UninstallString")?.Trim() ?? "";
                if (string.IsNullOrEmpty(name) || k.Int("SystemComponent") == 1 || !string.IsNullOrEmpty(k.Str("ParentKeyName"))) continue;
                if (k.Str("ReleaseType") is "Update" or "Hotfix" or "Security Update") continue;
                DateTime? date = DateTime.TryParseExact(k.Str("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                list.Add(new(hive, path + "\\" + n, name, k.Str("Publisher")?.Trim() ?? "", k.Str("DisplayVersion")?.Trim() ?? "",
                    (long)(uint)k.Int("EstimatedSize") * 1024, date, cmd, cmd.Length > 0 && k.Int("NoRemove") != 1));
            }
        }
        return list.DistinctBy(p => (p.Name, p.Version, p.UninstallString)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static bool StillInstalled(InstalledProgram p)
    {
        using var k = Reg.Open(p.Hive, p.KeyPath);
        return k?.Str("DisplayName") is not null;
    }
}
