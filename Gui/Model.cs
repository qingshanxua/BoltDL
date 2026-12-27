// 任务模型 + 分类规则 + 持久化 + 显示格式。

using System.Text.Json;
using System.Text.Json.Serialization;
using BoltDL.Dl;

namespace BoltDL.Gui;

public enum ItemStatus { Queued, Downloading, Paused, Complete, Error }

public sealed class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Url { get; set; } = "";
    public string? Referer { get; set; }
    public string? Cookie { get; set; }
    public string? UserAgent { get; set; }
    /// <summary>文件名；为空表示交给引擎按响应头推断（完成后回填）。</summary>
    public string? FileName { get; set; }
    public string SaveDir { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = T.CatGeneral;
    public long Size { get; set; } = -1;
    public long Received { get; set; }
    public ItemStatus Status { get; set; }
    public string? Error { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
    public DateTime? LastTry { get; set; }
    public bool Resumable { get; set; }
    public int Connections { get; set; } = 8;
    public int MaxRetries { get; set; } = 5;
    public bool LimitOn { get; set; }
    public long LimitKBps { get; set; } = 256;
    /// <summary>所属队列名称（默认为「主下载队列」，空字符串表示不加入任何队列）。</summary>
    public string QueueName { get; set; } = T.CatMainQueue;

    // ── 运行期（不落盘）──
    [JsonIgnore] public double Rate { get; set; }
    [JsonIgnore] public ProgressSnapshot? Snap { get; set; }
    [JsonIgnore] public CancellationTokenSource? Cts { get; set; }
    [JsonIgnore] public SpeedLimiter? Limiter { get; set; }
    /// <summary>全局「单文件最大速度」在本任务上的那一份（每个任务一份，互不分摊）。</summary>
    [JsonIgnore] public SpeedLimiter GlobalPart { get; } = new(0);
    /// <summary>测试 / 临时任务：不写入任务列表文件。</summary>
    [JsonIgnore] public bool Temp { get; set; }
    /// <summary>是否弹下载进度 / 完成窗口（浏览器投递可关闭）。</summary>
    [JsonIgnore] public bool ShowWindows { get; set; } = true;
    /// <summary>「下载完成选项」页：完成后退出程序。</summary>
    [JsonIgnore] public bool ExitWhenDone { get; set; }

    [JsonIgnore] public string DisplayName => FileName ?? Fmt.NameFromUrl(Url);
    [JsonIgnore] public string SavePath => Path.Combine(SaveDir, DisplayName);
    [JsonIgnore] public bool IsHls => HlsPlaylist.LooksLikeHls(Url, null);

    [JsonIgnore]
    public double Percent =>
        Status == ItemStatus.Complete ? 100
        : Size > 0 ? Math.Min(100, Received * 100.0 / Size)
        : Snap is { Total: <= 0, TotalChunks: > 1 } s ? s.DoneChunks * 100.0 / s.TotalChunks
        : 0;
}

/// <summary>原版默认分类与扩展名规则（Options → File types 的出厂值）。</summary>
internal static class Categories
{
    public static readonly (string Name, string Folder, string[] Ext)[] All =
    {
        (T.CatCompressed, "Compressed", new[] { "zip", "rar", "arj", "gz", "sit", "sitx", "sea", "ace", "bz2", "7z", "xz", "tar" }),
        (T.CatDocuments, "Documents", new[] { "doc", "docx", "pdf", "ppt", "pptx", "pps", "xls", "xlsx", "txt", "epub" }),
        (T.CatMusic, "Music", new[] { "mp3", "wav", "wma", "mpa", "ram", "ra", "aac", "aif", "m4a", "flac", "ogg", "opus" }),
        (T.CatPrograms, "Programs", new[] { "exe", "msi", "apk", "dmg", "pkg" }),
        (T.CatVideo, "Video", new[] { "avi", "mpg", "mpe", "mpeg", "asf", "wmv", "mov", "qt", "rm", "mp4", "flv", "m4v", "webm", "ogv", "mkv", "ts", "m3u8" }),
    };

    public static readonly string[] Names = new[] { T.CatGeneral }.Concat(All.Select(a => a.Name)).ToArray();

    public static string Classify(string fileName, Settings? settings = null)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) return T.CatGeneral;
        if (settings?.CategoryExts is { Count: > 0 } map)
        {
            foreach (var kv in map)
            {
                var arr = kv.Value.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                if (arr.Any(x => x.TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase)))
                    return kv.Key;
            }
        }
        if (ext.StartsWith('r') && ext.Length == 3 && char.IsDigit(ext[1]) && char.IsDigit(ext[2])) return T.CatCompressed;
        foreach (var (name, _, exts) in All)
            if (exts.Contains(ext)) return name;
        return T.CatGeneral;
    }

    public static string DefaultExts(string category)
    {
        foreach (var (name, _, exts) in All)
            if (name == category) return string.Join(" ", exts.Select(e => e.ToUpperInvariant()));
        return "";
    }

    /// <summary>原版默认保存目录：常规 → 下载文件夹；其余 → 下载文件夹\{英文分类名}。</summary>
    public static string DefaultDir(string category)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        foreach (var (name, folder, _) in All)
            if (name == category) return Path.Combine(root, folder);
        return root;
    }
}

public sealed class QueueDef
{
    public string Name { get; set; } = T.CatMainQueue;
    public int MaxConcurrent { get; set; } = 4;
    public bool StartOnStartup { get; set; }
    public bool EnableStartTime { get; set; }
    public string StartTime { get; set; } = "00:00";
    public bool EnableStopTime { get; set; }
    public string StopTime { get; set; } = "08:00";
    public int Retries { get; set; } = 5;
    public bool OpenFileWhenDone { get; set; }
    public string OpenFilePath { get; set; } = "";
    public bool ExitWhenDone { get; set; }
}

public sealed class SiteLogin
{
    public string Server { get; set; } = "";
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
}

internal sealed class Settings
{
    public bool ShowCompleteDialog { get; set; } = true;
    /// <summary>全局限速：原版语义为「单个文件的最大下载速度」（IDD 337 / 1708）。</summary>
    public bool GlobalLimitOn { get; set; }
    public long GlobalLimitKBps { get; set; } = 1024;
    public bool LimitOnStartup { get; set; }
    public bool ConfirmDelete { get; set; } = true;
    public bool HideCategories { get; set; }
    public bool LaunchOnStartup { get; set; }
    public bool MonitorClipboard { get; set; }
    public int DefaultConnections { get; set; } = 8;
    public int DefaultRetries { get; set; } = 5;
    public string TempDir { get; set; } = Path.Combine(Path.GetTempPath(), "BoltDL");
    /// <summary>0=不使用代理, 1=使用系统设置, 2=手动配置代理。</summary>
    public int ProxyMode { get; set; } = 1;
    public string ProxyAddress { get; set; } = "";
    public int ProxyPort { get; set; } = 8080;
    public string ProxyUser { get; set; } = "";
    public string ProxyPassword { get; set; } = "";
    public Dictionary<string, string> CategoryDirs { get; set; } = new();
    public Dictionary<string, string> CategoryExts { get; set; } = new();
    public List<QueueDef> Queues { get; set; } = new();
    public List<SiteLogin> SiteLogins { get; set; } = new();

    public void EnsureDefaults()
    {
        if (Queues.Count == 0 || !Queues.Any(q => q.Name == T.CatMainQueue))
            Queues.Insert(0, new QueueDef { Name = T.CatMainQueue, MaxConcurrent = 4, Retries = DefaultRetries });
        foreach (var (name, _, _) in Categories.All)
        {
            if (!CategoryExts.ContainsKey(name))
                CategoryExts[name] = Categories.DefaultExts(name);
        }
    }
}

internal sealed class Store
{
    private static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };

    public static string DataDir
    {
        get
        {
            var d = Environment.GetEnvironmentVariable("BOLTDL_DATA");
            if (string.IsNullOrWhiteSpace(d))
                d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoltDL");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public List<DownloadItem> Items { get; } = new();
    public Settings Settings { get; private set; } = new();

    public void Load()
    {
        try
        {
            var f = Path.Combine(DataDir, "downloads.json");
            if (File.Exists(f))
                Items.AddRange(JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(f), Opt) ?? new());
            var s = Path.Combine(DataDir, "settings.json");
            if (File.Exists(s))
                Settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(s), Opt) ?? new();
        }
        catch { /* 列表损坏不影响启动 */ }

        Settings.EnsureDefaults();

        // 上次异常退出时还在下载的，一律视为已停止
        foreach (var it in Items)
        {
            if (it.Status == ItemStatus.Downloading) it.Status = ItemStatus.Paused;
            if (string.IsNullOrEmpty(it.QueueName)) it.QueueName = T.CatMainQueue;
        }

        // 原版选项「BoltDL 启动时自动启用限速功能」
        if (!Settings.LimitOnStartup) Settings.GlobalLimitOn = false;
    }

    public void Save()
    {
        try
        {
            WriteAtomic(Path.Combine(DataDir, "downloads.json"),
                JsonSerializer.Serialize(Items.Where(i => !i.Temp).ToList(), Opt));
            WriteAtomic(Path.Combine(DataDir, "settings.json"), JsonSerializer.Serialize(Settings, Opt));
        }
        catch { }
    }

    private static void WriteAtomic(string path, string text)
    {
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

internal static class Fmt
{
    public static string Size(long b)
    {
        if (b < 0) return "";
        if (b < 1024) return $"{b} Bytes";
        if (b < 1024 * 1024) return $"{b / 1024.0:F2} KB";
        if (b < 1024L * 1024 * 1024) return $"{b / 1048576.0:F2} MB";
        return $"{b / 1073741824.0:F2} GB";
    }

    public static string Rate(double bps) => bps <= 0 ? "" : Size((long)bps) + "/秒";

    public static string TimeLeft(long remaining, double bps)
    {
        if (bps <= 1 || remaining <= 0) return "";
        long s = (long)(remaining / bps);
        if (s < 60) return $"{s} 秒";
        if (s < 3600) return $"{s / 60} 分 {s % 60} 秒";
        if (s < 86400) return $"{s / 3600} 小时 {s % 3600 / 60} 分";
        return $"{s / 86400} 天 {s % 86400 / 3600} 小时";
    }

    public static string NameFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var n = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            var ext = string.IsNullOrWhiteSpace(n) ? "" : Path.GetExtension(n);
            bool hasExt = ext.Length is >= 2 and <= 11 && ext[1..].All(char.IsLetterOrDigit);
            if (!hasExt)
            {
                var qName = BoltDL.Http.HttpProbe.ExtractFileNameFromQuery(uri);
                if (!string.IsNullOrWhiteSpace(qName)) return qName;
            }
            return string.IsNullOrWhiteSpace(n) ? uri.Host : n;
        }
        catch { return "download"; }
    }

    public static string Status(DownloadItem it) => it.Status switch
    {
        ItemStatus.Complete => T.StComplete,
        ItemStatus.Error => T.StError,
        ItemStatus.Queued => T.StQueued,
        _ when it.Size > 0 || it.Snap is { TotalChunks: > 1 } => $"{it.Percent:F2}%",
        ItemStatus.Downloading => it.Received > 0 ? T.PReceiving : T.PConnecting,
        _ => T.StStopped,
    };
}
