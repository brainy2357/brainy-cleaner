using System.Text.RegularExpressions;

namespace BrainyCleaner.Core;

public enum Presence { Exists, Missing, Unknown }

/// <summary>파일이 "확실히 없을 때만" Missing을 돌려준다. 조금이라도 불확실하면 Unknown이다.</summary>
public static class PathProbe
{
    public static Presence Check(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Presence.Unknown;
        var path = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"').Trim());
        if (path.Contains('%') || path.IndexOfAny(['*', '?', '<', '>', '|', '"', '\0']) >= 0) return Presence.Unknown;
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/'))
            return Presence.Unknown; // 상대 경로, 네트워크 경로 등

        try
        {
            var drive = new DriveInfo(path[..1]);
            // 분리된 외장 드라이브나 잠긴 드라이브의 프로그램을 "없음"으로 오판하지 않는다.
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return Presence.Unknown;
        }
        catch (Exception) { return Presence.Unknown; }

        var direct = Probe(path);
        if (direct != Presence.Missing) return direct;

        // 32비트 프로그램이 기록한 System32는 실제로 SysWOW64를 뜻할 수 있다.
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sys32 = Path.Combine(win, "System32") + "\\";
        if (path.Replace('/', '\\').StartsWith(sys32, StringComparison.OrdinalIgnoreCase))
            return Probe(Path.Combine(win, "SysWOW64", path[sys32.Length..]));
        return Presence.Missing;
    }

    private static Presence Probe(string path)
    {
        try { File.GetAttributes(path); return Presence.Exists; }
        catch (FileNotFoundException) { return Presence.Missing; }
        catch (DirectoryNotFoundException) { return Presence.Missing; }
        catch (Exception) { return Presence.Unknown; } // 접근 거부는 "없음"이 아니다.
    }
}

public readonly record struct Command(string Exe, string Args);

public static partial class CommandLine
{
    [GeneratedRegex(@"^(.+?\.(?:exe|com|bat|cmd|msi|scr))(?=\s|,|$)", RegexOptions.IgnoreCase)]
    private static partial Regex UnquotedExe();

    [GeneratedRegex(@"/I\s*(?=\{)", RegexOptions.IgnoreCase)]
    private static partial Regex MsiInstallSwitch();

    /// <summary>따옴표가 빠진 "C:\Program Files\..." 형태까지 고려해 실행 파일과 인수를 나눈다.</summary>
    public static Command Split(string? command)
    {
        var s = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
        if (s.Length == 0) return new("", "");
        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            return end < 0 ? new(s[1..], "") : new(s[1..end], s[(end + 1)..].Trim());
        }
        var m = UnquotedExe().Match(s);
        if (m.Success) return new(m.Value, s[m.Length..].Trim());
        var space = s.IndexOf(' ');
        return space < 0 ? new(s, "") : new(s[..space], s[(space + 1)..].Trim());
    }

    /// <summary>제거 명령을 실제로 실행할 형태로 바꾼다. 위치를 확신할 수 없으면 null.</summary>
    public static Command? ForUninstall(string? command)
    {
        var c = Split(command);
        if (c.Exe.Length == 0) return null;
        var name = Path.GetFileName(c.Exe);
        if (name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            // 많은 MSI 항목이 "변경" 명령(/I)을 기록해 두므로 제거(/X)로 바꾼다.
            return new(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), MsiInstallSwitch().Replace(c.Args, "/X"));
        if (Path.IsPathFullyQualified(c.Exe)) return c;
        if (c.Exe.IndexOfAny(['\\', '/', ':']) >= 0) return null;
        // 경로 없는 이름은 시스템 폴더에서만 찾는다(관리자 권한에서 PATH 탐색을 피함).
        var sys = Path.Combine(Environment.SystemDirectory, c.Exe);
        return File.Exists(sys) ? new(sys, c.Args) : null;
    }
}

public static class Format
{
    public static string Bytes(long n)
    {
        if (n < 1024) return $"{n}바이트";
        double v = n; string[] u = ["KB", "MB", "GB", "TB"]; var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
        return v >= 100 ? $"{v:0} {u[i]}" : $"{v:0.#} {u[i]}";
    }
}

public static class AssistiveTech
{
    private static readonly string[] Keywords =
        ["nvda", "nonvisual desktop", "센스리더", "센스 리더", "sense reader", "sensereader", "xvsrd", "엑스비전", "xvision",
         "jaws", "freedom scientific", "vispero", "narrator", "내레이터", "zoomtext", "supernova", "화면낭독", "스크린리더", "screen reader"];

    /// <summary>화면낭독기 등 보조기술로 보이는 항목인지 확인한다. 끄기 전에 따로 경고하는 데 쓴다.</summary>
    public static bool Matches(params string?[] texts) =>
        texts.Any(t => t is not null && Keywords.Any(k => t.Contains(k, StringComparison.OrdinalIgnoreCase)));
}
