using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace BrainyCleaner.Core;

/// <summary>GitHub에 올라온 새 버전. Url이 null이면 안전하게 내려받을 정보가 없다는 뜻이다.</summary>
public sealed record NewVersion(Version Version, long Bytes, string Sha256, string? Url)
{
    public string FileName => $"BrainyCleaner-{Version}.exe";
}

/// <summary>새 버전 확인과 내려받기. 읽기 요청만 보내며, 프로그램 이름 말고는 아무 정보도 덧붙이지 않는다. 내려받은 파일을 실행하지는 않는다.</summary>
public sealed class Updates(HttpMessageHandler? handler = null)
{
    public const string Page = "https://github.com/brainy2357/brainy-cleaner/releases/latest";
    private const string Api = "https://api.github.com/repos/brainy2357/brainy-cleaner/releases/latest", Files = "https://github.com/brainy2357/brainy-cleaner/releases/download/";
    private const long MaxBytes = 300L << 20;
    private readonly HttpClient _http = Create(handler);

    private static HttpClient Create(HttpMessageHandler? handler)
    {
        // 제한 시간은 Limit에서 구간마다 따로 잰다. 큰 파일이라 전체 시간으로는 정할 수 없다.
        var c = new HttpClient(handler ?? new SocketsHttpHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BrainyCleaner", null)); // GitHub가 요구한다.
        return c;
    }

    /// <summary>지금 버전보다 새로운 정식 버전이 있으면 돌려준다.</summary>
    public async Task<NewVersion?> Check(Version current, CancellationToken ct)
    {
        using var r = await Limit(t => _http.GetAsync(Api, HttpCompletionOption.ResponseHeadersRead, t), ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null; // 아직 올린 버전이 없다.
        r.EnsureSuccessStatusCode();
        return Parse(await Limit(r.Content.ReadAsStringAsync, ct), current);
    }

    public static NewVersion? Parse(string json, Version current)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!Version.TryParse(doc.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v'), out var v) || v <= current) return null;
            var none = new NewVersion(v, 0, "", null);
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != none.FileName) continue;
                var size = a.GetProperty("size").GetInt64();
                var url = a.GetProperty("browser_download_url").GetString() ?? "";
                var digest = a.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
                // 검사할 값이 없거나 이 저장소의 파일이 아니면 내려받지 않는다.
                var good = url.StartsWith(Files, StringComparison.Ordinal) && size is > 0 and <= MaxBytes
                    && digest.Length == 71 && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest[7..].All(char.IsAsciiHexDigit);
                return good ? new(v, size, digest[7..].ToUpperInvariant(), url) : none;
            }
            return none;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new IOException("GitHub가 보낸 새 버전 정보를 읽지 못했습니다.", e); }
    }

    /// <summary>폴더에 내려받고, 크기와 SHA256이 맞을 때만 실행 파일 이름을 붙인다. 이미 있는 파일은 덮어쓰지 않는다.</summary>
    public async Task<string> Download(NewVersion n, string folder, IProgress<int>? progress, CancellationToken ct)
    {
        if (n.Url is null) throw new InvalidOperationException("내려받을 파일 정보가 없습니다.");
        string Name(int i) => Path.Combine(folder, i == 0 ? n.FileName : $"{Path.GetFileNameWithoutExtension(n.FileName)} ({i}).exe");
        var free = 0;
        for (; File.Exists(Name(free)); free++) if (Matches(Name(free), n)) return Name(free);

        var part = Path.Combine(folder, $"{n.FileName}.{Guid.NewGuid():N}.part");
        try
        {
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using var r = await Limit(t => _http.GetAsync(n.Url, HttpCompletionOption.ResponseHeadersRead, t), ct);
                r.EnsureSuccessStatusCode();
                await using var from = await r.Content.ReadAsStreamAsync(ct);
                await using (var to = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[1 << 16]; long total = 0; var step = 0;
                    while (await Limit(t => from.ReadAsync(buffer, t).AsTask(), ct) is var got and > 0)
                    {
                        if ((total += got) > n.Bytes) break; // 알려 준 크기보다 크면 더 받지 않는다.
                        sha.AppendData(buffer, 0, got);
                        await to.WriteAsync(buffer.AsMemory(0, got), ct);
                        if (total * 10 / n.Bytes is var now && now > step) { step = (int)now; progress?.Report(step * 10); }
                    }
                    if (total != n.Bytes || Convert.ToHexString(sha.GetHashAndReset()) != n.Sha256)
                        throw new IOException("내려받은 파일이 GitHub에 등록된 파일과 달라 지웠습니다. 잠시 뒤 다시 시도해 주세요.");
                }
            }
            // 브라우저로 내려받았을 때처럼 인터넷에서 온 파일이라고 표시해, 실행할 때 윈도우의 보안 검사를 받게 한다.
            try { File.WriteAllText(part + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
            catch (Exception e) when (e is IOException or NotSupportedException) { } // FAT 계열 드라이브에는 이 표시를 남길 수 없다. 내용은 이미 검사했다.
            File.Move(part, Name(free));
            return Name(free);
        }
        finally { File.Delete(part); }
    }

    private static bool Matches(string file, NewVersion n)
    {
        using var f = File.OpenRead(file);
        return f.Length == n.Bytes && Convert.ToHexString(SHA256.HashData(f)) == n.Sha256;
    }

    /// <summary>30초 동안 답이 없으면 멈춘다. 사용자가 취소한 것과 구별해 오류로 알린다.</summary>
    private static async Task<T> Limit<T>(Func<CancellationToken, Task<T>> step, CancellationToken ct)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await step(t.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new HttpRequestException("timeout"); }
    }

    /// <summary>사용자가 바꿔 둔 위치까지 반영한 "다운로드" 폴더.</summary>
    public static string DownloadsFolder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(ref id, 0, 0, out var p) != 0) throw new IOException("다운로드 폴더를 찾지 못했습니다.");
        try { return Directory.CreateDirectory(Marshal.PtrToStringUni(p)!).FullName; }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);
}
