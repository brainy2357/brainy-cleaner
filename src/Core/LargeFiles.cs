using System.Runtime.InteropServices;

namespace BrainyCleaner.Core;

public sealed record LargeFile(string Path, long Bytes, DateTime Modified);

/// <summary>찾은 파일과, 일부러 찾지 않았거나 읽지 못한 폴더.</summary>
public sealed record LargeScan(List<LargeFile> Files, List<string> OtherAccounts, List<string> Unreadable);

/// <summary>Missing은 보내려고 보니 이미 없던 파일이다.</summary>
public sealed record RecycleResult(List<string> Gone, List<string> Missing);

public static class LargeFiles
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>윈도우와 프로그램이 쓰는 폴더. 큰 파일이 있어도 직접 지우면 안 되므로 찾지 않는다.</summary>
    public static IReadOnlyList<string> Excluded { get; } = new[]
    {
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
    }.Select(Environment.GetFolderPath).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static readonly HashSet<string> ExcludedNames = new(StringComparer.OrdinalIgnoreCase)
        { "AppData", "$Recycle.Bin", "System Volume Information", "Recovery", "Windows.old", "$WinREAgent", "WindowsApps",
          "Program Files", "Program Files (x86)", "SteamLibrary", "steamapps", "XboxGames", "Epic Games", "Riot Games", "GOG Galaxy", "GOG Games", "Battle.net", "EA Games", "Origin Games",
          "Ubisoft Game Launcher", "Rockstar Games", "HoYoPlay", "Nexon", "Netmarble", "NCSOFT", "plaync", "Kakao Games", "KakaoGames", "Smilegate" };

    private static readonly string[] Users = ["Public", "Default", "All Users", "Default User"];
    private static string Me => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>그 경로가 다른 계정의 개인 폴더 안이면 그 계정 폴더, 아니면 null. profiles는 윈도우에 등록된 계정 폴더 목록이다.</summary>
    public static string? OtherAccount(string path, IReadOnlyCollection<string> profiles)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        return full.StartsWith(Me + "\\", StringComparison.OrdinalIgnoreCase) ? null : profiles.FirstOrDefault(p => full.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>다른 계정의 개인 폴더. 등록된 계정과, 등록은 없어졌지만 폴더가 남은 계정을 모두 본다.</summary>
    public static List<string> OtherProfiles()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string list = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
        using var root = Reg.Open(Reg.Hklm, list);
        foreach (var sid in root?.GetSubKeyNames() ?? [])
        {
            using var k = Reg.Open(Reg.Hklm, list + "\\" + sid);
            if (k?.Str("ProfileImagePath") is { Length: > 3 } p) found.Add(Path.GetFullPath(Environment.ExpandEnvironmentVariables(p)).TrimEnd('\\'));
        }
        try { if (Path.GetDirectoryName(Me) is { Length: > 3 } home) found.UnionWith(Directory.GetDirectories(home).Where(d => !Users.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // 내 폴더를 담고 있는 위치까지 막지 않는다.
        found.RemoveWhere(p => (Me + "\\").StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase));
        return [.. found];
    }

    /// <summary>프로그램 폴더에 든 파일로 보이는지. 그 파일의 폴더나 위쪽 폴더에 실행 파일과 DLL이 함께 있으면 그렇게 본다. 이름을 모르는 게임도 알아보려는 것이라, 막지 않고 경고하는 데만 쓴다.</summary>
    public static bool NearProgram(string file)
    {
        var stop = new[] { Me, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Path.Combine(Me, "Downloads") };
        try
        {
            for (var d = Path.GetDirectoryName(file); d is not null && Path.GetDirectoryName(d) is not null && !stop.Contains(d, StringComparer.OrdinalIgnoreCase); d = Path.GetDirectoryName(d))
                if (Directory.EnumerateFiles(d, "*.exe").Any() && Directory.EnumerateFiles(d, "*.dll").Any()) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    public static bool IsExcluded(string path, IReadOnlyCollection<string>? programs = null)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        return Excluded.Concat(programs ?? []).Any(e => full.Equals(e, StringComparison.OrdinalIgnoreCase) || full.StartsWith(e + "\\", StringComparison.OrdinalIgnoreCase))
            || full.Split('\\').Any(ExcludedNames.Contains);
    }

    /// <summary>직접 입력한 위치를 전체 경로로 바꾼다. "C:"는 윈도우에서 그 드라이브의 현재 폴더를 뜻하므로 드라이브 전체로 고친다. 전체 경로가 아니면 엉뚱한 곳을 찾지 않도록 null.</summary>
    public static string? FullRoot(string text)
    {
        var s = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"').Trim());
        if (s.Length == 2 && char.IsAsciiLetter(s[0]) && s[1] == ':') s += "\\";
        return s.Length > 0 && !s.Contains('\0') && Path.IsPathFullyQualified(s) ? Path.GetFullPath(s) : null;
    }

    /// <summary>다른 위치를 가리키는 링크인지. OneDrive처럼 동기화하는 폴더와 파일에도 ReparsePoint 속성이 있지만 링크가 아니므로 찾아야 한다. 확인하지 못하면 링크로 본다.</summary>
    private static bool IsLink(FileSystemInfo e)
    {
        const uint nameSurrogate = 0x20000000; // 정션, 심볼릭 링크처럼 다른 이름을 대신하는 종류
        if ((e.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        var h = FindFirstFile(e.FullName.StartsWith(@"\\", StringComparison.Ordinal) ? e.FullName : @"\\?\" + e.FullName, out var d);
        if (h == -1) return true;
        FindClose(h);
        return (d.Tag & nameSurrogate) != 0;
    }

    /// <summary>다른 계정의 개인 폴더는 건너뛴다. 사용자가 그 안을 직접 골랐을 때만 그 계정의 것을 찾는다.</summary>
    public static LargeScan Find(string root, long minBytes, CancellationToken ct, int max = 500)
    {
        var found = new List<LargeFile>(); var others = new List<string>(); var unreadable = new List<string>();
        var programs = Programs.InstallFolders();
        if (IsExcluded(root, programs)) return new(found, others, unreadable);
        var profiles = OtherProfiles();
        if (OtherAccount(root, profiles) is { } chosen) profiles.Remove(chosen);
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
                    if (IsLink(e)) continue;
                    if (e is DirectoryInfo d) { if (OtherAccount(d.FullName, profiles) is not null) others.Add(d.FullName); else if (!IsExcluded(d.FullName, programs)) stack.Push(d); }
                    else if (e is FileInfo f && (f.Attributes & (FileAttributes.System | FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) == 0 && f.Length >= minBytes)
                        found.Add(new(f.FullName, f.Length, f.LastWriteTime));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unreadable.Add(dir.FullName); }
        }
        return new(found.OrderByDescending(f => f.Bytes).Take(max).ToList(), others, unreadable);
    }

    /// <summary>여러 파일을 차례로 휴지통으로 보낸다. 윈도우 셸이 요구하는 방식의 스레드를 따로 써서 화면이 멈추지 않는다. 취소하면 그때까지 보낸 것만 돌려준다.</summary>
    public static RecycleResult RecycleAll(IReadOnlyList<string> paths, nint owner, IProgress<int>? progress, CancellationToken ct)
    {
        var gone = new List<string>(); var missing = new List<string>();
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < paths.Count && !ct.IsCancellationRequested; i++)
                {
                    // 그사이 없어진 파일이면 윈도우가 오류 창을 띄우므로 건너뛴다.
                    if (!File.Exists(paths[i])) missing.Add(paths[i]); else if (Recycle(paths[i], owner)) gone.Add(paths[i]);
                    progress?.Report(i + 1);
                }
            }
            catch (Exception e) { error = e; }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return error is null ? new(gone, missing) : throw new IOException("휴지통으로 보내지 못했습니다.", error);
    }

    /// <summary>휴지통으로 보낸다. 휴지통에 들어갈 수 없는 파일이면 윈도우가 영구 삭제 여부를 따로 묻는다.</summary>
    public static bool Recycle(string path, nint owner)
    {
        const ushort allowUndo = 0x40, noConfirmation = 0x10, wantNukeWarning = 0x4000;
        var op = new SHFILEOPSTRUCT { hwnd = owner, wFunc = 3, pFrom = path + "\0", fFlags = allowUndo | noConfirmation | wantNukeWarning };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct FindData
    {
        public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow, Tag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindFirstFileW")] private static extern nint FindFirstFile(string path, out FindData data);
    [DllImport("kernel32.dll")] private static extern bool FindClose(nint h);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted; public nint hNameMappings; public string? lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
