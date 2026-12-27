// BoltDL · 浏览器 Native Messaging 宿主
//
// 协议：stdin/stdout 上「4 字节小端长度 + UTF-8 JSON」。
// 铁律：本模式绝不能往 stdout 写任何协议外内容，否则扩展立即解析失败。
//
// 下载不在宿主里做：宿主经命名管道把链接交给界面进程（主窗口），
// 界面没运行就先以 --background 拉起（只进托盘），再投递。
// 这与原版 Native Messaging 宿主 → IDMan 的分工一致，下载也不随浏览器生命周期存亡。

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoltDL.Gui;

namespace BoltDL;

public static class NativeHost
{
    private const int MaxMessage = 1024 * 1024;

    public static int Run()
    {
        var stdin = Console.OpenStandardInput();
        var stdout = Console.OpenStandardOutput();

        while (true)
        {
            var lenBytes = ReadExact(stdin, 4);
            if (lenBytes is null) break;                      // 浏览器关闭了管道

            int len = BitConverter.ToInt32(lenBytes, 0);
            if (len <= 0 || len > MaxMessage) break;

            var payload = ReadExact(stdin, len);
            if (payload is null) break;

            string reply;
            try
            {
                reply = Handle(Encoding.UTF8.GetString(payload));
            }
            catch (Exception ex)
            {
                reply = JsonSerializer.Serialize(new { ok = false, error = ex.Message });
            }

            var outBytes = Encoding.UTF8.GetBytes(reply);
            stdout.Write(BitConverter.GetBytes(outBytes.Length), 0, 4);
            stdout.Write(outBytes, 0, outBytes.Length);
            stdout.Flush();
        }
        return 0;
    }

    private static string Handle(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? new JsonObject();
        string action = root["action"]?.GetValue<string>() ?? "ping";

        if (action == "ping")
            return JsonSerializer.Serialize(new { ok = true, product = "boltdl", version = "1.0.0" });

        if (action != "download")
            return JsonSerializer.Serialize(new { ok = false, error = "unknown action: " + action });

        string? url = root["url"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(url))
            return JsonSerializer.Serialize(new { ok = false, error = "missing url" });

        // 引擎只实现了 http/https；这里必须严格收口，否则会给上层一个"已投递"的假成功
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.Serialize(new { ok = false, error = "unsupported scheme (http/https only)" });

        // 原样转给界面（字段：url / referer / cookie / filename / dir / confirm / showWindow / limitKBps / connections / temp）
        root["action"] = "add";
        string request = root.ToJsonString();

        string reply = Pipe.Send(request) ?? (EnsureGui() ? Pipe.Send(request, 3000) : null)
                       ?? JsonSerializer.Serialize(new { ok = false, error = "下载器界面未能启动" });
        return reply;
    }

    /// <summary>以 --background 拉起界面并等待管道就绪（最多 10 秒）。</summary>
    private static bool EnsureGui()
    {
        string? self = Environment.ProcessPath;
        if (self is null) return false;

        // 宿主是 boltdl-host.exe（boltdl.exe 的副本）；界面用同目录的 boltdl.exe
        string gui = Path.Combine(Path.GetDirectoryName(self) ?? ".", "BoltDL.exe");
        var psi = File.Exists(gui)
            ? new ProcessStartInfo(gui)
            : new ProcessStartInfo(self);   // 调试：直接用自身（--native-host 模式下）
        psi.ArgumentList.Add("--background");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        // 不能让界面继承宿主的 stdin/stdout：那是浏览器的协议管道
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        try { Process.Start(psi); } catch { return false; }

        var deadline = Environment.TickCount64 + 10_000;
        while (Environment.TickCount64 < deadline)
        {
            if (Pipe.Send("{\"action\":\"list\"}", 300) is not null) return true;
            Thread.Sleep(200);
        }
        return false;
    }

    private static byte[]? ReadExact(Stream s, int count)
    {
        var buf = new byte[count];
        int got = 0;
        while (got < count)
        {
            int n = s.Read(buf, got, count - got);
            if (n <= 0) return null;
            got += n;
        }
        return buf;
    }
}
