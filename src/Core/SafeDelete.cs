using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrainyCleaner.Core;

/// <summary>
/// 이름이 아니라 "연 파일"을 지운다. 관리자 권한으로 임시 폴더를 지우는 동안 다른 프로그램이 중간 폴더를 링크로 바꿔치기해도,
/// 실제로 열린 위치가 기대한 경로와 다르면 지우지 않는다.
/// </summary>
public static class SafeDelete
{
    private const uint Delete = 0x10000, ReadAttributes = 0x80, WriteAttributes = 0x100, ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

    /// <summary>경로 중간에 링크가 하나도 없는지 확인한다.</summary>
    public static bool IsPlainPath(string path)
    {
        using var h = CreateFile(Long(path), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        return !h.IsInvalid && IsSame(h, path);
    }

    /// <summary>파일이나 빈 폴더를 지운다. 없으면 FileNotFoundException, 지울 수 없으면 IOException.</summary>
    public static void Remove(string path)
    {
        using var h = CreateFile(Long(path), Delete | ReadAttributes | WriteAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (h.IsInvalid) throw Fail(path);
        if (!IsSame(h, path)) throw new IOException("폴더가 다른 위치로 연결되어 있어 지우지 않았습니다: " + path);
        if (!GetFileInformationByHandleEx(h, 0, out var basic, Marshal.SizeOf<BasicInfo>())) throw Fail(path);
        if ((basic.Attributes & (uint)FileAttributes.ReparsePoint) != 0) throw new IOException("링크는 지우지 않습니다: " + path);
        if ((basic.Attributes & (uint)FileAttributes.ReadOnly) != 0)
        {
            var normal = new BasicInfo { Attributes = (uint)FileAttributes.Normal }; // 시각은 0이면 바뀌지 않는다.
            if (!SetBasicInfo(h, 0, ref normal, Marshal.SizeOf<BasicInfo>())) throw Fail(path);
        }
        byte yes = 1;
        if (!SetDisposition(h, 4, ref yes, 1)) throw Fail(path);
    }

    // 경로를 다듬지 않는다. 이름이 점이나 공백으로 끝나는 파일이 다른 파일로 바뀌기 때문이다.
    private static string Long(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    private static bool IsSame(SafeFileHandle h, string path)
    {
        var buf = new char[1024];
        var n = GetFinalPathNameByHandle(h, buf, buf.Length, 0);
        if (n > buf.Length) { buf = new char[n]; n = GetFinalPathNameByHandle(h, buf, buf.Length, 0); }
        if (n <= 0 || n >= buf.Length) return false;
        return new string(buf, 0, n).Equals(Long(path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static IOException Fail(string path)
    {
        var code = Marshal.GetLastPInvokeError();
        return code is 2 or 3 ? new FileNotFoundException(null, path) : new IOException(new Win32Exception(code).Message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { public long Created, Accessed, Written, Changed; public uint Attributes; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern int GetFinalPathNameByHandle(SafeFileHandle h, [Out] char[] buf, int len, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, out BasicInfo info, int size);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    private static extern bool SetBasicInfo(SafeFileHandle h, int cls, ref BasicInfo info, int size);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    private static extern bool SetDisposition(SafeFileHandle h, int cls, ref byte info, int size);
}
