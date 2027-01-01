using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BrainyCleaner.Core;

public sealed record TempCategory(
    string Id, string Name, string Description, bool DefaultChecked, TimeSpan MinAge,
    Func<IEnumerable<string>> Roots, string Pattern = "*", bool Recurse = true, string? BlockingProcess = null,
    IReadOnlySet<string>? OnlyNames = null)
{
    public bool IsHistory => Id.EndsWith("-history", StringComparison.Ordinal);
    public bool IsRecycleBin => Id == "recycle";
    public bool IsBlocked()
    {
        if (BlockingProcess is null) return false;
        var ps = Process.GetProcessesByName(BlockingProcess);
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }
}

public sealed record TempScan(long Files, long Bytes, bool Blocked, IReadOnlyList<string> Skipped);
public sealed record TempResult(long Files, long Bytes, long Skipped, bool Blocked);

public static class TempCleaner
{
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Common => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    // 즐겨찾기(Bookmarks), 쿠키, 비밀번호(Login Data)는 넣지 않는다. Favicons에는 방문한 주소가 함께 들어 있다.
    // 열어 둔 탭(Sessions)은 작업하던 창을 잃을 수 있어 지우지 않는다.
    // 정적 필드는 적힌 순서대로 초기화되므로 반드시 Categories보다 위에 있어야 한다.
    private static readonly HashSet<string> HistoryFiles = new(
        new[] { "History", "Top Sites", "Shortcuts", "Network Action Predictor", "Favicons", "Media History" }.SelectMany(n => new[] { n, n + "-journal" }).Append("Visited Links"),
        StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<TempCategory> Categories { get; } = Build();

    private static List<TempCategory> Build()
    {
        // 윈도우 디스크 정리와 같은 기준이다. 오래 켜 둔 프로그램이 쓰는 파일을 지키려면 하루로는 짧다.
        TimeSpan day = TimeSpan.FromDays(1), week = TimeSpan.FromDays(7);
        return
        [
            // %TEMP%는 사용자가 다른 폴더로 바꿨을 수 있으므로 표준 위치만 다룬다.
            new("usertemp", "사용자 임시 파일", "프로그램이 남긴 임시 파일 중 일주일이 지난 것", true, week, () => [Path.Combine(Local, "Temp")]),
            new("wintemp", "윈도우 임시 파일", "윈도우 임시 폴더의 파일 중 일주일이 지난 것", true, week, () => [Path.Combine(Win, "Temp")]),
            new("wer", "오류 보고서", "프로그램 오류 때 저장된 보고서 중 하루가 지난 것", true, day, () =>
                [Path.Combine(Local, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(Local, @"Microsoft\Windows\WER\ReportQueue"),
                 Path.Combine(Common, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(Common, @"Microsoft\Windows\WER\ReportQueue")]),
            new("dumps", "오류 메모리 덤프", "오류 분석용 파일 중 하루가 지난 것. 고장 원인을 찾는 중이라면 남겨 두세요", false, day, () =>
                [Path.Combine(Local, "CrashDumps"), Path.Combine(Win, "Minidump")]),
            Chromium("chrome", "크롬 캐시", @"Google\Chrome\User Data", "chrome"),
            Chromium("edge", "엣지 캐시", @"Microsoft\Edge\User Data", "msedge"),
            Chromium("whale", "네이버 웨일 캐시", @"Naver\Naver Whale\User Data", "whale"),
            History("chrome-history", "크롬 방문 기록", @"Google\Chrome\User Data", "chrome"),
            History("edge-history", "엣지 방문 기록", @"Microsoft\Edge\User Data", "msedge"),
            History("whale-history", "네이버 웨일 방문 기록", @"Naver\Naver Whale\User Data", "whale"),
            new("firefox", "파이어폭스 캐시", BrowserNote, true, TimeSpan.Zero,
                () => SubDirs(Path.Combine(Local, @"Mozilla\Firefox\Profiles"), "*").Select(p => Path.Combine(p, "cache2")), BlockingProcess: "firefox"),
            new("recycle", "휴지통 비우기", "모든 드라이브의 휴지통. 비운 파일은 되돌릴 수 없습니다", false, TimeSpan.Zero, () => []),
        ];
    }

    private const string BrowserNote = "인터넷 임시 파일. 방문 기록, 쿠키, 비밀번호는 지우지 않습니다";

    private static IEnumerable<string> Profiles(string rel) => SubDirs(Path.Combine(Local, rel), "*")
        .Where(p => Path.GetFileName(p) is "Default" or "Guest Profile" || Path.GetFileName(p).StartsWith("Profile ", StringComparison.Ordinal));

    private static TempCategory History(string id, string name, string rel, string process) =>
        new(id, name, "방문한 사이트와 다운로드 목록. 되돌릴 수 없습니다. 즐겨찾기, 쿠키, 비밀번호, 열어 둔 탭은 지우지 않습니다", false, TimeSpan.Zero,
            () => Profiles(rel), Recurse: false, BlockingProcess: process, OnlyNames: HistoryFiles);

    private static TempCategory Chromium(string id, string name, string rel, string process) =>
        new(id, name, BrowserNote, true, TimeSpan.Zero, () =>
            Profiles(rel).SelectMany(p => new[] { "Cache", "Code Cache", "GPUCache" }.Select(c => Path.Combine(p, c))), BlockingProcess: process);

    private static string[] SubDirs(string root, string pattern)
    {
        try { return Directory.Exists(root) ? Directory.GetDirectories(root, pattern) : []; }
        catch (Exception e) when (IsIo(e)) { return []; }
    }

    private static bool IsIo(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    public static TempScan Scan(TempCategory c, CancellationToken ct)
    {
        if (c.IsRecycleBin)
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? new(info.i64NumItems, info.i64Size, false, []) : new(0, 0, false, []);
        }
        long n = 0, b = 0;
        foreach (var f in c.Roots().SelectMany(r => Files(r, c, ct))) { n++; b += SafeLength(f); }
        return new(n, b, c.IsBlocked(), SkippedRoots(c));
    }

    /// <summary>있기는 하지만 링크를 거치거나 읽을 수 없어 건너뛰는 폴더. "지울 것이 없음"과 구별해 알려 준다.</summary>
    public static List<string> SkippedRoots(TempCategory c) => c.Roots().Where(r =>
    {
        try
        {
            var d = new DirectoryInfo(r);
            if (!d.Exists) return false;
            _ = d.EnumerateFileSystemInfos().Any(); // 읽을 권한이 없으면 예외가 난다.
            return IsLink(d) || !SafeDelete.IsPlainPath(r);
        }
        catch (Exception e) when (IsIo(e)) { return true; }
    }).ToList();

    /// <summary>지울 파일을 큰 것부터 보여 준다. 정리할 때와 같은 기준으로 찾는다.</summary>
    public static List<(string Path, long Bytes)> Preview(TempCategory c, int max, CancellationToken ct) => c.IsRecycleBin ? [] :
        c.Roots().SelectMany(r => Files(r, c, ct)).Select(f => (f.FullName, Bytes: SafeLength(f))).OrderByDescending(f => f.Bytes).Take(max).ToList();

    public static TempResult Clean(TempCategory c, CancellationToken ct)
    {
        if (c.IsRecycleBin)
        {
            var before = Scan(c, ct);
            if (before.Files == 0) return new(0, 0, 0, false);
            _ = SHEmptyRecycleBin(0, null, 1 | 2 | 4);
            var after = Scan(c, ct);
            return new(Math.Max(0, before.Files - after.Files), Math.Max(0, before.Bytes - after.Bytes), after.Files, false);
        }
        if (c.IsBlocked()) return new(0, 0, 0, true);
        long n = 0, b = 0, skipped = 0;
        foreach (var root in c.Roots())
        {
            var oldDirs = c.Recurse ? Dirs(root, c, ct) : [];
            foreach (var f in Files(root, c, ct))
            {
                try
                {
                    var len = f.Length;
                    SafeDelete.Remove(f.FullName);
                    n++; b += len;
                }
                catch (FileNotFoundException) { }
                catch (Exception e) when (IsIo(e)) { skipped++; } // 사용 중인 파일
            }
            // 안쪽 폴더부터, 비어 있는 것만 지운다(비어 있지 않으면 윈도우가 거부한다).
            foreach (var d in oldDirs.OrderByDescending(d => d.Length))
                try { SafeDelete.Remove(d); } catch (Exception e) when (IsIo(e)) { }
        }
        return new(n, b, skipped, false);
    }

    private static long SafeLength(FileInfo f) { try { return f.Length; } catch (Exception e) when (IsIo(e)) { return 0; } }

    private static bool IsOld(FileSystemInfo i, TimeSpan age)
    {
        if (age == TimeSpan.Zero) return true;
        var cut = DateTime.UtcNow - age;
        // 압축을 푼 파일은 수정 날짜가 옛날일 수 있으므로 만든 날짜도 함께 본다.
        return i.CreationTimeUtc < cut && i.LastWriteTimeUtc < cut;
    }

    /// <summary>링크(정션, 심볼릭 링크)는 절대 따라가지 않는다. 임시 폴더 밖의 파일을 지키기 위해서다.</summary>
    private static bool IsLink(FileSystemInfo i) => (i.Attributes & FileAttributes.ReparsePoint) != 0;

    private static IEnumerable<FileInfo> Files(string root, TempCategory c, CancellationToken ct)
    {
        // 이름 목록이 빠진 방문 기록 항목이 프로필 전체를 지우는 일을 막는다.
        if (c.IsHistory && c.OnlyNames is null) throw new InvalidOperationException("방문 기록 항목에 파일 이름 목록이 없습니다.");
        foreach (var dir in Walk(root, c.Recurse, ct))
        {
            FileInfo[] files;
            try { files = dir.GetFiles(c.Pattern); } catch (Exception e) when (IsIo(e)) { continue; }
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                bool take;
                try { take = !IsLink(f) && c.OnlyNames?.Contains(f.Name) != false && IsOld(f, c.MinAge); } catch (Exception e) when (IsIo(e)) { take = false; }
                if (take) yield return f;
            }
        }
    }

    private static List<string> Dirs(string root, TempCategory c, CancellationToken ct) =>
        Walk(root, true, ct).Skip(1).Where(d => { try { return IsOld(d, c.MinAge); } catch (Exception e) when (IsIo(e)) { return false; } })
            .Select(d => d.FullName).ToList();

    private static IEnumerable<DirectoryInfo> Walk(string root, bool recurse, CancellationToken ct)
    {
        var start = new DirectoryInfo(root);
        if (!start.Exists || IsLink(start) || !SafeDelete.IsPlainPath(root)) yield break;
        var stack = new Stack<DirectoryInfo>([start]);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            yield return d;
            if (!recurse) continue;
            DirectoryInfo[] subs;
            try { subs = d.GetDirectories(); } catch (Exception e) when (IsIo(e)) { continue; }
            foreach (var s in subs) if (!IsLink(s)) stack.Push(s);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
    private static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHEmptyRecycleBinW")]
    private static extern int SHEmptyRecycleBin(nint hwnd, string? root, uint flags);
}
