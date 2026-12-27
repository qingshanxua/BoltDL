// BoltDL · 网络反应堆
//
// 对照证据：BoltDL.exe 的 WS2_32 延迟导入表（全部按序号导入）反解为
//   socket / bind / connect / select / __WSAFDIsSet / ioctlsocket / send / recv
//   / closesocket / WSAGetLastError / WSAStartup
// 其中 select + __WSAFDIsSet + ioctlsocket 且无 WSAAsyncSelect / WSASocket /
// WSASend / WSARecv，说明原版是「单线程 select 轮询 + 非阻塞套接字」的反应堆，
// 而不是完成端口或重叠 I/O。本文件按同一模型实现：一个 select 循环驱动全部连接。
// 对应原版符号：Connection::SelectForRead / ProcessRecv / ReceiveData / CheckConnect。

using System.Net;
using System.Net.Sockets;

namespace BoltDL.Net;

public enum ConnState
{
    Resolving,
    Connecting,
    Sending,
    RecvHeader,
    RecvBody,
    Done,
    Failed,
}

/// <summary>一条非阻塞连接的状态机。由 <see cref="Reactor"/> 的 select 循环驱动。</summary>
public sealed class Connection
{
    public const int HeaderLimit = 64 * 1024;

    public int Id { get; }
    public Socket? Socket { get; private set; }
    public ConnState State { get; private set; } = ConnState.Resolving;

    /// <summary>每轮反应堆内单连接最多处理的字节数，防止独占轮转。</summary>
    public int RecvBudgetPerRound { get; set; } = 256 * 1024;

    /// <summary>SO_RCVBUF。限速时应调小以形成 TCP 背压，不限速时可放大提高吞吐。</summary>
    public int ReceiveBufferSize { get; set; } = 256 * 1024;

    public string? Failure { get; private set; }
    public long BodyBytes { get; private set; }

    private readonly byte[] _rx = new byte[64 * 1024];
    private byte[] _tx = Array.Empty<byte>();
    private int _txOffset;

    private readonly MemoryStream _header = new();
    private int _headerScan;

    // 回调
    private readonly Action<Connection, HttpResponseHead> _onHead;
    private readonly BodySink _bodySink;
    private readonly Action<Connection> _onComplete;
    private readonly Action<Connection, string> _onError;

    public Connection(
        int id,
        Action<Connection, HttpResponseHead> onHead,
        BodySink onBody,
        Action<Connection> onComplete,
        Action<Connection, string> onError)
    {
        Id = id;
        _onHead = onHead;
        _onComplete = onComplete;
        _onError = onError;
        _bodySink = onBody;
    }

    private IPAddress[] _addresses = Array.Empty<IPAddress>();
    private int _addrIndex;
    private int _port;
    private int _timeoutMs;
    private long _lastActivity;

    /// <summary>发起连接（阻塞极短的 DNS + 非阻塞 connect）。</summary>
    public void Begin(string host, int port, string requestText, int timeoutMs)
    {
        try
        {
            // IPv4 优先（与多数下载器一致），IPv6 作为回退；connect 失败时依次尝试下一个地址
            _addresses = Dns.GetHostAddresses(host)
                .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .ToArray();
            if (_addresses.Length == 0)
            {
                Fail($"DNS 未解析出地址: {host}");
                return;
            }

            _port = port;
            _timeoutMs = timeoutMs;
            _tx = System.Text.Encoding.UTF8.GetBytes(requestText);
            _addrIndex = 0;
            StartConnect();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private void StartConnect()
    {
        CloseSocket();
        var addr = _addresses[_addrIndex];
        var s = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        s.Blocking = false;

        // 接收缓冲按调用方设定：限速时小（形成背压），不限速时大（提高吞吐）
        s.ReceiveBufferSize = ReceiveBufferSize;
        s.SendBufferSize = 16 * 1024;

        Socket = s;
        _txOffset = 0;
        _lastActivity = Environment.TickCount64;

        try
        {
            s.Connect(addr, _port);
            State = ConnState.Sending;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.WouldBlock
                                      || ex.SocketErrorCode == SocketError.InProgress)
        {
            // 非阻塞 connect 进行中，等可写（成功）或进错误集（失败）
            State = ConnState.Connecting;
        }
    }

    /// <summary>connect 失败：还有备选地址就换下一个，否则判失败。</summary>
    private void ConnectFailed(string why)
    {
        if (_addrIndex + 1 < _addresses.Length)
        {
            _addrIndex++;
            try { StartConnect(); return; }
            catch (Exception ex) { why = ex.Message; }
        }
        Fail($"connect 失败: {why}");
    }

    /// <summary>select 错误集命中。Windows 上非阻塞 connect 失败只会出现在这里。</summary>
    internal void OnError()
    {
        if (Socket is null) return;
        if (State == ConnState.Connecting)
        {
            var err = (SocketError)(int)Socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error)!;
            ConnectFailed(err.ToString());
            return;
        }
        // 已连接后的异常：触发一次 recv 取得真实错误/EOF
        _deferUntil = 0;
        OnReadable();
    }

    /// <summary>空闲超时检查：连接/收发在 timeout 内毫无进展即判失败。限速冷却期不计入。</summary>
    internal void CheckTimeout(long now)
    {
        if (_timeoutMs <= 0 || State is ConnState.Done or ConnState.Failed or ConnState.Resolving) return;
        long since = Math.Max(_lastActivity, _deferUntil);
        if (now - since <= _timeoutMs) return;

        if (State == ConnState.Connecting) ConnectFailed("超时");
        else Fail($"{_timeoutMs} ms 内无数据，判定超时");
    }

    internal void OnWritable()
    {
        if (Socket is null) return;

        if (State == ConnState.Connecting)
        {
            var err = (SocketError)(int)Socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error)!;
            if (err != SocketError.Success) { ConnectFailed(err.ToString()); return; }
            State = ConnState.Sending;
            _lastActivity = Environment.TickCount64;
        }

        if (State == ConnState.Sending)
        {
            try
            {
                int n = Socket.Send(_tx, _txOffset, _tx.Length - _txOffset, SocketFlags.None);
                _txOffset += n;
                if (n > 0) _lastActivity = Environment.TickCount64;
                if (_txOffset >= _tx.Length)
                {
                    _tx = Array.Empty<byte>();
                    _txOffset = 0;
                    State = ConnState.RecvHeader;
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.WouldBlock) { }
            catch (Exception ex) { Fail($"send 失败: {ex.Message}"); }
        }
    }

    internal void OnReadable()
    {
        if (Socket is null) return;

        // 每轮给一个字节预算而不是只做一次 recv：
        //   * 不限速时能吃满带宽（单次 recv 的 syscall 开销会明显拖低吞吐）
        //   * 限速时 sink 会触发 Defer，WantsRead 立刻变 false，循环自然退出，
        //     公平性依然保持
        int budget = RecvBudgetPerRound;

        while (budget > 0 && WantsRead && Socket is not null)
        {
            int n;
            try { n = Socket.Receive(_rx, 0, _rx.Length, SocketFlags.None); }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.WouldBlock) { return; }
            catch (Exception ex) { Fail($"recv 失败: {ex.Message}"); return; }

            if (n == 0) { Complete(); return; }
            budget -= n;
            _lastActivity = Environment.TickCount64;

            if (State == ConnState.RecvHeader)
            {
                _header.Write(_rx, 0, n);

                // 找 \r\n\r\n（跨包边界继续扫描，不重复扫）
                var buf = _header.GetBuffer();
                int len = (int)_header.Length;
                int found = -1;
                for (int i = _headerScan; i + 3 < len; i++)
                {
                    if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10)
                    { found = i + 4; break; }
                }

                if (found < 0)
                {
                    _headerScan = Math.Max(0, len - 3);
                    if (len > HeaderLimit) { Fail("响应头超长"); return; }
                    continue;
                }

                var headText = System.Text.Encoding.ASCII.GetString(buf, 0, found);
                HttpResponseHead head;
                try { head = HttpResponseHead.Parse(headText); }
                catch (Exception ex) { Fail($"响应头解析失败: {ex.Message}"); return; }

                State = ConnState.RecvBody;
                BodyBytes = 0;
                _onHead(this, head);
                if (State != ConnState.RecvBody) return;   // 回调里已中止（状态码/区间不符）

                int rest = len - found;
                if (rest > 0)
                {
                    BodyBytes += rest;
                    _bodySink(this, new ReadOnlySpan<byte>(buf, found, rest));  // 必须完整落盘
                }

                _header.SetLength(0);
                _headerScan = 0;
                continue;
            }

            if (State == ConnState.RecvBody)
            {
                BodyBytes += n;
                _bodySink(this, new ReadOnlySpan<byte>(_rx, 0, n));
            }
        }
    }

    /// <summary>限速冷却：在此之前不参与 select 的可读集，已收数据不受影响。</summary>
    public void Defer(int milliseconds)
    {
        if (milliseconds <= 0) return;
        long until = Environment.TickCount64 + milliseconds;
        if (until > _deferUntil) _deferUntil = until;
    }

    private long _deferUntil;

    internal bool WantsRead =>
        State is ConnState.RecvHeader or ConnState.RecvBody
        && Environment.TickCount64 >= _deferUntil;

    private void Complete()
    {
        if (State is ConnState.Done or ConnState.Failed) return;
        State = ConnState.Done;
        CloseSocket();
        _onComplete(this);
    }

    private void Fail(string why)
    {
        if (State is ConnState.Done or ConnState.Failed) return;
        State = ConnState.Failed;
        Failure = why;
        CloseSocket();
        _onError(this, why);
    }

    private void CloseSocket()
    {
        try { Socket?.Close(); } catch { }
        Socket = null;
    }

    /// <summary>主动取消（引擎收尾时用），不触发错误回调。</summary>
    public void Cancel()
    {
        State = ConnState.Failed;
        Failure = "cancelled";
        CloseSocket();
    }

    /// <summary>由回调主动判失败（会触发错误回调）。</summary>
    public void Abort(string why) => Fail(why);

    /// <summary>由回调主动判完成（例如本段字节已收满，不必等服务端关连接）。</summary>
    public void Finish() => Complete();
}

public delegate bool BodySink(Connection conn, ReadOnlySpan<byte> data);

public sealed class HttpResponseHead
{
    public int StatusCode { get; init; }
    public string Reason { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Chunked { get; init; }

    public string? Get(string k) => Headers.TryGetValue(k, out var v) ? v : null;

    public long? ContentLength
    {
        get
        {
            var v = Get("content-length");
            return v is not null && long.TryParse(v, out var n) ? n : null;
        }
    }

    public (long start, long end, long total)? ContentRange
    {
        get
        {
            var v = Get("content-range");
            if (v is null) return null;
            // bytes 100-199/12345
            var p = v.IndexOf(' ');
            if (p < 0) return null;
            var rest = v[(p + 1)..];
            var slash = rest.IndexOf('/');
            if (slash < 0) return null;
            var range = rest[..slash];
            var totalText = rest[(slash + 1)..];
            var dash = range.IndexOf('-');
            if (dash < 0) return null;
            if (!long.TryParse(range[..dash], out var s)) return null;
            if (!long.TryParse(range[(dash + 1)..], out var e)) return null;
            long t = totalText == "*" ? -1 : (long.TryParse(totalText, out var tt) ? tt : -1);
            return (s, e, t);
        }
    }

    public static HttpResponseHead Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var status = lines[0];
        var parts = status.Split(' ', 3);
        if (parts.Length < 2 || !parts[0].StartsWith("HTTP/"))
            throw new FormatException($"非法状态行: {status}");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;
            var c = line.IndexOf(':');
            if (c <= 0) continue;
            var k = line[..c].Trim();
            var v = line[(c + 1)..].Trim();
            // 重复头按 RFC 7230 语义：content-length 取首个，其余可拼接；此处保留首个即可满足下载场景
            headers.TryAdd(k, v);
        }

        return new HttpResponseHead
        {
            StatusCode = int.Parse(parts[1]),
            Reason = parts.Length > 2 ? parts[2] : "",
            Headers = headers,
            Chunked = headers.TryGetValue("transfer-encoding", out var te)
                      && te.Contains("chunked", StringComparison.OrdinalIgnoreCase),
        };
    }
}
