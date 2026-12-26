using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace BrainyCleaner.Core;

/// <summary>항상 64비트 보기로 열고, 32비트 영역은 WOW6432Node 경로로 명시한다. 백업 파일의 경로와 실제 경로가 같아진다.</summary>
public static class Reg
{
    public const string Hklm = "HKEY_LOCAL_MACHINE";
    public const string Hkcu = "HKEY_CURRENT_USER";

    public static RegistryKey Hive(string hive) => RegistryKey.OpenBaseKey(
        hive switch { Hklm => RegistryHive.LocalMachine, Hkcu => RegistryHive.CurrentUser, _ => throw new ArgumentException(hive) },
        RegistryView.Registry64);

    public static RegistryKey? Open(string hive, string path, bool writable = false)
    {
        using var h = Hive(hive);
        try { return h.OpenSubKey(path, writable); }
        catch (Exception e) when (!writable && e is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    public static string? Str(this RegistryKey k, string name) => k.GetValue(name) as string;
    public static int Int(this RegistryKey k, string name) => k.GetValue(name) is int i ? i : 0;
}

/// <summary>삭제할 항목만 담은 .reg 파일을 만든다. 복원해도 그 뒤에 바뀐 다른 설정은 건드리지 않는다.</summary>
public sealed class RegFileWriter
{
    private readonly StringBuilder _sb = new("Windows Registry Editor Version 5.00\r\n");

    public override string ToString() => _sb.ToString();

    public void AddTree(string hive, string path)
    {
        var part = new StringBuilder();
        Tree(part, hive, path);
        _sb.Append(part); // 도중에 실패하면 일부만 기록되지 않는다.
    }

    private static void Tree(StringBuilder sb, string hive, string path)
    {
        using var k = Reg.Open(hive, path) ?? throw new IOException("레지스트리 키를 읽을 수 없습니다: " + path);
        Header(sb, hive, path);
        foreach (var n in k.GetValueNames()) sb.Append(Line(k, n));
        foreach (var s in k.GetSubKeyNames()) Tree(sb, hive, path + "\\" + s);
    }

    public void AddValue(string hive, string path, string name)
    {
        using var k = Reg.Open(hive, path) ?? throw new IOException("레지스트리 키를 읽을 수 없습니다: " + path);
        var line = Line(k, name);
        Header(_sb, hive, path);
        _sb.Append(line);
    }

    private static void Header(StringBuilder sb, string hive, string path) => sb.Append("\r\n[").Append(hive).Append('\\').Append(path).Append("]\r\n");

    private static string Line(RegistryKey k, string name)
    {
        var kind = k.GetValueKind(name);
        var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return (name.Length == 0 ? "@" : Quote(name)) + "=" + Data(kind, v) + "\r\n";
    }

    public static string Data(RegistryValueKind kind, object? v) => (kind, v) switch
    {
        (RegistryValueKind.String, string s) when !s.Any(char.IsControl) => Quote(s),
        (RegistryValueKind.String, string s) => Hex("hex(1):", Utf16(s + "\0")),
        (RegistryValueKind.ExpandString, string s) => Hex("hex(2):", Utf16(s + "\0")),
        (RegistryValueKind.MultiString, string[] a) => Hex("hex(7):", Utf16(string.Concat(a.Select(x => x + "\0")) + "\0")),
        (RegistryValueKind.DWord, int i) => "dword:" + i.ToString("x8", CultureInfo.InvariantCulture),
        (RegistryValueKind.QWord, long l) => Hex("hex(b):", BitConverter.GetBytes(l)),
        (RegistryValueKind.Binary, byte[] b) => Hex("hex:", b),
        (RegistryValueKind.None, byte[] b) => Hex("hex(0):", b),
        // 정확히 되돌릴 수 없는 형식이면 백업을 실패시켜 삭제도 막는다.
        _ => throw new IOException($"백업할 수 없는 값 형식입니다: {kind}"),
    };

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    private static byte[] Utf16(string s) => Encoding.Unicode.GetBytes(s);
    private static string Hex(string prefix, byte[] b) => prefix + string.Join(",", b.Select(x => x.ToString("x2", CultureInfo.InvariantCulture)));
}
