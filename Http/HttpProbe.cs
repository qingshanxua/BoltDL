// BoltDL · HTTP/HTTPS 探测
//
// 对照证据：BoltDL.exe 字符串表里的实际报文字面量
//   "Range: bytes=%I64d-%I64d" / "Range: bytes=%I64d-" / "Range: bytes=0-"
//   "Content-Range:" / "accept-ranges" / "Content-Length: %d"
//   "Connection: Keep-Alive" / "Accept-Encoding: identity"
// 原版自带 libssl/libcrypto（OpenSSL 1.1.1g）处理 TLS，本实现用 SslStream 等价替代。

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using BoltDL.Net;

namespace BoltDL.Http;

public sealed record ProbeResult(
    string FinalUrl,
    int StatusCode,
    long? ContentLength,
    bool AcceptRanges,
    bool IsChunked,
    string? ContentType,
    string? ContentDispositionFileName,
    Dictionary<string, string> Headers);

public static class HttpProbe
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) BoltDL/1.0";

    /// <summary>为 true 时跳过 TLS 证书校验（命令行 --insecure）。默认校验。</summary>
    public static bool Insecure { get; set; }

    /// <summary>探测请求附带的头（UA / Referer / Cookie），由引擎在探测前设置。</summary>
    public sealed record ReqHeaders(string? UserAgent = null, string? Referer = null, string? Cookie = null);

    /// <summary>建流：http 用裸 TCP，https 用 SslStream（默认校验证书，--insecure 时跳过）。</summary>
    public static Stream OpenStream(string host, int port, bool tls, int timeoutMs, out TcpClient tcp)
    {
        tcp = new TcpClient
        {
            ReceiveTimeout = timeoutMs,
            SendTimeout = timeoutMs,
            ReceiveBufferSize = 64 * 1024,
            NoDelay = true,
        };
        // 与反应堆一致：IPv4 优先、IPv6 回退。TcpClient 默认按 DNS 顺序（Windows 上 ::1 在前），
        // 服务只听 IPv4 时每次连接都要白等约 2 秒的 ::1 拒绝。
        var addrs = System.Net.Dns.GetHostAddresses(host)
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToArray();
        tcp.Connect(addrs, port);

        Stream stream = tcp.GetStream();
        if (!tls) return stream;

        var ssl = Insecure
            ? new SslStream(stream, leaveInnerStreamOpen: false,
                userCertificateValidationCallback: static (_, _, _, _) => true)
            : new SslStream(stream, leaveInnerStreamOpen: false);
        ssl.AuthenticateAsClient(host);
        return ssl;
    }

    public static (string host, int port, bool tls) Endpoint(string url)
    {
        var uri = new Uri(url);
        bool tls = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        int port = uri.Port != -1 ? uri.Port : (tls ? 443 : 80);
        return (uri.DnsSafeHost, port, tls);   // DnsSafeHost：IPv6 字面量去掉方括号
    }

    private static bool IsRedirect(int status) => status is 301 or 302 or 303 or 307 or 308;

    /// <summary>
    /// 判断两个 URL 是否属于同一根域（如 wx.mail.qq.com 与 gzc-download.ftn.qq.com 同属 qq.com）。
    /// 跨根域重定向时应剥离原站 Cookie，避免凭据泄露或被第三方 CDN 拒绝。
    /// </summary>
    public static bool SameBaseDomain(string urlA, string urlB)
    {
        if (!Uri.TryCreate(urlA, UriKind.Absolute, out var a) ||
            !Uri.TryCreate(urlB, UriKind.Absolute, out var b))
            return false;

        string ha = a.DnsSafeHost.ToLowerInvariant();
        string hb = b.DnsSafeHost.ToLowerInvariant();
        if (ha == hb) return true;
        if (IPAddress.TryParse(ha, out _) || IPAddress.TryParse(hb, out _)) return false;

        return BaseDomain(ha) == BaseDomain(hb);

        static string BaseDomain(string host)
        {
            var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 2) return host;
            var last = parts[^1];
            var second = parts[^2];
            bool twoLevelTld = last.Length == 2 && second is "com" or "net" or "org" or "gov" or "edu" or "co" or "ac";
            int take = twoLevelTld && parts.Length >= 3 ? 3 : 2;
            return string.Join('.', parts[^take..]);
        }
    }

    /// <summary>
    /// 先 HEAD，再退 Range: bytes=0-0，最后退 GET 读头。与 BoltDL 的探测顺序同构。
    /// 跟随 3xx 重定向（最多 10 跳），返回结果的 FinalUrl 为最终地址。
    /// </summary>
    public static ProbeResult Probe(string url, int timeoutMs = 20_000, ReqHeaders? h = null)
    {
        h ??= new ReqHeaders();
        string current = url;
        for (int hop = 0; hop <= 10; hop++)
        {
            var hopHeaders = hop == 0 || SameBaseDomain(url, current) ? h : h with { Cookie = null };
            var r = ProbeOnce(current, timeoutMs, hopHeaders);
            if (IsRedirect(r.StatusCode) && r.Headers.TryGetValue("location", out var loc) && loc.Length > 0)
            {
                current = new Uri(new Uri(current), loc).ToString();
                continue;
            }
            return r with { FinalUrl = current };
        }
        throw new HttpProbeException($"重定向次数过多: {url}");
    }

    // 探测各级回退都失败时，把最后一个真实原因（证书错误、连接被拒…）带给用户
    [ThreadStatic] private static string? _lastError;
    // 连接层失败（拒绝 / 超时 / 证书）：换请求方式也没用，不再回退
    [ThreadStatic] private static bool _connLevel;

    private static string Unwrap(Exception ex)
    {
        _connLevel = false;
        // 读超时不算：确有服务器对 HEAD 挂住、对 GET 正常
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is System.Security.Authentication.AuthenticationException
                || e is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.HostNotFound
                                         or SocketError.NetworkUnreachable or SocketError.HostUnreachable })
                _connLevel = true;
        while (ex.InnerException is not null) ex = ex.InnerException;
        return ex.Message;
    }

    private static ProbeResult ProbeOnce(string url, int timeoutMs, ReqHeaders h)
    {
        _lastError = null;
        _connLevel = false;
        var head = TryHead(url, timeoutMs, h);
        if (head is null && _connLevel)
            throw new HttpProbeException($"无法探测资源: {url}（{_lastError}）");
        if (head is not null && IsRedirect(head.StatusCode)) return head;
        if (head is not null && head.StatusCode is >= 200 and < 400
            && (head.ContentLength is > 0 || head.AcceptRanges))
            return head;

        var viaRange = TryRange0(url, timeoutMs, h);
        if (viaRange is not null) return viaRange;

        var viaGet = TryGet(url, timeoutMs, h);
        if (viaGet is not null) return viaGet;

        throw new HttpProbeException($"无法探测资源: {url}" + (_lastError is null ? "" : $"（{_lastError}）"));
    }

    private static ProbeResult? TryHead(string url, int timeoutMs, ReqHeaders h)
    {
        try
        {
            var (status, headers, _) = Request(url, "HEAD", null, timeoutMs, h);
            var ar = headers.TryGetValue("accept-ranges", out var v)
                     && v.Contains("bytes", StringComparison.OrdinalIgnoreCase);
            long? len = headers.TryGetValue("content-length", out var cl) && long.TryParse(cl, out var n)
                        ? n : null;
            return new ProbeResult(url, status, len, ar, false,
                headers.GetValueOrDefault("content-type"), ParseFileName(headers), headers);
        }
        catch (Exception ex) { _lastError = Unwrap(ex); return null; }
    }

    private static ProbeResult? TryRange0(string url, int timeoutMs, ReqHeaders h)
    {
        try
        {
            var (status, headers, _) = Request(url, "GET", (0, 0), timeoutMs, h);
            if (IsRedirect(status))
                return new ProbeResult(url, status, null, false, false, null, null, headers);
            if (status is not (206 or 200)) return null;

            long total = -1;
            bool ar = false;
            if (headers.TryGetValue("content-range", out var cr))
            {
                var slash = cr.LastIndexOf('/');
                if (slash > 0 && long.TryParse(cr[(slash + 1)..], out var t)) total = t;
                ar = true;
            }
            if (!ar && headers.TryGetValue("accept-ranges", out var v)
                && v.Contains("bytes", StringComparison.OrdinalIgnoreCase)) ar = true;
            if (total <= 0 && headers.TryGetValue("content-length", out var cl)
                && long.TryParse(cl, out var n)) total = n;

            // 200 = 服务端忽略了 Range；此时 Content-Length 是全长，但不能分段
            if (status == 200) ar = false;
            bool chunked = headers.TryGetValue("transfer-encoding", out var te)
                           && te.Contains("chunked", StringComparison.OrdinalIgnoreCase);

            return new ProbeResult(url, status, total > 0 ? total : null, ar, chunked,
                headers.GetValueOrDefault("content-type"), ParseFileName(headers), headers);
        }
        catch (Exception ex) { _lastError = Unwrap(ex); return null; }
    }

    private static ProbeResult? TryGet(string url, int timeoutMs, ReqHeaders h)
    {
        try
        {
            var (status, headers, _) = Request(url, "GET", null, timeoutMs, h, readOnlyHead: true);
            long? len = headers.TryGetValue("content-length", out var cl) && long.TryParse(cl, out var n)
                        ? n : null;
            bool ar = headers.TryGetValue("accept-ranges", out var v)
                      && v.Contains("bytes", StringComparison.OrdinalIgnoreCase);
            return new ProbeResult(url, status, len, ar,
                headers.TryGetValue("transfer-encoding", out var te)
                && te.Contains("chunked", StringComparison.OrdinalIgnoreCase),
                headers.GetValueOrDefault("content-type"), ParseFileName(headers), headers);
        }
        catch (Exception ex) { _lastError = Unwrap(ex); return null; }
    }

    public static string BuildRequest(Uri uri, string method, (long start, long end)? range,
                                      bool keepAlive, string? userAgent = null,
                                      string? referer = null, string? cookie = null)
    {
        var sb = new StringBuilder(512);
        sb.Append(method).Append(' ').Append(uri.PathAndQuery).Append(" HTTP/1.1\r\n");
        sb.Append("Host: ").Append(uri.Authority).Append("\r\n");   // 非默认端口需带端口（RFC 7230 §5.4）
        sb.Append("User-Agent: ").Append(userAgent ?? DefaultUserAgent).Append("\r\n");
        sb.Append("Accept: */*\r\n");
        // BoltDL 显式要求 identity，避免服务端 gzip 破坏字节偏移
        sb.Append("Accept-Encoding: identity\r\n");
        if (range is { } r)
            sb.Append("Range: bytes=").Append(r.start).Append('-').Append(r.end).Append("\r\n");
        if (referer is not null) sb.Append("Referer: ").Append(referer).Append("\r\n");
        if (cookie is not null) sb.Append("Cookie: ").Append(cookie).Append("\r\n");
        sb.Append("Connection: ").Append(keepAlive ? "Keep-Alive" : "close").Append("\r\n");
        sb.Append("\r\n");
        return sb.ToString();
    }

    private static (int status, Dictionary<string, string> headers, byte[] body) Request(
        string url, string method, (long start, long end)? range, int timeoutMs, ReqHeaders h,
        bool readOnlyHead = false)
    {
        var uri = new Uri(url);
        var (host, port, tls) = Endpoint(url);

        var stream = OpenStream(host, port, tls, timeoutMs, out var tcp);
        using (tcp)
        using (stream)
        {
            var req = Encoding.UTF8.GetBytes(
                BuildRequest(uri, method, range, keepAlive: false, h.UserAgent, h.Referer, h.Cookie));
            stream.Write(req, 0, req.Length);
            stream.Flush();

            var buf = new byte[64 * 1024];
            var ms = new MemoryStream();
            int headEnd = -1;
            var deadline = Environment.TickCount64 + timeoutMs;

            while (Environment.TickCount64 < deadline)
            {
                int n;
                try { n = stream.Read(buf, 0, buf.Length); } catch (IOException) { break; }
                if (n <= 0) break;
                ms.Write(buf, 0, n);

                if (headEnd < 0)
                {
                    var arr = ms.GetBuffer();
                    int len = (int)ms.Length;
                    for (int i = 0; i + 3 < len; i++)
                        if (arr[i] == 13 && arr[i + 1] == 10 && arr[i + 2] == 13 && arr[i + 3] == 10)
                        { headEnd = i + 4; break; }
                }

                if (headEnd > 0 && (readOnlyHead || ms.Length > headEnd + 1)) break;
                if (ms.Length > 512 * 1024) break;
            }

            if (headEnd < 0) throw new HttpProbeException("未收到完整响应头");

            // 使用 Latin1 无损保留响应头原始字节，避免中文 Content-Disposition 被 ASCII 破坏成 '?'
            var headText = Encoding.Latin1.GetString(ms.GetBuffer(), 0, headEnd);
            var parsed = HttpResponseHead.Parse(headText);
            var body = ms.Length > headEnd
                ? ms.GetBuffer()[headEnd..(int)ms.Length]
                : Array.Empty<byte>();

            return (parsed.StatusCode, parsed.Headers, body);
        }
    }

    /// <summary>
    /// 解析 Content-Disposition 文件名：
    /// 支持 RFC 5987 (filename*=charset'lang'percent-encoded)、RFC 2047 (=?charset?B/Q?...?=)、
    /// 百分号编码及裸 UTF-8 / GB18030 字节（国内邮箱如 QQ 邮箱、163 邮箱常见）。
    /// </summary>
    public static string? ParseFileName(Dictionary<string, string> h)
    {
        if (!h.TryGetValue("content-disposition", out var cd) || string.IsNullOrWhiteSpace(cd))
            return null;

        // 1. 优先解析 RFC 5987: filename*=charset'lang'value
        var extVal = ExtractParam(cd, "filename*");
        if (!string.IsNullOrEmpty(extVal))
        {
            var q1 = extVal.IndexOf('\'');
            var q2 = q1 >= 0 ? extVal.IndexOf('\'', q1 + 1) : -1;
            if (q1 > 0 && q2 > q1)
            {
                var charset = extVal[..q1].Trim();
                var encoded = extVal[(q2 + 1)..];
                var decoded = DecodeBytes(PercentDecodeToBytes(encoded), charset);
                var clean = CleanFileName(decoded);
                if (clean is not null) return clean;
            }
        }

        // 2. 回退到标准 filename=
        var val = ExtractParam(cd, "filename");
        if (string.IsNullOrEmpty(val)) return null;

        // 2a. RFC 2047: =?UTF-8?B?...?= / =?GB18030?Q?...?=
        if (val.Contains("=?", StringComparison.Ordinal))
        {
            var rfc2047 = DecodeRfc2047(val);
            var clean = CleanFileName(rfc2047);
            if (clean is not null) return clean;
        }

        // 2b. 原始 8-bit 字节（Latin1 还原 -> 优先严格 UTF-8，否则 GB18030）
        var rawBytes = Encoding.Latin1.GetBytes(val);
        string text;
        if (rawBytes.Any(b => b >= 0x80))
        {
            text = DecodeBytes(rawBytes, null);
        }
        else if (val.Contains('%'))
        {
            text = DecodeBytes(PercentDecodeToBytes(val), null);
        }
        else
        {
            text = val;
        }

        return CleanFileName(text);
    }

    /// <summary>尝试从 URL 查询参数（如 QQ 邮箱的 ?name=xxx.pdf）中提取兜底文件名。</summary>
    public static string? ExtractFileNameFromQuery(Uri uri)
    {
        var query = uri.Query;
        if (string.IsNullOrEmpty(query) || query.Length < 2) return null;
        var span = query.AsSpan(1);
        foreach (var part in span.ToString().Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].Trim().ToLowerInvariant();
            if (key is not ("filename" or "name" or "file" or "attname" or "fn")) continue;

            var rawVal = part[(eq + 1)..].Replace('+', ' ');
            var decoded = DecodeBytes(PercentDecodeToBytes(rawVal), null);
            var clean = CleanFileName(decoded);
            if (clean is null) continue;

            // 要求带合法扩展名，避免把普通接口参数名误当文件名
            var ext = Path.GetExtension(clean);
            if (ext.Length is >= 2 and <= 11 && ext[1..].All(char.IsLetterOrDigit))
                return clean;
        }
        return null;
    }

    private static string? ExtractParam(string cd, string paramName)
    {
        var m = Regex.Match(cd,
            @"(?:^|[;\s])" + Regex.Escape(paramName) + @"\s*=\s*(?:""((?:\\.|[^""])*)""|([^;\r\n]+))",
            RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        if (m.Groups[1].Success)
            return m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();
        return m.Groups[2].Value.Trim();
    }

    private static string DecodeRfc2047(string input)
    {
        // 消除相邻编码词之间的空白
        var collapsed = Regex.Replace(input, @"\?=\s+=\?", "?==?");
        return Regex.Replace(collapsed, @"=\?([^?]+)\?([BQbq])\?([^?]+)\?=", m =>
        {
            var charset = m.Groups[1].Value;
            var enc = char.ToUpperInvariant(m.Groups[2].Value[0]);
            var payload = m.Groups[3].Value;
            try
            {
                byte[] bytes = enc == 'B'
                    ? Convert.FromBase64String(payload)
                    : QuotedPrintableToBytes(payload);
                return DecodeBytes(bytes, charset);
            }
            catch { return m.Value; }
        });
    }

    private static byte[] QuotedPrintableToBytes(string s)
    {
        var list = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '_') { list.Add((byte)' '); }
            else if (s[i] == '=' && i + 2 < s.Length &&
                     byte.TryParse(s.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                list.Add(b);
                i += 2;
            }
            else list.Add((byte)s[i]);
        }
        return list.ToArray();
    }

    private static byte[] PercentDecodeToBytes(string s)
    {
        var list = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length &&
                byte.TryParse(s.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                list.Add(b);
                i += 2;
            }
            else
            {
                list.Add((byte)(s[i] <= 0xFF ? s[i] : '?'));
            }
        }
        return list.ToArray();
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string DecodeBytes(byte[] bytes, string? charset)
    {
        if (bytes.Length == 0) return "";
        var cs = (charset ?? "").Trim().ToLowerInvariant();
        if (cs is "gbk" or "gb2312" or "gb18030" or "cp936")
            return DecodeCodePage(54936, bytes); // GB18030 向下兼容 GBK / GB2312
        if (cs is "utf-8" or "utf8")
            return Encoding.UTF8.GetString(bytes);
        if (cs is "iso-8859-1" or "latin1")
            return Encoding.Latin1.GetString(bytes);

        try { return StrictUtf8.GetString(bytes); }
        catch { return DecodeCodePage(54936, bytes); }
    }

    private static string DecodeCodePage(uint codePage, byte[] bytes)
    {
        int chars = MultiByteToWideChar(codePage, 0, bytes, bytes.Length, null, 0);
        if (chars <= 0) return Encoding.UTF8.GetString(bytes);
        var buf = new char[chars];
        MultiByteToWideChar(codePage, 0, bytes, bytes.Length, buf, chars);
        return new string(buf);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int MultiByteToWideChar(
        uint codePage, uint dwFlags, byte[] lpMultiByteStr, int cbMultiByte,
        char[]? lpWideCharStr, int cchWideChar);

    private static string? CleanFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim().Trim('"');
        // 防目录穿越：如果服务端带了路径，仅保留最后一段文件名
        int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0) name = name[(slash + 1)..];
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}

public sealed class HttpProbeException(string message) : Exception(message);
