// 主窗口：对应原版 IDD 102（532×209 DLU）+ 菜单资源 129 + 运行时创建的大图标工具栏。
//
// 资源表（标准 DLU 布局坐标）：
//   Button(组框) 1280 (  4,  1   95x207)   分类区外框
//   Button(组框) 1279 (  4,  1   95x16 )   分类区标题框
//   Static       1281 (  8,  7   49x8  )   "分类"
//   Button       1278 ( 87,  8    9x8  )   "x" 关闭分类区
//   SysTreeView32 1276 (  5, 16   92x189)
//   SysListView32 1002 (102,  5  425x203)

using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace BoltDL.Gui;

internal sealed class MainForm : Form
{
    private readonly DownloadManager _mgr;
    private readonly Dlu _d = Dlu.Default;
    private readonly bool _startHidden;

    private readonly Panel _body = new();
    private readonly GroupBox _catFrame = new();
    private readonly GroupBox _catHeader = new();
    private readonly Label _catLabel = new();
    private readonly Button _catClose = new();
    private readonly TreeView _tree = new();
    private readonly ListView _list = new();
    private readonly ImageList _smallIcons = new();
    private readonly ImageList _treeIcons = new();
    private readonly NotifyIcon _tray = new();
    private readonly Dictionary<string, ProgressForm> _progress = new();
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 2000 };
    private ToolStripMenuItem _miHideCats = null!;
    private ToolStripMenuItem _miLimitOn = null!, _miLimitOff = null!;
    private ToolStripButton _tbStartQueue = null!, _tbStopQueue = null!;
    private TreeNode _queuesNode = null!;
    private Comparison<DownloadItem> _sort = (a, b) => a.Added.CompareTo(b.Added);
    private string _lastFindKeyword = "";
    private string _lastClipUrl = "";
    private bool _exiting;

    public DownloadManager Manager => _mgr;

    public MainForm(DownloadManager mgr, bool startHidden)
    {
        _mgr = mgr;
        _startHidden = startHidden;

        Text = T.AppTitle;
        Icon = Icons.App;
        Font = Dlu.DialogFont;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;

        var menu = BuildMenu();
        var toolbar = BuildToolbar();

        _body.Dock = DockStyle.Fill;
        _body.Resize += (_, _) => LayoutBody();
        BuildCategories();
        BuildList();

        Controls.Add(_body);
        Controls.Add(toolbar);
        Controls.Add(menu);
        MainMenuStrip = menu;

        // 客户区 = 对话框模板 532×209 DLU + 工具栏 + 菜单
        ClientSize = new Size(_d.X(532), _d.Y(209) + toolbar.PreferredSize.Height + menu.PreferredSize.Height);
        MinimumSize = new Size(_d.X(300), _d.Y(140));

        BuildTray();

        _mgr.Changed += OnItemChanged;
        _mgr.ListChanged += _ => RefreshList();
        _mgr.Completed += OnCompleted;
        _mgr.QueueStateChanged += UpdateQueueButtons;
        _mgr.QueueCompleted += OnQueueCompleted;
        _saveTimer.Tick += (_, _) => OnTimerTick();
        _saveTimer.Start();

        ApplyHideCategories(_mgr.Store.Settings.HideCategories);
        UpdateQueueButtons();
        RefreshList();

        Shown += (_, _) =>
        {
            foreach (var q in _mgr.Store.Settings.Queues.Where(q => q.StartOnStartup))
                _mgr.StartQueue(q.Name);
        };
    }

    protected override void SetVisibleCore(bool value)
    {
        // 浏览器拉起时（--background）只进托盘，不弹主窗口——与原版被浏览器启动时一致
        if (_startHidden && !IsHandleCreated) { CreateHandle(); value = false; }
        base.SetVisibleCore(value);
    }

    // ───────────── 菜单（资源 129）─────────────

    private MenuStrip BuildMenu()
    {
        var m = new MenuStrip { Font = SystemFonts.MenuFont };

        ToolStripMenuItem Item(string text, Action? onClick = null, Keys keys = Keys.None)
        {
            var it = new ToolStripMenuItem(text) { ShortcutKeys = keys, Enabled = onClick is not null };
            if (onClick is not null) it.Click += (_, _) => onClick();
            return it;
        }

        var tasks = new ToolStripMenuItem(T.MTasks);
        tasks.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item(T.MiAddNew, AddNew),
            Item(T.MiAddBatch, AddBatch),
            Item(T.MiAddBatchClip, AddBatchFromClipboard),
            Item(T.MiGrabber, OpenGrabber),
            new ToolStripSeparator(),
            Sub(T.MiExport, Item(T.MiExportEf2, ExportTasks), Item(T.MiExportTxt, ExportTasks)),
            Sub(T.MiImport, Item(T.MiImportEf2, ImportTasks), Item(T.MiImportTxt, ImportTasks)),
            new ToolStripSeparator(),
            Item(T.MiExit, ExitApp),
        });

        var file = new ToolStripMenuItem(T.MFile);
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item(T.MiStopDownload, () => ForSelected(_mgr.Stop)),
            Item(T.MiRemove, DeleteSelected),
            Item(T.MiDownloadNow, () => ForSelected(StartWithWindow)),
            Item(T.MiRedownload, () => ForSelected(_mgr.Redownload)),
        });

        _miLimitOn = Item(T.MiTurnOn, () => SetGlobalLimit(true));
        _miLimitOff = Item(T.MiTurnOff, () => SetGlobalLimit(false));
        var miStartQ = Sub(T.MiStartQueue, Item(T.CatMainQueue, () => _mgr.StartQueue(T.CatMainQueue)));
        var miStopQ = Sub(T.MiStopQueue, Item(T.CatMainQueue, () => _mgr.StopQueue(T.CatMainQueue)));
        var downloads = new ToolStripMenuItem(T.MDownloads);
        downloads.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item(T.MiPauseAll, _mgr.StopAll), Item(T.MiStopAll, _mgr.StopAll), new ToolStripSeparator(),
            Item(T.MiDeleteAllCompleted, DeleteAllCompleted), new ToolStripSeparator(),
            Item(T.MiFind, FindFile, Keys.Control | Keys.F),
            Item(T.MiFindNext, FindNextFile, Keys.F3),
            new ToolStripSeparator(),
            Item(T.MiScheduler, () => OpenScheduler()),
            miStartQ,
            miStopQ,
            new ToolStripSeparator(),
            Sub(T.MiSpeedLimiter, _miLimitOn, _miLimitOff, new ToolStripSeparator(), Item(T.MiSettings, GlobalLimitSettings)),
            new ToolStripSeparator(),
            Item(T.MiOptions, OpenOptions),
        });
        downloads.DropDownOpening += (_, _) =>
        {
            _miLimitOn.Checked = _mgr.Store.Settings.GlobalLimitOn;
            _miLimitOff.Checked = !_mgr.Store.Settings.GlobalLimitOn;

            miStartQ.DropDownItems.Clear();
            miStopQ.DropDownItems.Clear();
            foreach (var q in _mgr.Store.Settings.Queues)
            {
                string qn = q.Name;
                miStartQ.DropDownItems.Add(Item($"开始 {qn}", () => _mgr.StartQueue(qn)));
                miStopQ.DropDownItems.Add(Item($"停止 {qn}", () => _mgr.StopQueue(qn)));
            }
        };

        _miHideCats = Item(T.MiHideCategories, () => ApplyHideCategories(!_mgr.Store.Settings.HideCategories));
        var view = new ToolStripMenuItem(T.MView);
        view.DropDownItems.AddRange(new ToolStripItem[]
        {
            _miHideCats,
            Sub(T.MiArrange,
                Item(T.MiByOrder, () => SortBy((a, b) => a.Added.CompareTo(b.Added))),
                Item(T.MiByName, () => SortBy((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase))),
                Item(T.MiBySize, () => SortBy((a, b) => a.Size.CompareTo(b.Size))),
                Item(T.MiByStatus, () => SortBy((a, b) => a.Status.CompareTo(b.Status))),
                Item(T.MiByTimeLeft, () => SortBy((a, b) => Remaining(a).CompareTo(Remaining(b)))),
                Item(T.MiByRate, () => SortBy((a, b) => b.Rate.CompareTo(a.Rate))),
                Item(T.MiByLastTry, () => SortBy((a, b) => Nullable.Compare(b.LastTry, a.LastTry))),
                Item(T.MiByDesc, () => SortBy((a, b) => string.Compare(a.Description, b.Description, StringComparison.CurrentCulture)))),
            Sub(T.MiToolbar, Item(T.MiCustomizeToolbar), new ToolStripSeparator(), Item(T.MiLargeButtons), Item(T.MiSmallButtons)),
        });

        var help = new ToolStripMenuItem(T.MHelp);
        help.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item(T.MiHelpContents), Item(T.MiTutorials), Item(T.MiTipOfDay), new ToolStripSeparator(),
            Item(T.MiHomePage), Item(T.MiSupport), new ToolStripSeparator(), Item(T.MiCheckUpdates),
            new ToolStripSeparator(), Item(T.MiAbout, () => MessageBox.Show(this,
                "BoltDL\n\n零依赖 .NET 9 多线程分段与 HLS 流媒体高速下载器（PolyForm Noncommercial 1.0.0）。", T.MiAbout,
                MessageBoxButtons.OK, MessageBoxIcon.Information)),
        });

        m.Items.AddRange(new ToolStripItem[] { tasks, file, downloads, view, help });
        return m;

        static ToolStripMenuItem Sub(string text, params ToolStripItem[] children)
        {
            var s = new ToolStripMenuItem(text);
            s.DropDownItems.AddRange(children);
            return s;
        }
    }

    // ───────────── 工具栏（原版运行时创建，按钮顺序与文字取自语言包）─────────────

    private ToolStrip BuildToolbar()
    {
        int icon = (int)Math.Round(32 * DeviceDpi / 96.0);
        var tb = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            ImageScalingSize = new Size(icon, icon),
            Padding = new Padding(4, 2, 4, 2),
            RenderMode = ToolStripRenderMode.System,
            Font = Dlu.DialogFont,
        };

        ToolStripButton B(Icons.Tb kind, string text, string? tip, Action? onClick)
        {
            var b = new ToolStripButton(text, Icons.Toolbar(kind, icon))
            {
                TextImageRelation = TextImageRelation.ImageAboveText,
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                AutoSize = false,
                Size = new Size(Math.Max(_d.X(40), icon + 16), icon + _d.Y(14)),
                ToolTipText = tip ?? text,
                Enabled = onClick is not null,
            };
            if (onClick is not null) b.Click += (_, _) => onClick();
            return b;
        }

        _tbStartQueue = B(Icons.Tb.StartQueue, T.TbStartQueue, null, () => _mgr.StartQueue(CurrentSelectedQueue()));
        _tbStopQueue = B(Icons.Tb.StopQueue, T.TbStopQueue, null, () => _mgr.StopQueue(null));

        tb.Items.AddRange(new ToolStripItem[]
        {
            B(Icons.Tb.Add, T.TbAdd, null, AddNew),
            B(Icons.Tb.Resume, T.TbResume, T.TipResume, () => ForSelected(StartWithWindow)),
            B(Icons.Tb.Stop, T.TbStop, T.TipStop, () => ForSelected(_mgr.Stop)),
            B(Icons.Tb.StopAll, T.TbStopAll, T.TipStopAll, _mgr.StopAll),
            B(Icons.Tb.Delete, T.TbDelete, T.TipDelete, DeleteSelected),
            B(Icons.Tb.DeleteAll, T.TbDeleteAll, T.TipDeleteAll, DeleteAllCompleted),
            B(Icons.Tb.Options, T.TbOptions, T.TipOptions, OpenOptions),
            B(Icons.Tb.Scheduler, T.TbScheduler, T.TipScheduler, () => OpenScheduler(CurrentSelectedQueue())),
            _tbStartQueue,
            _tbStopQueue,
            B(Icons.Tb.Grabber, T.TbGrabber, null, OpenGrabber),
            B(Icons.Tb.TellFriend, T.TbTellFriend, T.TipTellFriend, TellFriend),
        });
        return tb;
    }

    // ───────────── 分类区 ─────────────

    private void BuildCategories()
    {
        _catFrame.Text = "";
        _catHeader.Text = "";
        _catLabel.Text = T.Categories;
        _catLabel.AutoSize = false;
        _catClose.Text = "x";
        _catClose.FlatStyle = FlatStyle.Flat;
        _catClose.FlatAppearance.BorderSize = 0;
        _catClose.Padding = Padding.Empty;
        _catClose.Font = new Font("Tahoma", 7f);
        _catClose.Click += (_, _) => ApplyHideCategories(true);

        _treeIcons.ColorDepth = ColorDepth.Depth32Bit;
        _treeIcons.ImageSize = new Size(16, 16);
        _treeIcons.Images.Add("folder", Icons.Folder());
        _tree.ImageList = _treeIcons;
        _tree.HideSelection = false;
        _tree.ShowLines = true;
        _tree.Font = Dlu.DialogFont;

        TreeNode Cats(string root)
        {
            var n = new TreeNode(root) { Tag = new Filter(root, null) };
            foreach (var c in Categories.All)
                n.Nodes.Add(new TreeNode(c.Name) { Tag = new Filter(root, c.Name) });
            return n;
        }

        var all = Cats(T.CatAll);
        var unfinished = Cats(T.CatUnfinished);
        var finished = Cats(T.CatFinished);
        _queuesNode = new TreeNode(T.CatQueues) { Tag = new Filter(T.CatQueues, null) };
        RebuildQueueTreeNodes();
        _tree.Nodes.AddRange(new[] { all, unfinished, finished, _queuesNode });
        all.Expand();
        _queuesNode.Expand();
        _tree.SelectedNode = all;
        _tree.AfterSelect += (_, _) => RefreshList();

        foreach (Control c in new Control[] { _catLabel, _catClose, _catHeader, _tree, _catFrame })
            _body.Controls.Add(c);
        _catLabel.BringToFront();
        _catClose.BringToFront();
    }

    private void RebuildQueueTreeNodes()
    {
        if (_queuesNode is null) return;
        _mgr.Store.Settings.EnsureDefaults();
        _queuesNode.Nodes.Clear();
        foreach (var q in _mgr.Store.Settings.Queues)
            _queuesNode.Nodes.Add(new TreeNode(q.Name) { Tag = new Filter(T.CatQueues, q.Name) });
    }

    private string? CurrentSelectedQueue() =>
        _tree.SelectedNode?.Tag is Filter { Root: T.CatQueues, Category: { } qName } ? qName : T.CatMainQueue;

    private sealed record Filter(string Root, string? Category);

    private void BuildList()
    {
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.HideSelection = false;
        _list.Font = Dlu.DialogFont;
        _smallIcons.ColorDepth = ColorDepth.Depth32Bit;
        _smallIcons.ImageSize = new Size(16, 16);
        _list.SmallImageList = _smallIcons;

        // 原版列：文件名 / Q / 大小 / 状态 / 剩余时间 / 传输速度 / 最后连接时间 / 描述
        _list.Columns.Add(T.ColName, _d.X(110));
        _list.Columns.Add(T.ColQ, _d.X(12));
        _list.Columns.Add(T.ColSize, _d.X(45), HorizontalAlignment.Right);
        _list.Columns.Add(T.ColStatus, _d.X(45));
        _list.Columns.Add(T.ColTimeLeft, _d.X(50));
        _list.Columns.Add(T.ColRate, _d.X(50));
        _list.Columns.Add(T.ColLastTry, _d.X(70));
        _list.Columns.Add(T.ColDesc, _d.X(60));

        _list.DoubleClick += (_, _) => { if (Selected().FirstOrDefault() is { } it) OpenItem(it); };
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) DeleteSelected(); };
        _list.ContextMenuStrip = BuildItemMenu();
        _body.Controls.Add(_list);
    }

    private ContextMenuStrip BuildItemMenu()
    {
        var cm = new ContextMenuStrip();
        var open = new ToolStripMenuItem(T.MiOpen, null, (_, _) => ForSelected(OpenFile));
        var openWith = new ToolStripMenuItem(T.MiOpenWith, null, (_, _) => ForSelected(OpenWith));
        var folder = new ToolStripMenuItem(T.MiOpenFolder, null, (_, _) => ForSelected(OpenFolder));
        var start = new ToolStripMenuItem(T.MiDownloadNow, null, (_, _) => ForSelected(StartWithWindow));
        var stop = new ToolStripMenuItem(T.MiStopDownload, null, (_, _) => ForSelected(_mgr.Stop));
        var redl = new ToolStripMenuItem(T.MiRedownload, null, (_, _) => ForSelected(_mgr.Redownload));
        var remove = new ToolStripMenuItem(T.MiRemove, null, (_, _) => DeleteSelected());
        var props = new ToolStripMenuItem(T.MiProperties, null, (_, _) => ShowSelectedProperties());
        cm.Items.AddRange(new ToolStripItem[] { open, openWith, folder, new ToolStripSeparator(), start, stop, redl,
            new ToolStripSeparator(), remove, new ToolStripSeparator(), props });
        cm.Opening += (_, e) =>
        {
            var sel = Selected().ToList();
            if (sel.Count == 0) { e.Cancel = true; return; }
            bool done = sel.All(i => i.Status == ItemStatus.Complete);
            open.Enabled = openWith.Enabled = done;
            start.Enabled = sel.Any(i => i.Status is not (ItemStatus.Downloading or ItemStatus.Complete));
            stop.Enabled = sel.Any(i => i.Status == ItemStatus.Downloading);
            props.Enabled = sel.Count == 1;
        };
        return cm;
    }

    private void LayoutBody()
    {
        int w = _body.ClientSize.Width, h = _body.ClientSize.Height;
        bool cats = !_mgr.Store.Settings.HideCategories;
        // 模板高 209 DLU：分类框 207、树 189、列表 203，随窗口等量拉伸
        int extraH = h - _d.Y(209);
        if (cats)
        {
            _catFrame.Bounds = new Rectangle(_d.X(4), _d.Y(1), _d.X(95), _d.Y(207) + extraH);
            _catHeader.Bounds = _d.R(4, 1, 95, 16);
            _catLabel.Bounds = _d.R(8, 7, 49, 8);
            _catClose.Bounds = _d.R(87, 8, 9, 8);
            _tree.Bounds = new Rectangle(_d.X(5), _d.Y(16), _d.X(92), _d.Y(189) + extraH);
            _list.Bounds = new Rectangle(_d.X(102), _d.Y(5), w - _d.X(102) - _d.X(5), _d.Y(203) + extraH);
        }
        else
        {
            _list.Bounds = new Rectangle(_d.X(5), _d.Y(5), w - _d.X(10), _d.Y(203) + extraH);
        }
    }

    private void ApplyHideCategories(bool hide)
    {
        _mgr.Store.Settings.HideCategories = hide;
        foreach (var c in new Control[] { _catFrame, _catHeader, _catLabel, _catClose, _tree }) c.Visible = !hide;
        if (_miHideCats is not null) _miHideCats.Checked = hide;
        LayoutBody();
    }

    // ───────────── 列表刷新 ─────────────

    private IEnumerable<DownloadItem> VisibleItems()
    {
        var f = _tree.SelectedNode?.Tag as Filter ?? new Filter(T.CatAll, null);
        IEnumerable<DownloadItem> q = _mgr.Items;
        if (f.Root == T.CatUnfinished) q = q.Where(i => i.Status != ItemStatus.Complete);
        else if (f.Root == T.CatFinished) q = q.Where(i => i.Status == ItemStatus.Complete);
        else if (f.Root == T.CatQueues)
        {
            q = q.Where(i => i.Status != ItemStatus.Complete && !string.IsNullOrEmpty(i.QueueName));
            if (f.Category is not null) q = q.Where(i => i.QueueName == f.Category);
        }
        if (f.Root != T.CatQueues && f.Category is not null) q = q.Where(i => i.Category == f.Category);
        var list = q.ToList();
        list.Sort(_sort);
        return list;
    }

    public void RefreshList()
    {
        var selected = Selected().Select(i => i.Id).ToHashSet();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var it in VisibleItems())
        {
            var lvi = new ListViewItem(new string[8]) { Tag = it, Name = it.Id };
            Fill(lvi, it);
            lvi.Selected = selected.Contains(it.Id);
            _list.Items.Add(lvi);
        }
        _list.EndUpdate();
    }

    private void Fill(ListViewItem lvi, DownloadItem it)
    {
        string ext = Path.GetExtension(it.DisplayName);
        if (!_smallIcons.Images.ContainsKey(ext)) _smallIcons.Images.Add(ext, Icons.ForExtension(ext));
        lvi.ImageKey = ext;
        lvi.SubItems[0].Text = it.DisplayName;
        lvi.SubItems[1].Text = it.Status != ItemStatus.Complete && !string.IsNullOrEmpty(it.QueueName)
            ? (it.QueueName == T.CatMainQueue ? "Q" : it.QueueName[..1])
            : "";
        lvi.SubItems[2].Text = Fmt.Size(it.Size);
        lvi.SubItems[3].Text = Fmt.Status(it);
        lvi.SubItems[4].Text = it.Status == ItemStatus.Downloading && it.Size > 0 ? Fmt.TimeLeft(it.Size - it.Received, it.Rate) : "";
        lvi.SubItems[5].Text = it.Status == ItemStatus.Downloading ? Fmt.Rate(it.Rate) : "";
        lvi.SubItems[6].Text = it.LastTry?.ToString("yyyy/M/d H:mm") ?? "";
        lvi.SubItems[7].Text = it.Description.Length > 0 ? it.Description : (it.Error ?? "");
    }

    private void OnItemChanged(DownloadItem it)
    {
        var lvi = _list.Items[it.Id];
        if (lvi is null) { RefreshList(); return; }
        Fill(lvi, it);
        if (_progress.TryGetValue(it.Id, out var pf) && !pf.IsDisposed) pf.UpdateFrom(it);
    }

    private IEnumerable<DownloadItem> Selected() =>
        _list.SelectedItems.Cast<ListViewItem>().Select(l => (DownloadItem)l.Tag!);

    private void ForSelected(Action<DownloadItem> a)
    {
        foreach (var it in Selected().ToList()) a(it);
    }

    private void SortBy(Comparison<DownloadItem> c) { _sort = c; RefreshList(); }

    private static long Remaining(DownloadItem i) =>
        i.Rate > 0 && i.Size > 0 ? (long)((i.Size - i.Received) / i.Rate) : long.MaxValue;

    // ───────────── 动作 ─────────────

    private void AddNew()
    {
        using var add = new AddUrlForm();
        if (add.ShowDialog(this) != DialogResult.OK) return;
        ShowFileInfo(new AddRequest(add.Url));
    }

    /// <summary>原版流程：下载文件信息 →（开始下载）→ 下载进度窗口。</summary>
    public void ShowFileInfo(AddRequest req)
    {
        var info = new FileInfoForm(req, _mgr.Store.Settings);
        info.FormClosed += (_, _) =>
        {
            if (info.Result is not { } it) return;
            _mgr.Add(it);
            if (info.StartNow) StartWithWindow(it);
        };
        info.Show();
        info.Activate();
    }

    /// <summary>不经确认直接开始（浏览器投递时 confirm=false）。</summary>
    public DownloadItem AddDirect(AddRequest req)
    {
        var s = _mgr.Store.Settings;
        string cat = Categories.Classify(req.FileName ?? Fmt.NameFromUrl(req.Url), s);
        string dir = req.Dir ?? (s.CategoryDirs.TryGetValue(cat, out var cd) ? cd : Categories.DefaultDir(cat));
        var it = new DownloadItem
        {
            Url = req.Url, Referer = req.Referer, Cookie = req.Cookie, UserAgent = req.UserAgent,
            FileName = req.FileName, SaveDir = dir,
            Category = cat,
            Temp = req.Temp, ShowWindows = req.ShowWindow,
            Connections = req.Connections ?? s.DefaultConnections,
            MaxRetries = s.DefaultRetries,
            LimitOn = req.LimitKBps is > 0, LimitKBps = req.LimitKBps is > 0 ? req.LimitKBps.Value : 256,
        };
        _mgr.Add(it);
        StartWithWindow(it);
        return it;
    }

    // ───────────── 选项 / 计划任务 / 队列 / 站点抓取 / 批量与工具 ─────────────

    public void OpenOptions()
    {
        using var f = new OptionsForm(_mgr.Store.Settings);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        _mgr.ApplyGlobalLimit();
        _mgr.Store.Save();
        RefreshList();
    }

    public void OpenScheduler(string? queueName = null)
    {
        using var f = new SchedulerForm(_mgr, queueName);
        f.ShowDialog(this);
        RebuildQueueTreeNodes();
        UpdateQueueButtons();
        RefreshList();
    }

    public void OpenGrabber()
    {
        var f = new GrabberForm(this, _mgr);
        f.Show(this);
    }

    private void TellFriend()
    {
        try
        {
            Process.Start(new ProcessStartInfo("mailto:?subject=推荐高速分段下载工具 BoltDL&body=我正在使用 BoltDL 多线程高速下载器！")
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void AddBatch()
    {
        using var dlg = new BatchDownloadForm();
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        AddUrlsToQueue(dlg.GeneratedUrls);
    }

    private void AddBatchFromClipboard()
    {
        try
        {
            string clip = Clipboard.GetText();
            var urls = clip.Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (urls.Count == 0)
            {
                MessageBox.Show(this, "剪贴板中未找到有效的 http/https 下载链接。", T.MiAddBatchClip, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            AddUrlsToQueue(urls);
        }
        catch { }
    }

    private void AddUrlsToQueue(IEnumerable<string> urls)
    {
        var s = _mgr.Store.Settings;
        int added = 0;
        foreach (var u in urls)
        {
            string name = Fmt.NameFromUrl(u);
            string cat = Categories.Classify(name, s);
            string dir = s.CategoryDirs.TryGetValue(cat, out var cd) ? cd : Categories.DefaultDir(cat);
            var it = new DownloadItem
            {
                Url = u,
                FileName = name,
                SaveDir = dir,
                Category = cat,
                Status = ItemStatus.Queued,
                QueueName = T.CatMainQueue,
                Connections = s.DefaultConnections,
                MaxRetries = s.DefaultRetries,
            };
            _mgr.Add(it);
            added++;
        }
        if (added > 0)
            RefreshList();
    }

    private void FindFile()
    {
        using var dlg = new FindFileForm(_lastFindKeyword);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _lastFindKeyword = dlg.Keyword;
        FindNextFile();
    }

    private void FindNextFile()
    {
        if (string.IsNullOrEmpty(_lastFindKeyword)) { FindFile(); return; }
        if (_list.Items.Count == 0) return;

        int startIdx = _list.SelectedIndices.Count > 0 ? (_list.SelectedIndices[0] + 1) % _list.Items.Count : 0;
        for (int i = 0; i < _list.Items.Count; i++)
        {
            int idx = (startIdx + i) % _list.Items.Count;
            var lvi = _list.Items[idx];
            if (lvi.Tag is DownloadItem it &&
                (it.DisplayName.Contains(_lastFindKeyword, StringComparison.OrdinalIgnoreCase) ||
                 it.Description.Contains(_lastFindKeyword, StringComparison.OrdinalIgnoreCase)))
            {
                _list.SelectedItems.Clear();
                lvi.Selected = true;
                lvi.EnsureVisible();
                _list.Focus();
                return;
            }
        }
        MessageBox.Show(this, $"找不到包含“{_lastFindKeyword}”的下载任务。", "查找", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ExportTasks()
    {
        using var dlg = new SaveFileDialog
        {
            Title = T.MiExportTxt,
            Filter = "文本文件 (*.txt)|*.txt|EF2 下载列表 (*.ef2)|*.ef2",
            FileName = "downloads.txt"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var lines = _mgr.Items.Select(i => i.Url).ToArray();
            File.WriteAllLines(dlg.FileName, lines);
        }
        catch { }
    }

    private void ImportTasks()
    {
        using var dlg = new OpenFileDialog
        {
            Title = T.MiImportTxt,
            Filter = "下载列表文件 (*.txt;*.ef2)|*.txt;*.ef2|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var urls = File.ReadAllLines(dlg.FileName)
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            l.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                .ToList();
            AddUrlsToQueue(urls);
        }
        catch { }
    }

    private void ShowSelectedProperties()
    {
        if (Selected().FirstOrDefault() is not { } it) return;
        using var dlg = new FilePropertiesForm(it, _mgr.Store.Settings);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _mgr.Store.Save();
            RefreshList();
        }
    }

    private void UpdateQueueButtons()
    {
        if (_tbStartQueue is null || _tbStopQueue is null) return;
        bool running = _mgr.IsAnyQueueRunning;
        _tbStartQueue.Checked = running;
        _tbStopQueue.Enabled = true;
    }

    private void OnQueueCompleted(QueueDef q)
    {
        if (q.OpenFileWhenDone && !string.IsNullOrWhiteSpace(q.OpenFilePath) && File.Exists(q.OpenFilePath))
        {
            try { Process.Start(new ProcessStartInfo(q.OpenFilePath) { UseShellExecute = true }); } catch { }
        }
        if (q.ExitWhenDone)
            BeginInvoke(ExitApp);
    }

    private void OnTimerTick()
    {
        if (_mgr.Items.Any(i => i.Status == ItemStatus.Downloading))
            _mgr.Store.Save();

        _mgr.CheckSchedules(DateTime.Now);

        if (_mgr.Store.Settings.MonitorClipboard)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var clip = Clipboard.GetText().Trim();
                    if (clip != _lastClipUrl &&
                        (clip.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         clip.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                    {
                        _lastClipUrl = clip;
                        string ext = Path.GetExtension(Fmt.NameFromUrl(clip)).TrimStart('.').ToLowerInvariant();
                        if (!string.IsNullOrEmpty(ext) && Categories.Classify("a." + ext, _mgr.Store.Settings) != T.CatGeneral)
                            ShowFileInfo(new AddRequest(clip));
                    }
                }
            }
            catch { }
        }
    }

    public void StartWithWindow(DownloadItem it)
    {
        if (it.Status == ItemStatus.Complete) return;
        _mgr.Start(it);
        if (it.ShowWindows) ShowProgress(it);
    }

    private void ShowProgress(DownloadItem it)
    {
        if (_progress.TryGetValue(it.Id, out var pf) && !pf.IsDisposed) { pf.Show(); pf.Activate(); return; }
        pf = new ProgressForm(it, _mgr);
        _progress[it.Id] = pf;
        pf.FormClosed += (_, _) => _progress.Remove(it.Id);
        pf.Show();
    }

    private void OnCompleted(DownloadItem it)
    {
        if (_progress.TryGetValue(it.Id, out var pf) && !pf.IsDisposed) pf.Close();
        RefreshList();
        if (it.ShowWindows && _mgr.Store.Settings.ShowCompleteDialog)
        {
            var done = new CompleteForm(it, _mgr.Store.Settings);
            done.Show();
        }
        if (it.ExitWhenDone) BeginInvoke(ExitApp);
    }

    private void OpenItem(DownloadItem it)
    {
        if (it.Status == ItemStatus.Complete) OpenFile(it);
        else if (it.Status == ItemStatus.Downloading) ShowProgress(it);
        else StartWithWindow(it);
    }

    public static void OpenFile(DownloadItem it)
    {
        try { Process.Start(new ProcessStartInfo(it.SavePath) { UseShellExecute = true }); } catch { }
    }

    public static void OpenWith(DownloadItem it)
    {
        try { Process.Start("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {it.SavePath}"); } catch { }
    }

    public static void OpenFolder(DownloadItem it)
    {
        try
        {
            if (File.Exists(it.SavePath)) Process.Start("explorer.exe", $"/select,\"{it.SavePath}\"");
            else Process.Start("explorer.exe", $"\"{it.SaveDir}\"");
        }
        catch { }
    }

    private void DeleteSelected()
    {
        var sel = Selected().ToList();
        if (sel.Count == 0) return;

        // 原版：全部已完成 → IDD 338（可勾选同时删除文件）；含未完成 → IDD 339
        bool deleteFiles = false;
        if (_mgr.Store.Settings.ConfirmDelete)
        {
            bool allDone = sel.All(i => i.Status == ItemStatus.Complete);
            using var dlg = new ConfirmDeleteForm(allDone);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            deleteFiles = dlg.DeleteFiles;
            if (dlg.DontShowAgain) _mgr.Store.Settings.ConfirmDelete = false;
        }

        foreach (var it in sel)
        {
            if (_progress.TryGetValue(it.Id, out var pf) && !pf.IsDisposed) pf.Close();
            _mgr.Remove(it, deleteFiles);
        }
    }

    private void DeleteAllCompleted()
    {
        foreach (var it in _mgr.Items.Where(i => i.Status == ItemStatus.Complete).ToList()) _mgr.Remove(it);
    }

    private void SetGlobalLimit(bool on)
    {
        _mgr.Store.Settings.GlobalLimitOn = on;
        _mgr.ApplyGlobalLimit();
        _mgr.Store.Save();
    }

    private void GlobalLimitSettings()
    {
        var s = _mgr.Store.Settings;
        using var f = new LimitSettingsForm(s.GlobalLimitKBps, s.LimitOnStartup);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        s.GlobalLimitKBps = f.KBps;
        s.LimitOnStartup = f.OnStartup;
        SetGlobalLimit(true);
    }

    // ───────────── 托盘与退出 ─────────────

    private void BuildTray()
    {
        _tray.Icon = Icons.App;
        _tray.Text = T.AppTitle;
        _tray.Visible = true;
        var cm = new ContextMenuStrip();
        cm.Items.Add("显示主窗口", null, (_, _) => ShowMain());
        cm.Items.Add(T.MiAddNew, null, (_, _) => { ShowMain(); AddNew(); });
        cm.Items.Add(new ToolStripSeparator());
        cm.Items.Add(T.MiExit, null, (_, _) => ExitApp());
        _tray.ContextMenuStrip = cm;
        _tray.DoubleClick += (_, _) => ShowMain();
    }

    public void ShowMain()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 原版：关闭主窗口只是缩到托盘，下载继续；退出走菜单「任务 → 退出」
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    public void ExitApp()
    {
        _exiting = true;
        _mgr.StopAll();
        _mgr.Store.Save();
        _tray.Visible = false;
        Application.Exit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tray.Visible = false; _tray.Dispose(); _saveTimer.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>新增下载请求（来自「新建任务」或浏览器投递）。</summary>
internal sealed record AddRequest(string Url)
{
    public string? Referer { get; init; }
    public string? Cookie { get; init; }
    public string? UserAgent { get; init; }
    public string? FileName { get; init; }
    public string? Dir { get; init; }
    public bool ShowWindow { get; init; } = true;
    public bool Temp { get; init; }
    public long? LimitKBps { get; init; }
    public int? Connections { get; init; }
}
