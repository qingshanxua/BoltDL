// BoltDL · 程序入口
//
//   boltdl                 打开下载器界面（主窗口，单实例）
//   boltdl --background    只启动到托盘（浏览器宿主拉起界面时使用）
//   boltdl <url> [选项]    命令行下载：
//   -o, --out <path>        输出文件或目录
//   -c, --connections <n>   分段连接数 (默认 8)
//   -l, --limit <KB/s>      全局限速 (0 = 不限)
//       --no-resume         不续传，重新开始
//       --retries <n>       段级重试次数 (默认 5)
//       --referer <url>
//       --cookie <str>
//       --timeout <ms>          连接/读空闲超时
//       --insecure              跳过 TLS 证书校验
//       --quiet

using BoltDL.Dl;

return Cli.Run(args);

internal static class Cli
{
    public static int Run(string[] args)
    {
        // Native Messaging 宿主模式的判定。
        //
        // 背景：Chrome 的 native messaging 清单没有"参数"字段，浏览器只执行 path
        // 指向的程序本身，不会附加命令行参数。原版为此单独发了 Native Messaging 宿主。
        //
        // 这里采用同样的做法：安装时把 boltdl.exe 复制一份叫 boltdl-host.exe，
        // 清单指向它。程序按「自身文件名」决定进哪个模式，避免任何隐式猜测。
        //
        // 曾经试过「无参数 + stdin 被重定向 → 宿主模式」，已废弃：
        // 那会让 `boltdl.exe > log.txt` 这类正常调用误判为宿主而挂住等输入。
        string selfName = "";
        try
        {
            selfName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
        }
        catch { /* 忽略：取不到就按 CLI 处理 */ }

        bool hostByName = selfName.Equals("boltdl-host", StringComparison.OrdinalIgnoreCase) || selfName.Equals("boltdlhost", StringComparison.OrdinalIgnoreCase);
        bool hostByFlag = args.Length > 0 && args[0] is "--native-host" or "native-host";

        if (hostByName || hostByFlag)
            return BoltDL.NativeHost.Run();

        // 无参数 = 打开界面（与原版双击 BoltDL.exe 一致）；--background = 只进托盘（宿主拉起时用）
        if (args.Length == 0) return RunGui(false);
        if (args[0] is "--background" or "/background") return RunGui(true);
        if (args[0] == "--ui-snapshot" && args.Length > 1) return RunOnSta(() => BoltDL.Gui.GuiApp.Snapshot(args[1]));

        BoltDL.CliConsole.Attach();

        if (args[0] is "-h" or "--help")
        {
            PrintUsage();
            return 0;
        }

        var opt = new DownloadOptions();
        string? url = null;
        string? forcedName = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} 缺少参数");

            switch (a)
            {
                case "-o" or "--out": opt.OutputPath = Next(); break;
                case "-c" or "--connections": opt.Connections = int.Parse(Next()); break;
                case "-l" or "--limit": opt.LimitBytesPerSec = (long)(double.Parse(Next()) * 1024); break;
                case "--no-resume": opt.Resume = false; break;
                case "--retries": opt.MaxRetries = int.Parse(Next()); break;
                case "--referer": opt.Referer = Next(); break;
                case "--cookie": opt.Cookie = Next(); break;
                case "--user-agent": opt.UserAgent = Next(); break;
                case "--timeout": opt.TimeoutMs = int.Parse(Next()); break;
                case "--filename": forcedName = Next(); break;
                case "--hls-max-bw": opt.HlsMaxBandwidth = long.Parse(Next()); break;
                case "--hls-variant": opt.HlsVariantIndex = int.Parse(Next()); break;
                case "--quiet": opt.Quiet = true; break;
                case "--insecure": BoltDL.Http.HttpProbe.Insecure = true; break;
                default:
                    if (a.StartsWith('-')) { Console.Error.WriteLine($"未知选项: {a}"); return 2; }
                    url ??= a;
                    break;
            }
        }

        if (forcedName is { Length: > 0 })
        {
            // 仅当 -o 指向目录时生效（保持与 -o 显式文件名的一致性）
            var dir = opt.OutputPath;
            opt.OutputPath = Path.Combine(
                string.IsNullOrWhiteSpace(dir) ? Environment.CurrentDirectory : dir,
                forcedName);
        }

        if (url is null) { Console.Error.WriteLine("缺少 URL"); return 2; }

        var engine = new DownloadEngine();
        long lastLine = 0;

        try
        {
            var result = engine.Run(url, opt, p =>
            {
                if (opt.Quiet) return;
                long now = Environment.TickCount64;
                bool final = p.Received >= p.Total && p.Total > 0;
                if (!final && now - lastLine < 100) return;
                lastLine = now;
                Render(p);
            });

            if (!opt.Quiet) Console.WriteLine();
            Console.WriteLine($"完成: {result.OutputPath}");
            Console.WriteLine($"  大小 {result.Bytes:N0} B  |  分段 {(result.Segmented ? result.Chunks + " 段" : "单流")}" +
                              $"  |  重试 {result.Retries}  |  耗时 {result.Elapsed.TotalSeconds:F1}s");
            return 0;
        }
        catch (Exception ex)
        {
            if (!opt.Quiet) Console.WriteLine();
            Console.Error.WriteLine($"失败: {ex.Message}");
            return 1;
        }
    }

    private static int RunGui(bool background) => RunOnSta(() => BoltDL.Gui.GuiApp.Run(background));

    /// <summary>WinForms 必须跑在 STA 线程上（顶层语句的主线程默认是 MTA）。</summary>
    private static int RunOnSta(Func<int> body)
    {
        int code = 0;
        var t = new Thread(() => code = body());
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return code;
    }

    private static void Render(ProgressSnapshot p)
    {
        // 总长未知（HLS）时按分片数算百分比
        double pct = p.Total > 0 ? (double)p.Received / p.Total * 100
                   : p.TotalChunks > 1 ? (double)p.DoneChunks / p.TotalChunks * 100 : 0;
        string bar = p.Total > 0 || p.TotalChunks > 1 ? BuildBar(pct, 28) : new string('?', 28);
        Console.Write($"\r{bar} {pct,6:F2}%  " +
                      $"{Human(p.Received)}/{Human(p.Total)}  " +
                      $"{Human((long)p.BytesPerSec)}/s  " +
                      $"连接 {p.ActiveConnections}  段 {p.DoneChunks}/{p.TotalChunks}");
        if (p.Retries > 0) Console.Write($"  重试 {p.Retries}");
        Console.Write("   ");
    }

    private static string BuildBar(double pct, int width)
    {
        int filled = (int)Math.Round(pct / 100.0 * width);
        filled = Math.Clamp(filled, 0, width);
        return "[" + new string('#', filled) + new string('.', width - filled) + "]";
    }

    private static string Human(long bytes)
    {
        if (bytes < 0) return "?";
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:F0} {u[i]}" : $"{v:F2} {u[i]}";
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            boltdl — 分段多连接下载器（BoltDL）

            用法: boltdl                 打开下载器界面
                  boltdl <url> [选项]    命令行下载

              -o, --out <path>        输出文件或目录
              -c, --connections <n>   分段连接数（默认 8）
              -l, --limit <KB/s>      全局限速，0 = 不限
                  --no-resume         忽略已有状态，从头下载
                  --retries <n>       段级重试次数（默认 5）
                  --timeout <ms>      连接/读空闲超时（默认 20000）
                  --filename <name>   指定文件名（-o 为目录或省略时生效）
                  --referer <url>
                  --cookie <str>
                  --user-agent <str>
                  --hls-max-bw <bps>  HLS：可选码率上限
                  --hls-variant <n>   HLS：按码率降序取第 n 个流（0 起）
                  --insecure          跳过 TLS 证书校验（默认校验）
                  --quiet
            """);
    }
}
