// 界面入口：单实例 + 命名管道。
//
// 与原版同构：原版 Native Messaging 宿主 收到浏览器的链接后投递给正在运行的 BoltDL.exe，
// 这里宿主（boltdl-host.exe）通过命名管道 \\.\pipe\BoltDL.Pipe 投递给界面进程。
// 协议：一行 UTF-8 JSON 请求 → 一行 JSON 应答。

using System.Drawing;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using BoltDL.Dl;

namespace BoltDL.Gui;

internal static class Pipe
{
    /// <summary>BOLTDL_INSTANCE 可给管道 / 互斥量加后缀，测试时与日常使用的实例隔离。</summary>
    public static readonly string Suffix =
        Environment.GetEnvironmentVariable("BOLTDL_INSTANCE") is { Length: > 0 } s ? "." + s : "";
    public static readonly string Name = "BoltDL.Pipe" + Suffix;

    /// <summary>向界面发一条请求；界面未运行返回 null。</summary>
    public static string? Send(string json, int connectTimeoutMs = 1500)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", Name, PipeDirection.InOut);
            c.Connect(connectTimeoutMs);
            var w = new StreamWriter(c, new UTF8Encoding(false)) { AutoFlush = true };
            w.WriteLine(json);
            return new StreamReader(c, Encoding.UTF8).ReadLine();
        }
        catch { return null; }
    }
}

internal static class GuiApp
{
    private static readonly string MutexName = @"Local\BoltDL.Gui" + Pipe.Suffix;

    public static int Run(bool background)
    {
        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            // 已经有一个界面在跑：让它把主窗口调到前台，自己退出
            Pipe.Send("{\"action\":\"show\"}");
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var store = new Store();
        store.Load();
        using var ctx = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ctx);
        var mgr = new DownloadManager(store, ctx);
        var main = new MainForm(mgr, background);

        var server = new Thread(() => Serve(main)) { IsBackground = true, Name = "boltdl-pipe" };
        server.Start();

        Application.Run(main);
        store.Save();
        return 0;
    }

    private static void Serve(MainForm main)
    {
        while (true)
        {
            try
            {
                using var s = new NamedPipeServerStream(Pipe.Name, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte);
                s.WaitForConnection();
                var line = new StreamReader(s, Encoding.UTF8).ReadLine() ?? "";
                string reply;
                try
                {
                    reply = main.IsDisposed ? Err("closing") : (string)main.Invoke(() => Handle(main, line));
                }
                catch (Exception ex) { reply = Err(ex.Message); }
                var w = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true };
                w.WriteLine(reply);
                s.WaitForPipeDrain();
            }
            catch (ObjectDisposedException) { return; }
            catch { Thread.Sleep(100); }
        }
    }

    private static string Err(string msg) => JsonSerializer.Serialize(new { ok = false, error = msg });

    private static string Handle(MainForm main, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string action = Str(r, "action") ?? "";
        var mgr = main.Manager;

        switch (action)
        {
            case "show":
                main.ShowMain();
                return "{\"ok\":true}";

            case "add":
            {
                var url = Str(r, "url");
                if (url is null || !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                     url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                    return Err("unsupported url (http/https only)");
                var req = new AddRequest(url)
                {
                    Referer = Str(r, "referer"),
                    Cookie = Str(r, "cookie"),
                    UserAgent = Str(r, "userAgent") ?? Str(r, "user_agent"),
                    FileName = Sanitize(Str(r, "filename")),
                    Dir = Str(r, "dir"),
                    ShowWindow = Bool(r, "showWindow", true),
                    Temp = Bool(r, "temp", false),
                    LimitKBps = r.TryGetProperty("limitKBps", out var l) && l.TryGetInt64(out var lv) ? lv : null,
                    Connections = r.TryGetProperty("connections", out var c) && c.TryGetInt32(out var cv) ? cv : null,
                };
                // 原版默认弹「下载文件信息」让用户确认；confirm=false 时直接开始（自动化 / 测试用）
                if (Bool(r, "confirm", true))
                {
                    main.ShowFileInfo(req);
                    return "{\"ok\":true,\"pending\":true}";
                }
                if (Bool(r, "queued", false))
                {
                    var s = mgr.Store.Settings;
                    string cat = Categories.Classify(req.FileName ?? Fmt.NameFromUrl(req.Url), s);
                    string dir = req.Dir ?? (s.CategoryDirs.TryGetValue(cat, out var cd) ? cd : Categories.DefaultDir(cat));
                    var qIt = new DownloadItem
                    {
                        Url = req.Url, Referer = req.Referer, Cookie = req.Cookie, UserAgent = req.UserAgent,
                        FileName = req.FileName, SaveDir = dir, Category = cat,
                        Status = ItemStatus.Queued, QueueName = Str(r, "queue") ?? T.CatMainQueue,
                        Temp = req.Temp, ShowWindows = req.ShowWindow,
                        Connections = req.Connections ?? s.DefaultConnections,
                    };
                    mgr.Add(qIt);
                    return JsonSerializer.Serialize(new { ok = true, id = qIt.Id, queued = true });
                }
                var it = main.AddDirect(req);
                return JsonSerializer.Serialize(new { ok = true, id = it.Id });
            }

            case "startQueue":
                mgr.StartQueue(Str(r, "queue"));
                return "{\"ok\":true}";

            case "stopQueue":
                mgr.StopQueue(Str(r, "queue"));
                return "{\"ok\":true}";

            case "list":
                return JsonSerializer.Serialize(new
                {
                    ok = true,
                    activeQueues = mgr.ActiveQueues,
                    items = mgr.Items.Select(i => new
                    {
                        id = i.Id, url = i.Url, file = i.FileName, path = i.SavePath,
                        status = i.Status.ToString(), received = i.Received, size = i.Size, error = i.Error,
                        queue = i.QueueName,
                    }),
                    forms = Application.OpenForms.Cast<Form>().Where(f => f.Visible).Select(f => f.Text),
                });

            case "pause":
            case "resume":
            case "remove":
            {
                var it = mgr.Find(Str(r, "id") ?? "");
                if (it is null) return Err("no such id");
                if (action == "pause") mgr.Stop(it);
                else if (action == "resume") main.StartWithWindow(it);
                else mgr.Remove(it, Bool(r, "deleteFile", false));
                return "{\"ok\":true}";
            }

            case "quit":
                main.BeginInvoke(main.ExitApp);
                return "{\"ok\":true}";

            default:
                return Err("unknown action: " + action);
        }
    }

    private static string? Str(JsonElement r, string k) =>
        r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static bool Bool(JsonElement r, string k, bool dflt) =>
        r.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && dflt) : dflt;

    private static string? Sanitize(string? name)
    {
        if (name is null) return null;
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        return name;
    }

    // ───────────── 截图模式（核对布局用）─────────────

    /// <summary>用示例数据把每个窗口渲染成 PNG：boltdl --ui-snapshot &lt;dir&gt;</summary>
    public static int Snapshot(string outDir)
    {
        Directory.CreateDirectory(outDir);
        // 顺带导出程序图标（打包时作为 exe 图标：02-clone/app.ico）
        Icons.SaveAppIco(Path.Combine(outDir, "app.ico"));
        Environment.SetEnvironmentVariable("BOLTDL_DATA", Path.Combine(Path.GetTempPath(), "boltdl-snap-" + Environment.ProcessId));
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var ctx = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ctx);

        var store = new Store();
        var now = DateTime.Now;
        var chunks = Enumerable.Range(0, 8).Select(i =>
        {
            long seg = 52_428_800 / 8, start = i * seg;
            long rec = i < 3 ? seg : (long)(seg * (0.15 + 0.1 * i));
            return new ChunkView(i, start, start + seg - 1, Math.Min(rec, seg), i < 3 ? ChunkState.Done : ChunkState.Active);
        }).ToArray();
        long recv = chunks.Sum(c => c.Received);
        var active = new DownloadItem
        {
            Url = "https://download.example.com/files/ubuntu-24.04-desktop-amd64.iso", FileName = "ubuntu-24.04-desktop-amd64.iso",
            SaveDir = @"C:\Users\user\Downloads\Programs", Category = T.CatPrograms, Size = 52_428_800, Received = recv,
            Status = ItemStatus.Downloading, Rate = 3_456_789, LastTry = now, Resumable = true,
            Snap = new ProgressSnapshot(52_428_800, recv, 3_456_789, 5, 8, 3, 0) { Chunks = chunks, Resumable = true },
        };
        store.Items.AddRange(new[]
        {
            new DownloadItem { Url = "https://example.com/setup.exe", FileName = "setup.exe", SaveDir = @"C:\Users\user\Downloads\Programs",
                Category = T.CatPrograms, Size = 12_582_912, Received = 12_582_912, Status = ItemStatus.Complete, LastTry = now.AddHours(-3), Added = now.AddHours(-3) },
            new DownloadItem { Url = "https://example.com/report.pdf", FileName = "年度报告.pdf", SaveDir = @"C:\Users\user\Downloads\Documents",
                Category = T.CatDocuments, Size = 2_411_724, Received = 2_411_724, Status = ItemStatus.Complete, LastTry = now.AddHours(-2), Added = now.AddHours(-2) },
            new DownloadItem { Url = "https://example.com/music.mp3", FileName = "music.mp3", SaveDir = @"C:\Users\user\Downloads\Music",
                Category = T.CatMusic, Size = 8_912_384, Received = 3_120_000, Status = ItemStatus.Paused, LastTry = now.AddMinutes(-40), Added = now.AddMinutes(-40) },
            active,
            new DownloadItem { Url = "https://example.com/archive.zip", FileName = "archive.zip", SaveDir = @"C:\Users\user\Downloads\Compressed",
                Category = T.CatCompressed, Size = -1, Status = ItemStatus.Queued, Added = now },
        });

        var mgr = new DownloadManager(store, ctx);
        var mainForm = new MainForm(mgr, false);
        var forms = new (string Name, Func<Form> Make)[]
        {
            ("main", () => mainForm),
            ("file-info", () => new FileInfoForm(new AddRequest(active.Url) { FileName = active.FileName }, store.Settings)),
            ("progress", () => new ProgressForm(active, mgr)),
            ("complete", () => new CompleteForm(store.Items[0], store.Settings)),
            ("add-url", () => new AddUrlForm()),
            ("limit-settings", () => new LimitSettingsForm(1024, false)),
            ("confirm-delete", () => new ConfirmDeleteForm(true)),
            ("options", () => new OptionsForm(store.Settings)),
            ("scheduler", () => new SchedulerForm(mgr)),
            ("grabber", () => new GrabberForm(mainForm, mgr)),
        };
        foreach (var (name, make) in forms)
        {
            var f = make();
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(20, 20);
            f.TopMost = false;
            f.Show();
            for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(30); }
            // PrintWindow 按真实窗口合成截图；DrawToBitmap 有子控件 z 序颠倒、画不出进度条等已知缺陷
            using var bmp = new Bitmap(f.Width, f.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                PrintWindow(f.Handle, hdc, 2 /* PW_RENDERFULLCONTENT */);
                g.ReleaseHdc(hdc);
            }
            bmp.Save(Path.Combine(outDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            f.Hide();
        }
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
}
