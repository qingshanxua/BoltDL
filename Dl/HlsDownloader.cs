// BoltDL · HLS(m3u8) 下载
//
// 对照证据：BoltDL.exe 的 RTTI 里有 CM3UParser / CTSReader / CTSOutBeffer /
// CTSAVMixer / CMp4Converter，以及自定义协议 hls-to-mp4 、idmhlstomp4v2:// 、
// hlstoidm://。原版就是把 HLS 分片拉下来再合成 MP4，这里做功能等价的实现。
//
// 支持：
//   * master playlist 选流（按 BANDWIDTH 挑最高，或 options.HlsVariant 指定序号）
//   * media playlist 顺序取分片，支持 #EXT-X-MAP 初始化段（fMP4）
//   * 相对/绝对 URL 解析
//   * 并发下载分片，失败段级重试
//   * 合并：TS 分片直接拼接；fMP4 先写 init 再拼分片
//
// 不支持（明说）：DRM(EXT-X-KEY AES-128 / SAMPLE-AES)、#EXT-X-BYTERANGE 区间分片。

using System.Net;
using BoltDL.Http;

namespace BoltDL.Dl;

public sealed class HlsException(string message) : Exception(message);

public sealed record HlsVariant(string Uri, long Bandwidth, string? Resolution);

public sealed record HlsMedia(
    string Uri,
    List<string> Segments,
    string? InitSegment,
    bool IsFmp4,
    double TotalDuration);

public static class HlsPlaylist
{
    public static bool LooksLikeHls(string url, string? contentType)
    {
        if (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)) return true;
        var ct = (contentType ?? "").ToLowerInvariant();
        return ct.Contains("mpegurl");
    }

    public static bool IsMaster(string text) => text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal);

    public static List<HlsVariant> ParseMaster(string text, string baseUri)
    {
        var list = new List<HlsVariant>();
        var lines = Split(text);
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)) continue;

            long bw = 0;
            string? res = null;
            foreach (var attr in Attrs(line))
            {
                if (attr.Key.Equals("BANDWIDTH", StringComparison.OrdinalIgnoreCase))
                    long.TryParse(attr.Value, out bw);
                else if (attr.Key.Equals("RESOLUTION", StringComparison.OrdinalIgnoreCase))
                    res = attr.Value;
            }

            // 下一行非注释即子清单地址
            for (int j = i + 1; j < lines.Count; j++)
            {
                if (lines[j].StartsWith("#", StringComparison.Ordinal)) continue;
                list.Add(new HlsVariant(Abs(lines[j], baseUri), bw, res));
                break;
            }
        }
        return list;
    }

    public static HlsMedia ParseMedia(string text, string baseUri)
    {
        var segments = new List<string>();
        string? init = null;
        double dur = 0;
        bool fmp4 = false;

        foreach (var line in Split(text))
        {
            if (line.StartsWith("#EXT-X-KEY", StringComparison.Ordinal)
                && line.Contains("METHOD=", StringComparison.OrdinalIgnoreCase)
                && !line.Contains("METHOD=NONE", StringComparison.OrdinalIgnoreCase))
            {
                throw new HlsException("该流启用了加密（EXT-X-KEY），当前实现不支持 DRM/加密分片");
            }

            if (line.StartsWith("#EXT-X-MAP", StringComparison.Ordinal))
            {
                foreach (var attr in Attrs(line))
                    if (attr.Key.Equals("URI", StringComparison.OrdinalIgnoreCase))
                    {
                        init = Abs(attr.Value, baseUri);
                        fmp4 = true;
                    }
                continue;
            }

            if (line.StartsWith("#EXTINF", StringComparison.Ordinal))
            {
                var v = line["#EXTINF:".Length..].TrimEnd(',');
                var comma = v.IndexOf(',');
                if (comma > 0) v = v[..comma];
                if (double.TryParse(v, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var d))
                    dur += d;
                continue;
            }

            if (line.StartsWith("#EXT-X-BYTERANGE", StringComparison.Ordinal))
                throw new HlsException("该流使用 EXT-X-BYTERANGE 区间分片，当前实现不支持");

            if (line.StartsWith("#", StringComparison.Ordinal) || line.Length == 0) continue;

            segments.Add(Abs(line, baseUri));
        }

        if (segments.Count == 0) throw new HlsException("清单里没有分片");
        return new HlsMedia(baseUri, segments, init, fmp4, dur);
    }

    private static List<string> Split(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();

    private static IEnumerable<(string Key, string Value)> Attrs(string line)
    {
        var colon = line.IndexOf(':');
        if (colon < 0) yield break;
        var body = line[(colon + 1)..];

        int i = 0;
        while (i < body.Length)
        {
            int eq = body.IndexOf('=', i);
            if (eq < 0) yield break;
            var key = body[i..eq].Trim();
            int vStart = eq + 1;
            string val;
            if (vStart < body.Length && body[vStart] == '"')
            {
                int close = body.IndexOf('"', vStart + 1);
                if (close < 0) yield break;
                val = body[(vStart + 1)..close];
                i = close + 1;
                if (i < body.Length && body[i] == ',') i++;
            }
            else
            {
                int comma = body.IndexOf(',', vStart);
                if (comma < 0) { val = body[vStart..].Trim(); i = body.Length; }
                else { val = body[vStart..comma].Trim(); i = comma + 1; }
            }
            yield return (key, val);
        }
    }

    private static string Abs(string u, string baseUri) => new Uri(new Uri(baseUri), u).ToString();
}

public sealed class HlsDownloader
{
    private readonly HttpClient _http;
    private SpeedLimiter _limiter = new(0);

    public HlsDownloader()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None,
        };
        if (HttpProbe.Insecure)
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public DownloadResult Run(string url, DownloadOptions opt, Action<ProgressSnapshot>? onProgress = null)
    {
        var started = DateTime.UtcNow;
        // 全部分片共享一个令牌桶：并发 N 路时总速率仍是设定值
        _limiter = opt.MakeLimiter();

        // 1) 取清单文本，区分 master / media
        var (text, finalUrl) = FetchText(url, opt);
        HlsMedia media;
        List<HlsVariant>? variants = null;

        if (HlsPlaylist.IsMaster(text))
        {
            variants = HlsPlaylist.ParseMaster(text, finalUrl);
            if (variants.Count == 0) throw new HlsException("master 清单里没有可用的流");

            // 按码率挑最高的（options.HlsMaxBandwidth 可限制）
            var ordered = variants.OrderByDescending(v => v.Bandwidth).ToList();
            if (opt.HlsMaxBandwidth is > 0)
                ordered = ordered.Where(v => v.Bandwidth <= opt.HlsMaxBandwidth.Value).ToList();
            if (ordered.Count == 0) ordered = variants;

            var chosen = opt.HlsVariantIndex is { } idx && idx >= 0 && idx < ordered.Count
                ? ordered[idx]
                : ordered[0];

            var (subText, subUrl) = FetchText(chosen.Uri, opt);
            media = HlsPlaylist.ParseMedia(subText, subUrl);
        }
        else
        {
            media = HlsPlaylist.ParseMedia(text, finalUrl);
        }

        // 2) 目标文件
        string outPath = opt.OutputPath ?? Path.Combine(Environment.CurrentDirectory, GuessName(url, media));
        if (Directory.Exists(outPath))
            outPath = Path.Combine(outPath, GuessName(url, media));

        // 扩展名必须在写文件之前定下来：调用方可能给了个没有后缀的名字，
        // 若等写完再 ChangeExtension，磁盘上的文件和返回路径就对不上了。
        if (!Path.HasExtension(outPath))
            outPath += media.IsFmp4 ? ".mp4" : ".ts";

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);

        int total = media.Segments.Count;
        int done = 0;
        long bytesDone = 0;
        var meter = new RateMeter();
        var gate = new object();
        int retries = 0;

        // 3) 分片下载：先落到临时目录，全部齐了再顺序拼接，
        //    避免边下边拼导致顺序错乱或中途失败留下坏文件。
        var tmpDir = Path.Combine(Path.GetTempPath(), "boltdl-hls-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);

        try
        {
            var parts = new string[total];

            // 有 init 段（fMP4）时先取它，序号记 -1
            if (media.InitSegment is not null)
            {
                var initPath = Path.Combine(tmpDir, "init.part");
                DownloadOne(media.InitSegment, initPath, opt);
                parts = new string[total + 1];
                parts[0] = initPath;
            }
            int offset = media.InitSegment is null ? 0 : 1;

            try
            {
            Parallel.For(0, total, new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, opt.Connections),
                    CancellationToken = opt.Cancel,
                },
                i =>
                {
                    var segPath = Path.Combine(tmpDir, $"{i:D6}.part");
                    int attempt = 0;
                    while (true)
                    {
                        try
                        {
                            long n = DownloadOne(media.Segments[i], segPath, opt);
                            lock (gate)
                            {
                                parts[i + offset] = segPath;
                                done++;
                                bytesDone += n;
                                if (onProgress is not null)
                                {
                                    // 总字节数事先未知（-1），进度按分片数计
                                    double rate = meter.Add(bytesDone);
                                    onProgress(new ProgressSnapshot(
                                        -1, bytesDone, rate,
                                        Math.Min(opt.Connections, total - done + 1),
                                        total, done, retries));
                                }
                            }
                            return;
                        }
                        catch (Exception) when (attempt++ < opt.MaxRetries && !opt.Cancel.IsCancellationRequested)
                        {
                            lock (gate) { retries++; }
                            Thread.Sleep(150 * attempt);
                        }
                    }
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (AggregateException ae) when (opt.Cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException("已暂停", ae, opt.Cancel);
            }
            catch (AggregateException ae)
            {
                // 别把 "One or more errors occurred" 抛给用户，给出第一个真实原因
                throw new HlsException("分片下载失败: " + ae.Flatten().InnerExceptions[0].Message);
            }

            // 4) 顺序拼接
            using (var outFs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1))
            {
                long written = 0;
                foreach (var p in parts)
                {
                    if (p is null) throw new HlsException("有分片未成功下载");
                    using var part = File.OpenRead(p);
                    part.CopyTo(outFs, 1 << 20);
                    written += part.Length;
                }
                outFs.Flush(true);
                bytesDone = written;
            }

            onProgress?.Invoke(new ProgressSnapshot(bytesDone, bytesDone, 0, 0, total, total, retries));

            return new DownloadResult(outPath, bytesDone, true, total, retries, DateTime.UtcNow - started);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    private (string text, string finalUrl) FetchText(string url, DownloadOptions opt)
    {
        // 一次请求即可：HttpClient 自动跟随重定向，相对地址必须以重定向后的地址为基准
        var (status, body, finalUrl) = FetchBytes(url, opt);
        if (status is < 200 or >= 400) throw new HlsException($"清单请求失败: HTTP {status}");
        return (System.Text.Encoding.UTF8.GetString(body), finalUrl);
    }

    private long DownloadOne(string url, string dest, DownloadOptions opt)
    {
        var (status, body, _) = FetchBytes(url, opt);
        if (status is < 200 or >= 400) throw new HlsException($"分片请求失败 HTTP {status}: {url}");
        File.WriteAllBytes(dest, body);
        return body.Length;
    }

    private (int status, byte[] body, string finalUrl) FetchBytes(string url, DownloadOptions opt)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", opt.UserAgent ?? HttpProbe.DefaultUserAgent);
                req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                if (opt.Referer is not null) req.Headers.TryAddWithoutValidation("Referer", opt.Referer);
                if (opt.Cookie is not null) req.Headers.TryAddWithoutValidation("Cookie", opt.Cookie);

                using var resp = _http.Send(req, HttpCompletionOption.ResponseHeadersRead, opt.Cancel);
                using var _reg = opt.Cancel.Register(() => { try { resp.Dispose(); } catch { } });   // 打断读体
                using var stream = resp.Content.ReadAsStream();
                using var ms = new MemoryStream();

                // 边读边记账：所有并发分片共享同一令牌桶
                var buf = new byte[64 * 1024];
                int n;
                while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    int cool = _limiter.Charge(n);
                    if (cool > 0) Thread.Sleep(cool);
                }

                string finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
                return ((int)resp.StatusCode, ms.ToArray(), finalUrl);
            }
            catch (Exception) when (attempt < opt.MaxRetries && !opt.Cancel.IsCancellationRequested)
            {
                Thread.Sleep(150 * (attempt + 1));
            }
        }
    }

    private static string GuessName(string url, HlsMedia media)
    {
        var path = new Uri(url).AbsolutePath;
        var name = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(name)) name = "hls-stream";
        name = Path.GetFileNameWithoutExtension(name);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (name.Length == 0) name = "hls-stream";
        return name + (media.IsFmp4 ? ".mp4" : ".ts");
    }
}
