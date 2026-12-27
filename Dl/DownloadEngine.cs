// BoltDL · 下载引擎
//
// 三层结构对应原版：
//   HttpProbe    ≈ CFirstParser / CFormatParsing / CContentTypeChecker
//   ChunkPlanner ≈ ChunksList::CreateNewItem / FindMaxFreeChunk
//   Engine       ≈ CDownloadComponents / CDownload / Connection（由 reactor 驱动）
//
// 行为对齐点：
//   * 一条 select 循环驱动全部连接（不是每连接一线程）
//   * 每段一个 Range 请求，校验 206 + Content-Range 起始偏移
//   * 段级重试，不整文件重下
//   * 断点续传靠 sidecar + ETag/Last-Modified 一致性校验
//   * 服务端不支持 Range 时退化为单流顺序下载（含 chunked 解码）

using System.Net.Sockets;
using BoltDL.Http;
using BoltDL.Net;

namespace BoltDL.Dl;

public sealed class DownloadOptions
{
    public int Connections { get; set; } = 8;
    public long LimitBytesPerSec { get; set; }
    public string? OutputPath { get; set; }
    public bool Resume { get; set; } = true;
    public int MaxRetries { get; set; } = 5;
    public int TimeoutMs { get; set; } = 20_000;
    public string? UserAgent { get; set; }
    public string? Cookie { get; set; }
    public string? Referer { get; set; }
    public bool Quiet { get; set; }

    // HLS 相关
    /// <summary>限制 master 清单里可选的最高码率（bps）；0 表示不限，取最高。</summary>
    public long? HlsMaxBandwidth { get; set; }
    /// <summary>按码率降序后选第几个流；null 表示取第一个（最高码率）。</summary>
    public int? HlsVariantIndex { get; set; }

    // 界面相关
    /// <summary>取消 = 暂停：分段下载会先落续传状态再退出，抛 OperationCanceledException。</summary>
    public CancellationToken Cancel { get; set; }
    /// <summary>外部提供的限速器（可运行中调速）；为空时按 LimitBytesPerSec 新建。</summary>
    public SpeedLimiter? Limiter { get; set; }

    internal SpeedLimiter MakeLimiter() => Limiter ?? new SpeedLimiter(LimitBytesPerSec);
    internal bool Throttled => LimitBytesPerSec > 0 || Limiter is not null;

    internal DownloadOptions WithoutCookie() => new()
    {
        Connections = Connections,
        LimitBytesPerSec = LimitBytesPerSec,
        OutputPath = OutputPath,
        Resume = Resume,
        MaxRetries = MaxRetries,
        TimeoutMs = TimeoutMs,
        UserAgent = UserAgent,
        Cookie = null,
        Referer = Referer,
        Quiet = Quiet,
        HlsMaxBandwidth = HlsMaxBandwidth,
        HlsVariantIndex = HlsVariantIndex,
        Cancel = Cancel,
        Limiter = Limiter,
    };
}

/// <summary>某一段在某一时刻的进度（给界面的分段条与连接列表）。</summary>
public readonly record struct ChunkView(int Index, long Start, long End, long Received, ChunkState State);

public sealed record ProgressSnapshot(
    long Total,
    long Received,
    double BytesPerSec,
    int ActiveConnections,
    int TotalChunks,
    int DoneChunks,
    int Retries)
{
    /// <summary>分段视图；单流 / HLS 为 null。</summary>
    public ChunkView[]? Chunks { get; init; }
    /// <summary>是否支持断点续传（服务端支持 Range 且已知长度）。</summary>
    public bool Resumable { get; init; }
}

public sealed record DownloadResult(
    string OutputPath,
    long Bytes,
    bool Segmented,
    int Chunks,
    int Retries,
    TimeSpan Elapsed);

public sealed class RangeIgnoredException() : IOException("服务端声明支持 Range，实际却返回 200 全量");

public sealed class DownloadEngine
{
    private readonly object _gate = new();

    public DownloadResult Run(string url, DownloadOptions opt, Action<ProgressSnapshot>? onProgress = null)
    {
        var started = DateTime.UtcNow;
        opt.Cancel.ThrowIfCancellationRequested();

        // HLS：分片流不能按普通文件下（每个分片只是几百 KB 的碎片），
        // 走专门的清单解析 + 分片合并路径。
        if (HlsPlaylist.LooksLikeHls(url, null))
            return new HlsDownloader().Run(url, opt, onProgress);

        var probe = HttpProbe.Probe(url, opt.TimeoutMs,
            new HttpProbe.ReqHeaders(opt.UserAgent, opt.Referer, opt.Cookie));
        if (probe.StatusCode is < 200 or >= 400)
            throw new InvalidOperationException($"服务器返回 {probe.StatusCode}");

        if (HlsPlaylist.LooksLikeHls(probe.FinalUrl, probe.ContentType))
            return new HlsDownloader().Run(url, opt, onProgress);

        // 实际下载走重定向后的最终地址；续传状态仍以用户给的原始 URL 为键
        // （签名类直链每次重定向的目标都可能不同）。
        // 若重定向跨出原站根域，实际拉取数据时剥离原站 Cookie。
        string fetchUrl = probe.FinalUrl;
        var fetchOpt = HttpProbe.SameBaseDomain(url, fetchUrl) ? opt : opt.WithoutCookie();
        string outPath = ResolveOutputPath(fetchUrl, probe, opt.OutputPath, url);
        bool canSegment = probe.AcceptRanges && probe.ContentLength is > 0 && !probe.IsChunked;

        if (!canSegment)
        {
            long written = RunSingleStream(fetchUrl, outPath, fetchOpt, onProgress);
            return new DownloadResult(outPath, written, false, 1, 0, DateTime.UtcNow - started);
        }

        long total = probe.ContentLength!.Value;
        var state = LoadOrPlan(url, outPath, probe, total, fetchOpt);
        long already = state.Chunks.Sum(c => c.Received);

        bool tls = new Uri(fetchUrl).Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        try
        {
            var (bytes, retries) = tls
                ? RunSegmentedTls(fetchUrl, outPath, probe, total, state, fetchOpt, already, onProgress)
                : RunSegmented(fetchUrl, outPath, probe, total, state, fetchOpt, already, onProgress);

            return new DownloadResult(outPath, bytes, true, state.Chunks.Count, retries,
                DateTime.UtcNow - started);
        }
        catch (RangeIgnoredException)
        {
            // 探测阶段说支持 Range，分段请求却拿到 200：退回单流，丢弃分段状态
            try { File.Delete(outPath + ".boltdlstate"); } catch { }
            long written = RunSingleStream(fetchUrl, outPath, fetchOpt, onProgress);
            return new DownloadResult(outPath, written, false, 1, 0, DateTime.UtcNow - started);
        }
    }

    // ───────────────────────── 分段路径 ─────────────────────────

    private (long bytes, int retries) RunSegmented(
        string url, string outPath, ProbeResult probe, long total,
        ChunkMapState state, DownloadOptions opt, long already,
        Action<ProgressSnapshot>? onProgress)
    {
        var uri = new Uri(url);
        var limiter = opt.MakeLimiter();
        var meter = new RateMeter();
        var reactor = new Reactor();

        var pending = new Queue<Chunk>(state.Chunks.Where(c => !c.IsComplete));
        var active = new Dictionary<Connection, Chunk>();
        var retries = 0;
        int nextId = 0;
        long totalDone = already;

        using var fs = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                      FileShare.Read, 1, FileOptions.None);
        if (fs.Length < total) fs.SetLength(total);

        var statePath = outPath + ".boltdlstate";
        long lastSave = Environment.TickCount64;
        bool rangeIgnored = false;
        var failedAt = new Dictionary<Chunk, long>();
        string? lastError = null;
        var (host, port, _) = HttpProbe.Endpoint(url);

        void Persist()
        {
            try { state.Save(statePath); } catch { }
        }

        void Spawn(Chunk chunk)
        {
            chunk.State = ChunkState.Active;
            int id = Interlocked.Increment(ref nextId);

            var conn = new Connection(
                id,
                onHead: (c, head) =>
                {
                    if (head.StatusCode == 200)
                    {
                        // 服务端忽略了 Range：继续收只会把全量内容写进本段位置，必须立刻中止
                        rangeIgnored = true;
                        c.Abort("服务端忽略 Range（返回 200）");
                        return;
                    }
                    if (head.StatusCode != 206) { c.Abort($"期望 206，收到 {head.StatusCode}"); return; }
                    // 起点不符时绝不能"校正"：那会把中间没收到的字节记成已收，留下空洞
                    if (head.ContentRange is { } r && r.start != chunk.NextOffset)
                        c.Abort($"Content-Range 起点 {r.start} ≠ 请求 {chunk.NextOffset}");
                },
                onBody: (c, data) =>
                {
                    // 先落盘再节流，顺序不可颠倒，否则丢字节
                    int take = (int)Math.Min(data.Length, chunk.Remaining);
                    if (take > 0)
                    {
                        lock (_gate)
                        {
                            fs.Seek(chunk.NextOffset, SeekOrigin.Begin);
                            fs.Write(data[..take]);
                            chunk.Received += take;
                            totalDone += take;
                        }
                        int cool = limiter.Charge(take);
                        if (cool > 0) c.Defer(cool);   // 只冷却本连接，其他段继续跑
                    }
                    // 本段收满即收工，不越界写、也不必等服务端关连接
                    if (chunk.IsComplete) c.Finish();
                    return true;
                },
                onComplete: c =>
                {
                    lock (_gate) { active.Remove(c); }
                    chunk.State = chunk.IsComplete ? ChunkState.Done : ChunkState.Failed;
                    if (!chunk.IsComplete) failedAt[chunk] = Environment.TickCount64;
                },
                onError: (c, why) =>
                {
                    lock (_gate) { active.Remove(c); }
                    chunk.State = ChunkState.Failed;
                    failedAt[chunk] = Environment.TickCount64;
                    lastError = why;
                });

            lock (_gate) { active[conn] = chunk; }

            // 限速时收窄窗口形成背压、缩小每轮预算；不限速时放开以吃满带宽
            bool throttled = opt.Throttled;
            conn.RecvBudgetPerRound = throttled ? 64 * 1024 : 256 * 1024;
            conn.ReceiveBufferSize = throttled ? 32 * 1024 : 512 * 1024;

            reactor.Add(conn);
            conn.Begin(host, port,
                HttpProbe.BuildRequest(uri, "GET", (chunk.NextOffset, chunk.End), keepAlive: false,
                    opt.UserAgent, opt.Referer, opt.Cookie),
                opt.TimeoutMs);
        }

        bool keepGoing()
        {
            if (rangeIgnored || opt.Cancel.IsCancellationRequested) return false;
            if (state.Chunks.All(c => c.IsComplete)) return false;
            lock (_gate)
            {
                return pending.Count > 0 || active.Count > 0
                       || state.Chunks.Any(c => c.State == ChunkState.Failed && c.Attempts < opt.MaxRetries);
            }
        }

        long lastReport = 0;

        void onIdle()
        {
            // 1) 失败段退避后重排队（避免对拒绝连接的服务器原地狂刷）
            long nowMs = Environment.TickCount64;
            var failed = state.Chunks
                .Where(c => c.State == ChunkState.Failed && !c.IsComplete)
                .ToList();

            foreach (var chunk in failed)
            {
                if (chunk.Attempts >= opt.MaxRetries) continue;
                if (failedAt.TryGetValue(chunk, out var at) && nowMs - at < 300L * (chunk.Attempts + 1)) continue;
                chunk.Attempts++;
                retries++;
                chunk.State = ChunkState.Pending;
                pending.Enqueue(chunk);
            }

            // 2) 补满连接位
            lock (_gate)
            {
                while (active.Count < opt.Connections && pending.Count > 0)
                {
                    var chunk = pending.Dequeue();
                    if (chunk.IsComplete) { chunk.State = ChunkState.Done; continue; }
                    Spawn(chunk);
                }
            }

            // 3) 进度（节流到 10 次/秒：onIdle 每轮 select 都会调，界面不需要那么密）
            if (onProgress is not null && nowMs - lastReport >= 100)
            {
                lastReport = nowMs;
                double rate = meter.Add(totalDone);
                onProgress(new ProgressSnapshot(total, totalDone, rate, active.Count,
                    state.Chunks.Count, state.Chunks.Count(c => c.IsComplete), retries)
                {
                    Chunks = Views(state), Resumable = true,
                });
            }

            // 4) 定期落状态
            long now = Environment.TickCount64;
            if (now - lastSave > 1000) { Persist(); lastSave = now; }
        }

        reactor.Run(keepGoing, onIdle);
        reactor.Shutdown();

        if (rangeIgnored) throw new RangeIgnoredException();

        var incomplete = state.Chunks.Where(c => !c.IsComplete).ToList();
        if (incomplete.Count > 0)
        {
            foreach (var c in incomplete) c.State = ChunkState.Pending;
            Persist();
            opt.Cancel.ThrowIfCancellationRequested();   // 暂停：状态已保存，交给调用方
            throw new IOException(
                $"仍有 {incomplete.Count} 段未完成（共 {state.Chunks.Count} 段）。进度已保存，可断点续传。" +
                (lastError is null ? "" : $" 最后错误: {lastError}"));
        }

        fs.Flush(true);
        try { File.Delete(statePath); } catch { }

        onProgress?.Invoke(new ProgressSnapshot(total, total, 0, 0,
            state.Chunks.Count, state.Chunks.Count, retries) { Chunks = Views(state), Resumable = true });

        return (total, retries);
    }

    private static ChunkView[] Views(ChunkMapState s) =>
        s.Chunks.Select(c => new ChunkView(c.Index, c.Start, c.End, c.Received, c.State)).ToArray();

    private ChunkMapState LoadOrPlan(string url, string outPath, ProbeResult probe,
                                     long total, DownloadOptions opt)
    {
        var statePath = outPath + ".boltdlstate";
        // 状态文件只有在输出文件仍在、且尺寸对得上时才可信；
        // 否则"已收"的字节其实已经不在磁盘上了，续传会产出一个中间全是 0 的坏文件。
        bool fileOk = File.Exists(outPath) && new FileInfo(outPath).Length == total;
        if (opt.Resume && fileOk)
        {
            var existing = ChunkMapState.TryLoad(statePath);
            if (existing is not null && existing.Total == total && existing.Url == url)
            {
                bool same = true;
                if (probe.Headers.TryGetValue("etag", out var et) && existing.ETag is not null)
                    same &= et == existing.ETag;
                if (probe.Headers.TryGetValue("last-modified", out var lm) && existing.LastModified is not null)
                    same &= lm == existing.LastModified;

                if (same)
                {
                    foreach (var c in existing.Chunks)
                    {
                        c.Attempts = 0;   // 新一轮运行，重试额度重置
                        if (c.Received < 0) c.Received = 0;
                        if (c.Received > c.Length) c.Received = c.Length;
                        c.State = c.IsComplete ? ChunkState.Done : ChunkState.Pending;
                    }
                    return existing;
                }
            }
        }

        var chunks = ChunkPlanner.Plan(total, opt.Connections);
        return new ChunkMapState
        {
            Url = url,
            Total = total,
            ETag = probe.Headers.GetValueOrDefault("etag"),
            LastModified = probe.Headers.GetValueOrDefault("last-modified"),
            Chunks = chunks,
        };
    }

    // ───────────────── HTTPS（worker 池）路径 ─────────────────
    //
    // SslStream 是阻塞流，无法放进 select 反应堆做多路复用。
    // 这里用「N 个 worker 线程，各自持有一条 TLS 连接，共享待办队列 + 全局限速器」
    // 达到与明文路径相同的并发语义；这是与原版唯一的结构性差异
    // （原版把 TLS 客户端嵌进了自己的 select 循环，见 04-clone-design.md D2）。

    private (long bytes, int retries) RunSegmentedTls(
        string url, string outPath, ProbeResult probe, long total,
        ChunkMapState state, DownloadOptions opt, long already,
        Action<ProgressSnapshot>? onProgress)
    {
        var uri = new Uri(url);
        var (host, port, _) = HttpProbe.Endpoint(url);
        var limiter = opt.MakeLimiter();
        var meter = new RateMeter();

        using var fs = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                      FileShare.Read, 1, FileOptions.None);
        if (fs.Length < total) fs.SetLength(total);

        var workLock = new object();
        var queue = new List<Chunk>(state.Chunks.Where(c => !c.IsComplete));
        long totalDone = already;
        int retries = 0;

        var statePath = outPath + ".boltdlstate";
        long lastSave = Environment.TickCount64;
        bool rangeIgnored = false;   // worker 间只做单向置位，读到旧值最多多发一个请求
        string? lastError = null;

        void Persist() { try { state.Save(statePath); } catch { } }

        bool Next(out Chunk? chunk)
        {
            lock (workLock)
            {
                if (queue.Count == 0 || opt.Cancel.IsCancellationRequested) { chunk = null; return false; }
                chunk = queue[0];
                queue.RemoveAt(0);
                chunk.State = ChunkState.Active;
                return true;
            }
        }

        int ActiveCount()
        {
            lock (workLock) return state.Chunks.Count(c => c.State == ChunkState.Active);
        }

        void WriteBody(Chunk chunk, ReadOnlySpan<byte> data)
        {
            long take = Math.Min(data.Length, chunk.Length - chunk.Received);
            if (take <= 0) return;

            lock (workLock)
            {
                fs.Seek(chunk.Start + chunk.Received, SeekOrigin.Begin);
                fs.Write(data[..(int)take]);
                chunk.Received += take;
                totalDone += take;
            }

            int cool = limiter.Charge((int)take);
            if (cool > 0) opt.Cancel.WaitHandle.WaitOne(cool);   // 可被暂停打断的节流等待
        }

        void FetchChunk(Chunk chunk)
        {
            var stream = HttpProbe.OpenStream(host, port, tls: true, opt.TimeoutMs, out var tcp);
            // 暂停时直接关连接，打断阻塞中的 Read
            using var reg = opt.Cancel.Register(() => { try { tcp.Close(); } catch { } });
            using (tcp)
            using (stream)
            {
                var req = System.Text.Encoding.UTF8.GetBytes(HttpProbe.BuildRequest(
                    uri, "GET", (chunk.NextOffset, chunk.End), keepAlive: false,
                    opt.UserAgent, opt.Referer, opt.Cookie));
                stream.Write(req, 0, req.Length);
                stream.Flush();

                var buf = new byte[64 * 1024];
                var headBuf = new MemoryStream();
                HttpResponseHead? head = null;

                while (head is null)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) throw new IOException("连接提前关闭");
                    headBuf.Write(buf, 0, n);

                    var arr = headBuf.GetBuffer();
                    int len = (int)headBuf.Length;
                    int headEnd = -1;
                    for (int i = 0; i + 3 < len; i++)
                        if (arr[i] == 13 && arr[i + 1] == 10 && arr[i + 2] == 13 && arr[i + 3] == 10)
                        { headEnd = i + 4; break; }

                    if (headEnd < 0)
                    {
                        if (len > 64 * 1024) throw new IOException("响应头超长");
                        continue;
                    }

                    head = HttpResponseHead.Parse(
                        System.Text.Encoding.ASCII.GetString(arr, 0, headEnd));

                    if (head.StatusCode == 200) throw new RangeIgnoredException();
                    if (head.StatusCode != 206)
                        throw new IOException($"期望 206，收到 {head.StatusCode}");

                    // 起点不符时不"校正"（会留空洞），判失败重试
                    if (head.ContentRange is { } r && r.start != chunk.NextOffset)
                        throw new IOException($"Content-Range 起点 {r.start} ≠ 请求 {chunk.NextOffset}");

                    int rest = len - headEnd;
                    if (rest > 0) WriteBody(chunk, arr.AsSpan(headEnd, rest));
                }

                while (chunk.Received < chunk.Length)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    WriteBody(chunk, buf.AsSpan(0, n));
                }

                if (chunk.Received < chunk.Length)
                    throw new IOException($"段未收完 ({chunk.Received}/{chunk.Length})");

                chunk.State = ChunkState.Done;
            }
        }

        void Worker()
        {
            while (!rangeIgnored && Next(out var chunk) && chunk is not null)
            {
                while (true)
                {
                    try { FetchChunk(chunk); break; }
                    catch (RangeIgnoredException)
                    {
                        rangeIgnored = true;
                        chunk.State = ChunkState.Failed;
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (opt.Cancel.IsCancellationRequested)
                        {
                            chunk.State = ChunkState.Pending;   // 暂停，不算失败
                            return;
                        }
                        lastError = ex.Message;
                        if (chunk.Attempts >= opt.MaxRetries)
                        {
                            chunk.State = ChunkState.Failed;
                            break;
                        }
                        chunk.Attempts++;
                        Interlocked.Increment(ref retries);
                        chunk.State = ChunkState.Pending;
                        opt.Cancel.WaitHandle.WaitOne(300 * chunk.Attempts);
                    }
                }
            }
        }

        var threads = new List<Thread>(opt.Connections);
        for (int i = 0; i < opt.Connections; i++)
        {
            var t = new Thread(Worker) { IsBackground = true, Name = $"idmtls-{i}" };
            threads.Add(t);
            t.Start();
        }

        while (threads.Any(t => t.IsAlive))
        {
            Thread.Sleep(100);

            if (onProgress is not null)
            {
                double rate = meter.Add(totalDone);
                onProgress(new ProgressSnapshot(total, totalDone, rate, ActiveCount(),
                    state.Chunks.Count, state.Chunks.Count(c => c.IsComplete), retries)
                {
                    Chunks = Views(state), Resumable = true,
                });
            }

            long now = Environment.TickCount64;
            if (now - lastSave > 1000) { Persist(); lastSave = now; }
        }

        foreach (var t in threads) t.Join(1000);

        if (rangeIgnored) throw new RangeIgnoredException();

        var incomplete = state.Chunks.Where(c => !c.IsComplete).ToList();
        if (incomplete.Count > 0)
        {
            foreach (var c in incomplete) c.State = ChunkState.Pending;
            Persist();
            opt.Cancel.ThrowIfCancellationRequested();   // 暂停：状态已保存，交给调用方
            throw new IOException(
                $"仍有 {incomplete.Count} 段未完成（共 {state.Chunks.Count} 段）。进度已保存，可断点续传。" +
                (lastError is null ? "" : $" 最后错误: {lastError}"));
        }

        fs.Flush(true);
        try { File.Delete(statePath); } catch { }

        onProgress?.Invoke(new ProgressSnapshot(total, total, 0, 0,
            state.Chunks.Count, state.Chunks.Count, retries) { Chunks = Views(state), Resumable = true });

        return (total, retries);
    }

    // ─────────────────────── 单流退化路径 ───────────────────────

    private long RunSingleStream(string url, string outPath,
                                 DownloadOptions opt, Action<ProgressSnapshot>? onProgress)
    {
        var uri = new Uri(url);
        var (host, port, tls) = HttpProbe.Endpoint(url);
        var limiter = opt.MakeLimiter();
        var meter = new RateMeter();

        // 走统一建流：http 裸 TCP，https 套 SslStream（之前这里写死了裸 Socket，https 必挂）
        var stream = HttpProbe.OpenStream(host, port, tls, opt.TimeoutMs, out var tcp);
        using var _tcp = tcp;
        using var _stream = stream;
        // 暂停/取消：关连接打断阻塞读（单流不可续传，下次从头来）
        using var _reg = opt.Cancel.Register(() => { try { tcp.Close(); } catch { } });

        var req = System.Text.Encoding.UTF8.GetBytes(
            HttpProbe.BuildRequest(uri, "GET", null, keepAlive: false,
                opt.UserAgent, opt.Referer, opt.Cookie));
        stream.Write(req, 0, req.Length);
        stream.Flush();

        var buf = new byte[64 * 1024];
        var headBuf = new MemoryStream();
        int headEnd = -1;
        HttpResponseHead? head = null;

        using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1);
        var decoder = new ChunkedDecoder();
        var decoded = new byte[128 * 1024];
        long total = 0;
        long lastReport = Environment.TickCount64;
        string? readError = null;

        while (true)
        {
            int n;
            try { n = stream.Read(buf, 0, buf.Length); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                opt.Cancel.ThrowIfCancellationRequested();
                readError = ex.Message; break;   // 含读超时
            }
            if (n <= 0) { opt.Cancel.ThrowIfCancellationRequested(); break; }

            if (head is null)
            {
                headBuf.Write(buf, 0, n);
                var arr = headBuf.GetBuffer();
                int len = (int)headBuf.Length;
                for (int i = 0; i + 3 < len; i++)
                    if (arr[i] == 13 && arr[i + 1] == 10 && arr[i + 2] == 13 && arr[i + 3] == 10)
                    { headEnd = i + 4; break; }

                if (headEnd < 0)
                {
                    if (headBuf.Length > 64 * 1024) throw new IOException("响应头超长");
                    continue;
                }

                head = HttpResponseHead.Parse(
                    System.Text.Encoding.ASCII.GetString(arr, 0, headEnd));
                if (head.StatusCode is < 200 or >= 300)
                    throw new InvalidOperationException($"服务器返回 {head.StatusCode}");

                int rest = len - headEnd;
                if (rest > 0) Feed(arr.AsSpan(headEnd, rest));
            }
            else
            {
                Feed(buf.AsSpan(0, n));
            }

            if (Done()) break;
        }

        fs.Flush(true);

        // 完整性校验：以前这里一律当成功，连接中断会静默产出截断文件
        if (head is null) throw new IOException("未收到响应头" + (readError is null ? "" : $": {readError}"));
        if (head.Chunked && !decoder.Finished)
            throw new IOException($"chunked 流提前结束（已收 {total} B）" + (readError is null ? "" : $": {readError}"));
        if (!head.Chunked && head.ContentLength is { } want && total < want)
            throw new IOException($"连接中断：{total}/{want} B" + (readError is null ? "" : $": {readError}"));

        onProgress?.Invoke(new ProgressSnapshot(total, total, 0, 0, 1, 1, 0));
        return total;

        bool Done() =>
            head is not null &&
            (head.Chunked ? decoder.Finished : head.ContentLength is { } cl && total >= cl);

        void Feed(ReadOnlySpan<byte> data)
        {
            if (head!.Chunked)
            {
                int got = decoder.Decode(data, decoded);
                if (got > 0) Write(decoded.AsSpan(0, got));
            }
            else
            {
                // 不写超过 Content-Length 的部分
                if (head.ContentLength is { } cl && total + data.Length > cl)
                    data = data[..(int)Math.Max(0, cl - total)];
                Write(data);
            }
        }

        void Write(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0) return;
            fs.Write(data);
            total += data.Length;

            int cool = limiter.Charge(data.Length);
            if (cool > 0) opt.Cancel.WaitHandle.WaitOne(cool);   // 单流路径独占，阻塞即可（可被暂停打断）

            long now = Environment.TickCount64;
            if (onProgress is not null && now - lastReport > 100)
            {
                lastReport = now;
                onProgress(new ProgressSnapshot(
                    head?.ContentLength ?? -1, total, meter.Add(total), 1, 1, 0, 0));
            }
        }
    }

    public static string ResolveOutputPath(string url, ProbeResult probe, string? requested, string? originalUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            if (Directory.Exists(requested))
                return Path.Combine(requested, GuessName(url, probe, originalUrl));
            return requested;
        }
        return Path.Combine(Environment.CurrentDirectory, GuessName(url, probe, originalUrl));
    }

    /// <summary>按 Content-Disposition / URL（含查询参数与重定向前原址）推断文件名（界面「下载文件信息」窗口也用它）。</summary>
    public static string GuessName(string url, ProbeResult probe, string? originalUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(probe.ContentDispositionFileName))
            return Sanitize(probe.ContentDispositionFileName!);

        var finalUri = new Uri(url);
        var finalPathName = Path.GetFileName(Uri.UnescapeDataString(finalUri.AbsolutePath));
        if (HasExt(finalPathName)) return Sanitize(finalPathName);

        var finalQueryName = HttpProbe.ExtractFileNameFromQuery(finalUri);
        if (!string.IsNullOrWhiteSpace(finalQueryName)) return Sanitize(finalQueryName);

        if (!string.IsNullOrWhiteSpace(originalUrl) && Uri.TryCreate(originalUrl, UriKind.Absolute, out var origUri))
        {
            var origPathName = Path.GetFileName(Uri.UnescapeDataString(origUri.AbsolutePath));
            if (HasExt(origPathName)) return Sanitize(origPathName);

            var origQueryName = HttpProbe.ExtractFileNameFromQuery(origUri);
            if (!string.IsNullOrWhiteSpace(origQueryName)) return Sanitize(origQueryName);
        }

        var fallback = finalPathName;
        if (string.IsNullOrWhiteSpace(fallback))
            fallback = finalUri.Host.Replace('.', '_') + ".bin";
        return Sanitize(fallback);

        static bool HasExt(string? n)
        {
            if (string.IsNullOrWhiteSpace(n)) return false;
            var ext = Path.GetExtension(n);
            return ext.Length is >= 2 and <= 11 && ext[1..].All(char.IsLetterOrDigit);
        }

        static string Sanitize(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Length == 0 ? "download.bin" : s;
        }
    }
}
