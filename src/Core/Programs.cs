using System.Globalization;
using System.Text.Json;

namespace BrainyCleaner.Core;

public sealed record InstalledProgram(string Hive, string KeyPath, string Name, string Publisher, string Version, long SizeBytes,
    DateTime? Installed, string UninstallString, bool CanRemove)
{
    public string? Caution => AssistiveTech.Caution([Name, Publisher]);
}

public static class Programs
{
    private const string Sub = @"Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly (string Hive, string Path)[] Roots =
        [(Reg.Hklm, @"SOFTWARE\" + Sub), (Reg.Hklm, @"SOFTWARE\WOW6432Node\" + Sub), (Reg.Hkcu, @"SOFTWARE\" + Sub)];

    public static List<InstalledProgram> List()
    {
        var list = new List<InstalledProgram>();
        foreach (var (hive, path) in Roots)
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

    /// <summary>Program Files 밖에 설치된 프로그램의 폴더. 드라이브 전체나 내 문서처럼 너무 넓은 위치를 적어 둔 프로그램은 믿지 않는다.</summary>
    public static List<string> InstallFolders()
    {
        var personal = new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos }
            .Select(Environment.GetFolderPath).Where(p => p.Length > 0).Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")).ToList();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? location)
        {
            var dir = Environment.ExpandEnvironmentVariables(location?.Trim().Trim('"') ?? "");
            if (dir.Length < 4 || !Path.IsPathFullyQualified(dir) || dir.Contains('\0')) return;
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            if (dir.Length > 3 && !personal.Any(p => (p + "\\").StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))) found.Add(dir);
        }
        foreach (var (hive, path) in Roots)
        {
            using var root = Reg.Open(hive, path);
            foreach (var n in root?.GetSubKeyNames() ?? [])
            {
                using var k = Reg.Open(hive, path + "\\" + n);
                Add(k?.Str("InstallLocation"));
            }
        }
        foreach (var location in EpicGames()) Add(location);
        return [.. found];
    }

    /// <summary>에픽게임즈로 설치한 게임은 제거 정보를 윈도우에 등록하지 않고 자기 폴더에 적어 둔다.</summary>
    private static List<string?> EpicGames()
    {
        var list = new List<string?>();
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(dir)) return list;
            foreach (var f in Directory.GetFiles(dir, "*.item"))
                try
                {
                    using var j = JsonDocument.Parse(File.ReadAllText(f));
                    if (j.RootElement.ValueKind == JsonValueKind.Object && j.RootElement.TryGetProperty("InstallLocation", out var at) && at.ValueKind == JsonValueKind.String) list.Add(at.GetString());
                }
                catch (JsonException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    public static bool StillInstalled(InstalledProgram p)
    {
        using var k = Reg.Open(p.Hive, p.KeyPath);
        return k?.Str("DisplayName") is not null;
    }
}
