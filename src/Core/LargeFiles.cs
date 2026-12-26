using System.Runtime.InteropServices;

namespace BrainyCleaner.Core;

public sealed record LargeFile(string Path, long Bytes, DateTime Modified);

public static class LargeFiles
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>윈도우와 프로그램이 쓰는 폴더. 큰 파일이 있어도 직접 지우면 안 되므로 찾지 않는다.</summary>
    public static IReadOnlyList<string> Excluded { get; } = new[]
    {
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
    }.Select(Environment.GetFolderPath).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static readonly HashSet<string> ExcludedNames = new(StringComparer.OrdinalIgnoreCase)
        { "AppData", "$Recycle.Bin", "System Volume Information", "Recovery", "Windows.old", "$WinREAgent", "WindowsApps" };

    public static bool IsExcluded(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        return Excluded.Any(e => full.Equals(e, StringComparison.OrdinalIgnoreCase) || full.StartsWith(e + "\\", StringComparison.OrdinalIgnoreCase))
            || full.Split('\\').Any(ExcludedNames.Contains);
    }

    public static List<LargeFile> Find(string root, long minBytes, CancellationToken ct, int max = 500)
    {
        var found = new List<LargeFile>();
        if (IsExcluded(root)) return found;
        var stack = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            try
            {
                foreach (var e in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (e is DirectoryInfo d) { if (!IsExcluded(d.FullName)) stack.Push(d); }
                    else if (e is FileInfo f && (f.Attributes & (FileAttributes.System | FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) == 0 && f.Length >= minBytes)
                        found.Add(new(f.FullName, f.Length, f.LastWriteTime));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found.OrderByDescending(f => f.Bytes).Take(max).ToList();
    }

    /// <summary>휴지통으로 보낸다. 휴지통에 들어갈 수 없는 파일이면 윈도우가 영구 삭제 여부를 따로 묻는다.</summary>
    public static bool Recycle(string path, nint owner)
    {
        const ushort allowUndo = 0x40, noConfirmation = 0x10, wantNukeWarning = 0x4000;
        var op = new SHFILEOPSTRUCT { hwnd = owner, wFunc = 3, pFrom = path + "\0", fFlags = allowUndo | noConfirmation | wantNukeWarning };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted; public nint hNameMappings; public string? lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
