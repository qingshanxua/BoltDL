// 下载调度：把界面任务交给现有引擎跑，进度回到 UI 线程。
// 暂停 = 取消引擎（分段状态已落盘），继续 = 重新跑一次（引擎自动续传）。

using BoltDL.Dl;

namespace BoltDL.Gui;

internal sealed class DownloadManager
{
    private readonly SynchronizationContext _ui;
    private readonly HashSet<string> _activeQueues = new(StringComparer.OrdinalIgnoreCase);
    private string _lastScheduleMinute = "";
    public Store Store { get; }

    public event Action<DownloadItem>? Changed;      // 状态 / 进度变化
    public event Action<DownloadItem>? Completed;
    public event Action<DownloadItem>? ListChanged;  // 增删
    public event Action? QueueStateChanged;
    public event Action<QueueDef>? QueueCompleted;

    public DownloadManager(Store store, SynchronizationContext ui)
    {
        Store = store;
        _ui = ui;
    }

    public IEnumerable<DownloadItem> Items => Store.Items;
    public IReadOnlyCollection<string> ActiveQueues => _activeQueues;
    public bool IsAnyQueueRunning => _activeQueues.Count > 0;
    public bool IsQueueRunning(string name) => _activeQueues.Contains(name);

    private long GlobalRate => Store.Settings.GlobalLimitOn ? Store.Settings.GlobalLimitKBps * 1024 : 0;

    /// <summary>全局限速 = 每个文件各自的上限（原版语义），运行中的任务即时生效。</summary>
    public void ApplyGlobalLimit()
    {
        foreach (var it in Store.Items) it.GlobalPart.SetRate(GlobalRate);
    }

    public void Add(DownloadItem it)
    {
        Store.Items.Add(it);
        ListChanged?.Invoke(it);
        Store.Save();
    }

    public void Start(DownloadItem it)
    {
        if (it.Status == ItemStatus.Downloading) return;
        Directory.CreateDirectory(it.SaveDir);

        it.Cts = new CancellationTokenSource();
        it.Status = ItemStatus.Downloading;
        it.Error = null;
        it.LastTry = DateTime.Now;
        it.Rate = 0;
        it.Limiter ??= new SpeedLimiter(0) { Parent = it.GlobalPart };
        it.GlobalPart.SetRate(GlobalRate);
        it.Limiter.SetRate(it.LimitOn ? it.LimitKBps * 1024 : 0);
        Changed?.Invoke(it);

        var token = it.Cts.Token;
        var opt = new DownloadOptions
        {
            // 文件名未定时传目录，交给引擎按响应头推断
            OutputPath = it.FileName is null ? it.SaveDir : it.SavePath,
            Connections = it.Connections > 0 ? it.Connections : Store.Settings.DefaultConnections,
            MaxRetries = it.MaxRetries > 0 ? it.MaxRetries : Store.Settings.DefaultRetries,
            UserAgent = it.UserAgent,
            Referer = it.Referer,
            Cookie = it.Cookie,
            Quiet = true,
            Cancel = token,
            Limiter = it.Limiter,
        };

        Task.Run(() =>
        {
            try
            {
                var r = new DownloadEngine().Run(it.Url, opt, p => Post(() => OnProgress(it, p)));
                Post(() =>
                {
                    it.FileName = Path.GetFileName(r.OutputPath);
                    it.SaveDir = Path.GetDirectoryName(r.OutputPath) ?? it.SaveDir;
                    it.Size = r.Bytes;
                    it.Received = r.Bytes;
                    it.Rate = 0;
                    it.Status = ItemStatus.Complete;
                    it.Cookie = null;   // 下载完成后清理敏感登录态，避免长期明文留存在 downloads.json
                    Changed?.Invoke(it);
                    Completed?.Invoke(it);
                    Store.Save();
                    if (!string.IsNullOrEmpty(it.QueueName) && _activeQueues.Contains(it.QueueName))
                        PumpQueue(it.QueueName);
                });
            }
            catch (OperationCanceledException)
            {
                Post(() =>
                {
                    it.Status = ItemStatus.Paused;
                    it.Rate = 0;
                    Changed?.Invoke(it);
                    Store.Save();
                });
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    // 用户在出错前一刻点了停止：按停止处理
                    it.Status = token.IsCancellationRequested ? ItemStatus.Paused : ItemStatus.Error;
                    it.Error = ex.Message;
                    it.Rate = 0;
                    Changed?.Invoke(it);
                    Store.Save();
                    if (!token.IsCancellationRequested && !string.IsNullOrEmpty(it.QueueName) && _activeQueues.Contains(it.QueueName))
                        PumpQueue(it.QueueName);
                });
            }
        });
    }

    private void OnProgress(DownloadItem it, ProgressSnapshot p)
    {
        if (it.Status != ItemStatus.Downloading) return;
        it.Snap = p;
        if (p.Total > 0) it.Size = p.Total;
        it.Received = p.Received;
        it.Rate = p.BytesPerSec;
        it.Resumable = p.Resumable;
        Changed?.Invoke(it);
    }

    public void Stop(DownloadItem it)
    {
        if (it.Status != ItemStatus.Downloading) return;
        it.Cts?.Cancel();
    }

    public void StopAll()
    {
        _activeQueues.Clear();
        QueueStateChanged?.Invoke();
        foreach (var it in Store.Items) Stop(it);
    }

    // ───────────── 队列与计划任务调度 ─────────────

    public void StartQueue(string? queueName = null)
    {
        var qName = string.IsNullOrWhiteSpace(queueName) ? T.CatMainQueue : queueName;
        _activeQueues.Add(qName);
        QueueStateChanged?.Invoke();
        PumpQueue(qName);
    }

    public void StopQueue(string? queueName = null)
    {
        if (string.IsNullOrWhiteSpace(queueName))
        {
            foreach (var q in _activeQueues.ToList())
                StopQueue(q);
            return;
        }
        _activeQueues.Remove(queueName);
        foreach (var it in Store.Items.Where(i => i.QueueName == queueName && i.Status == ItemStatus.Downloading))
            Stop(it);
        QueueStateChanged?.Invoke();
    }

    public void PumpQueue(string queueName)
    {
        if (!_activeQueues.Contains(queueName)) return;
        var qDef = Store.Settings.Queues.FirstOrDefault(q => q.Name == queueName)
                   ?? new QueueDef { Name = queueName };
        int maxConn = Math.Max(1, qDef.MaxConcurrent);
        int running = Store.Items.Count(i => i.QueueName == queueName && i.Status == ItemStatus.Downloading);
        var candidates = Store.Items
            .Where(i => i.QueueName == queueName && i.Status is ItemStatus.Queued or ItemStatus.Paused)
            .ToList();

        while (running < maxConn && candidates.Count > 0)
        {
            var next = candidates[0];
            candidates.RemoveAt(0);
            next.MaxRetries = qDef.Retries > 0 ? qDef.Retries : Store.Settings.DefaultRetries;
            Start(next);
            running++;
        }

        // 若该队列已无正在下载也无排队中的任务，队列处理完毕
        if (running == 0 && candidates.Count == 0)
        {
            _activeQueues.Remove(queueName);
            QueueStateChanged?.Invoke();
            QueueCompleted?.Invoke(qDef);
        }
    }

    public void CheckSchedules(DateTime now)
    {
        string hhmm = now.ToString("HH:mm");
        if (hhmm == _lastScheduleMinute) return;
        _lastScheduleMinute = hhmm;

        foreach (var q in Store.Settings.Queues)
        {
            if (q.EnableStartTime && q.StartTime == hhmm && !_activeQueues.Contains(q.Name))
                StartQueue(q.Name);
            if (q.EnableStopTime && q.StopTime == hhmm && _activeQueues.Contains(q.Name))
                StopQueue(q.Name);
        }
    }

    /// <summary>
    /// 从列表移除。未完成的残留文件与续传状态总是删掉（与原版一致）；
    /// 已完成的文件仅在用户勾选「同时删除硬盘上相应的文件」时删除。
    /// </summary>
    public void Remove(DownloadItem it, bool deleteCompletedFile = false)
    {
        it.Cts?.Cancel();
        Store.Items.Remove(it);
        bool delete = it.Status != ItemStatus.Complete || deleteCompletedFile;
        if (delete && it.FileName is not null)
        {
            var path = it.SavePath;
            Task.Run(async () =>
            {
                await Task.Delay(800);   // 等引擎释放文件句柄
                try { File.Delete(path); } catch { }
                try { File.Delete(path + ".boltdlstate"); } catch { }
            });
        }
        ListChanged?.Invoke(it);
        Store.Save();
    }

    /// <summary>重新下载：清掉进度与残留，从头开始。</summary>
    public void Redownload(DownloadItem it)
    {
        if (it.Status == ItemStatus.Downloading) return;
        try { File.Delete(it.SavePath + ".boltdlstate"); } catch { }
        it.Received = 0;
        it.Snap = null;
        it.Status = ItemStatus.Paused;
        Start(it);
    }

    public DownloadItem? Find(string id) => Store.Items.FirstOrDefault(i => i.Id == id);

    private void Post(Action a) => _ui.Post(_ => a(), null);
}
