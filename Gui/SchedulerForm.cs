// 「计划任务」与队列管理窗口：对应原版 IDD 308（434×286 DLU）+ 子页 IDD 306（计划任务）/ IDD 307（队列中的文件）/ IDD 310（输入队列名称）。

using System.Drawing;
using System.Windows.Forms;

namespace BoltDL.Gui;

internal sealed class SchedulerForm : Form
{
    private readonly DownloadManager _mgr;
    private readonly Dlu _d = Dlu.Default;

    private readonly TreeView _tree = new() { HideSelection = false, ShowLines = true };
    private readonly Label _lblQueueTitle = new() { Font = new Font("Tahoma", 8.25f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };

    // 计划任务页 (IDD 306)
    private readonly CheckBox _chkStartup = new();
    private readonly CheckBox _chkStartAt = new();
    private readonly DateTimePicker _dtStart = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
    private readonly CheckBox _chkStopAt = new();
    private readonly DateTimePicker _dtStop = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
    private readonly NumericUpDown _numRetries = new() { Minimum = 0, Maximum = 99, TextAlign = HorizontalAlignment.Right };
    private readonly CheckBox _chkOpenFile = new();
    private readonly TextBox _txtOpenFile = new();
    private readonly Button _btnBrowseFile = new();
    private readonly CheckBox _chkExitDone = new();

    // 队列中的文件页 (IDD 307)
    private readonly NumericUpDown _numConcurrent = new() { Minimum = 1, Maximum = 32, Value = 4 };
    private readonly ListView _lvFiles = new() { View = View.Details, FullRowSelect = true, HideSelection = false, GridLines = true };

    // 底部按钮
    private readonly Button _btnNew;
    private readonly Button _btnDel;
    private readonly Button _btnStart;
    private readonly Button _btnStop;
    private readonly Button _btnApply;
    private readonly Button _btnClose;

    private QueueDef? _current;
    private bool _loading;

    public SchedulerForm(DownloadManager mgr, string? initialQueue = null)
    {
        _mgr = mgr;
        _mgr.Store.Settings.EnsureDefaults();

        _d.Setup(this, T.SchTitle, 434, 286);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        // 左侧：队列树 (IDD 308: 7, 27, 115x233)
        _d.Label(this, T.SchQueues, 10, 12, 100, 11);
        _d.Place(this, _tree, 7, 27, 115, 233);
        _d.Place(this, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 130, 7, 1, 253);

        // 右侧：队列标题与 Tab 页 (140, 14, 286x246)
        _d.Place(this, _lblQueueTitle, 140, 2, 286, 11);
        var tabs = new TabControl { Font = Dlu.DialogFont };
        _d.Place(this, tabs, 140, 15, 286, 245);

        tabs.TabPages.Add(BuildScheduleTab());
        tabs.TabPages.Add(BuildFilesTab());

        // 底部操作按钮 (y=265)
        _btnNew = _d.Button(this, T.SchNewQueue, 7, 265, 56, 14);
        _btnDel = _d.Button(this, T.SchDeleteQueue, 67, 265, 50, 14);
        _btnStart = _d.Button(this, T.SchStartNow, 140, 265, 52, 14);
        _btnStop = _d.Button(this, T.SchStop, 196, 265, 52, 14);
        _btnApply = _d.Button(this, T.SchApply, 316, 265, 52, 14);
        _btnClose = _d.Button(this, T.SchClose, 374, 265, 52, 14);
        CancelButton = _btnClose;

        _btnNew.Click += (_, _) => CreateQueue();
        _btnDel.Click += (_, _) => DeleteQueue();
        _btnStart.Click += (_, _) =>
        {
            SaveCurrentToModel();
            if (_current is not null) _mgr.StartQueue(_current.Name);
            UpdateButtonsState();
            RefreshFilesList();
        };
        _btnStop.Click += (_, _) =>
        {
            if (_current is not null) _mgr.StopQueue(_current.Name);
            UpdateButtonsState();
            RefreshFilesList();
        };
        _btnApply.Click += (_, _) =>
        {
            SaveCurrentToModel();
            _mgr.Store.Save();
            _btnApply.Enabled = false;
        };
        _btnClose.Click += (_, _) =>
        {
            SaveCurrentToModel();
            _mgr.Store.Save();
            DialogResult = DialogResult.OK;
            Close();
        };

        _tree.AfterSelect += (_, _) =>
        {
            SaveCurrentToModel();
            if (_tree.SelectedNode?.Tag is QueueDef q) LoadQueue(q);
        };

        _mgr.Changed += OnMgrChanged;
        _mgr.QueueStateChanged += OnQueueStateChanged;
        FormClosed += (_, _) =>
        {
            _mgr.Changed -= OnMgrChanged;
            _mgr.QueueStateChanged -= OnQueueStateChanged;
        };

        PopulateTree(initialQueue);
    }

    private TabPage BuildScheduleTab()
    {
        var p = new TabPage(T.SchTabSchedule) { BackColor = SystemColors.Window };

        _chkStartup.Text = T.SchStartOnStartup;
        _d.Place(p, _chkStartup, 10, 12, 250, 12);
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 8, 28, 262, 1);

        _chkStartAt.Text = T.SchStartAt + "：";
        _d.Place(p, _chkStartAt, 10, 38, 100, 12);
        _d.Place(p, _dtStart, 114, 36, 65, 14);

        _chkStopAt.Text = T.SchStopAt + "：";
        _d.Place(p, _chkStopAt, 10, 62, 100, 12);
        _d.Place(p, _dtStop, 114, 60, 65, 14);

        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 8, 84, 262, 1);

        _d.Label(p, T.SchRetries, 10, 96, 175, 10);
        _d.Place(p, _numRetries, 190, 93, 45, 14);

        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 8, 116, 262, 1);

        _chkOpenFile.Text = "队列下载完成后打开下列文件：";
        _d.Place(p, _chkOpenFile, 10, 126, 240, 12);
        _d.Place(p, _txtOpenFile, 10, 142, 232, 14);
        _btnBrowseFile.Text = "...";
        _d.Place(p, _btnBrowseFile, 246, 142, 22, 14);
        _btnBrowseFile.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { FileName = _txtOpenFile.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK) _txtOpenFile.Text = dlg.FileName;
        };

        _chkExitDone.Text = T.CExit;
        _d.Place(p, _chkExitDone, 10, 168, 240, 12);

        void OnDirty(object? s, EventArgs e)
        {
            if (_loading) return;
            _dtStart.Enabled = _chkStartAt.Checked;
            _dtStop.Enabled = _chkStopAt.Checked;
            _txtOpenFile.Enabled = _btnBrowseFile.Enabled = _chkOpenFile.Checked;
            _btnApply.Enabled = true;
        }

        _chkStartup.CheckedChanged += OnDirty;
        _chkStartAt.CheckedChanged += OnDirty;
        _dtStart.ValueChanged += OnDirty;
        _chkStopAt.CheckedChanged += OnDirty;
        _dtStop.ValueChanged += OnDirty;
        _numRetries.ValueChanged += OnDirty;
        _chkOpenFile.CheckedChanged += OnDirty;
        _txtOpenFile.TextChanged += OnDirty;
        _chkExitDone.CheckedChanged += OnDirty;

        return p;
    }

    private TabPage BuildFilesTab()
    {
        var p = new TabPage(T.SchTabFiles) { BackColor = SystemColors.Window };

        _d.Label(p, T.SchConcurrentPrefix, 10, 10, 48, 10);
        _d.Place(p, _numConcurrent, 60, 7, 36, 14);
        _d.Label(p, T.SchConcurrentSuffix, 102, 10, 120, 10);
        _numConcurrent.ValueChanged += (_, _) => { if (!_loading) _btnApply.Enabled = true; };

        _lvFiles.Columns.Add(T.ColName, _d.X(135));
        _lvFiles.Columns.Add(T.ColSize, _d.X(55), HorizontalAlignment.Right);
        _lvFiles.Columns.Add(T.ColStatus, _d.X(60));
        _d.Place(p, _lvFiles, 8, 26, 262, 168);

        var btnUp = _d.Button(p, "上移(↑)", 8, 198, 52, 14);
        var btnDown = _d.Button(p, "下移(↓)", 64, 198, 52, 14);
        var btnRemoveFromQ = _d.Button(p, "移出队列", 120, 198, 58, 14);
        var btnAddFromMain = _d.Button(p, "添加未完成任务", 182, 198, 88, 14);

        btnUp.Click += (_, _) => MoveSelectedItem(-1);
        btnDown.Click += (_, _) => MoveSelectedItem(+1);
        btnRemoveFromQ.Click += (_, _) =>
        {
            if (_lvFiles.SelectedItems.Count == 0) return;
            foreach (ListViewItem lvi in _lvFiles.SelectedItems)
                if (lvi.Tag is DownloadItem it) it.QueueName = "";
            _mgr.Store.Save();
            RefreshFilesList();
        };
        btnAddFromMain.Click += (_, _) =>
        {
            if (_current is null) return;
            foreach (var it in _mgr.Items.Where(i => i.Status != ItemStatus.Complete && string.IsNullOrEmpty(i.QueueName)))
                it.QueueName = _current.Name;
            _mgr.Store.Save();
            RefreshFilesList();
        };

        return p;
    }

    private void PopulateTree(string? selectName)
    {
        _tree.Nodes.Clear();
        TreeNode? target = null;
        foreach (var q in _mgr.Store.Settings.Queues)
        {
            var n = new TreeNode(q.Name) { Tag = q };
            _tree.Nodes.Add(n);
            if (q.Name == selectName || target is null) target = n;
        }
        if (target is not null) _tree.SelectedNode = target;
    }

    private void LoadQueue(QueueDef q)
    {
        _loading = true;
        _current = q;
        _lblQueueTitle.Text = q.Name;
        _chkStartup.Checked = q.StartOnStartup;
        _chkStartAt.Checked = q.EnableStartTime;
        _dtStart.Value = ParseTime(q.StartTime);
        _dtStart.Enabled = q.EnableStartTime;
        _chkStopAt.Checked = q.EnableStopTime;
        _dtStop.Value = ParseTime(q.StopTime);
        _dtStop.Enabled = q.EnableStopTime;
        _numRetries.Value = Math.Clamp(q.Retries, 0, 99);
        _chkOpenFile.Checked = q.OpenFileWhenDone;
        _txtOpenFile.Text = q.OpenFilePath;
        _txtOpenFile.Enabled = _btnBrowseFile.Enabled = q.OpenFileWhenDone;
        _chkExitDone.Checked = q.ExitWhenDone;
        _numConcurrent.Value = Math.Clamp(q.MaxConcurrent, 1, 32);
        _btnApply.Enabled = false;
        _loading = false;

        UpdateButtonsState();
        RefreshFilesList();
    }

    private void SaveCurrentToModel()
    {
        if (_current is null || _loading) return;
        _current.StartOnStartup = _chkStartup.Checked;
        _current.EnableStartTime = _chkStartAt.Checked;
        _current.StartTime = _dtStart.Value.ToString("HH:mm");
        _current.EnableStopTime = _chkStopAt.Checked;
        _current.StopTime = _dtStop.Value.ToString("HH:mm");
        _current.Retries = (int)_numRetries.Value;
        _current.OpenFileWhenDone = _chkOpenFile.Checked;
        _current.OpenFilePath = _txtOpenFile.Text.Trim();
        _current.ExitWhenDone = _chkExitDone.Checked;
        _current.MaxConcurrent = (int)_numConcurrent.Value;
    }

    private void RefreshFilesList()
    {
        if (_current is null) return;
        var selectedIds = _lvFiles.SelectedItems.Cast<ListViewItem>()
            .Select(l => (l.Tag as DownloadItem)?.Id).Where(id => id is not null).ToHashSet();

        _lvFiles.BeginUpdate();
        _lvFiles.Items.Clear();
        foreach (var it in _mgr.Items.Where(i => i.QueueName == _current.Name && i.Status != ItemStatus.Complete))
        {
            var lvi = new ListViewItem(new[] { it.DisplayName, Fmt.Size(it.Size), Fmt.Status(it) })
            {
                Tag = it,
                Selected = selectedIds.Contains(it.Id)
            };
            _lvFiles.Items.Add(lvi);
        }
        _lvFiles.EndUpdate();
    }

    private void MoveSelectedItem(int delta)
    {
        if (_current is null || _lvFiles.SelectedItems.Count == 0) return;
        if (_lvFiles.SelectedItems[0].Tag is not DownloadItem sel) return;
        var list = _mgr.Store.Items;
        int idx = list.IndexOf(sel);
        if (idx < 0) return;

        // 在属于同一队列的未完成项中找到相邻项交换位置
        int targetIdx = idx + delta;
        while (targetIdx >= 0 && targetIdx < list.Count)
        {
            var other = list[targetIdx];
            if (other.QueueName == _current.Name && other.Status != ItemStatus.Complete)
            {
                (list[idx], list[targetIdx]) = (list[targetIdx], list[idx]);
                _mgr.Store.Save();
                RefreshFilesList();
                break;
            }
            targetIdx += delta;
        }
    }

    private void CreateQueue()
    {
        SaveCurrentToModel();
        using var dlg = new NewQueueNameForm();
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string name = dlg.QueueName;
        if (_mgr.Store.Settings.Queues.Any(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"队列“{name}”已存在。", T.SchTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var q = new QueueDef { Name = name, MaxConcurrent = 4, Retries = _mgr.Store.Settings.DefaultRetries };
        _mgr.Store.Settings.Queues.Add(q);
        _mgr.Store.Save();
        PopulateTree(name);
    }

    private void DeleteQueue()
    {
        if (_current is null || _current.Name == T.CatMainQueue) return;
        string delName = _current.Name;
        _mgr.StopQueue(delName);
        foreach (var it in _mgr.Items.Where(i => i.QueueName == delName))
            it.QueueName = T.CatMainQueue;
        _mgr.Store.Settings.Queues.Remove(_current);
        _current = null;
        _mgr.Store.Save();
        PopulateTree(T.CatMainQueue);
    }

    private void UpdateButtonsState()
    {
        if (_current is null) return;
        bool running = _mgr.IsQueueRunning(_current.Name);
        _btnDel.Enabled = _current.Name != T.CatMainQueue;
        _btnStart.Enabled = !running;
        _btnStop.Enabled = running;
    }

    private void OnMgrChanged(DownloadItem it)
    {
        if (IsDisposed || _current is null || it.QueueName != _current.Name) return;
        RefreshFilesList();
        UpdateButtonsState();
    }

    private void OnQueueStateChanged()
    {
        if (IsDisposed) return;
        UpdateButtonsState();
    }

    private static DateTime ParseTime(string hhmm)
    {
        if (TimeSpan.TryParse(hhmm, out var ts))
            return DateTime.Today.Add(ts);
        return DateTime.Today;
    }
}

/// <summary>「输入队列名称」小对话框：对应原版 IDD 310（186×74 DLU）。</summary>
internal sealed class NewQueueNameForm : Form
{
    private readonly TextBox _name = new();
    public string QueueName => _name.Text.Trim();

    public NewQueueNameForm()
    {
        var d = Dlu.Default;
        d.Setup(this, T.SchEnterQueueName, 186, 74);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        d.Label(this, T.SchEnterQueuePrompt, 7, 6, 172, 18);
        d.Place(this, _name, 7, 28, 172, 14);
        var ok = d.Button(this, "确定", 36, 53, 50, 14);
        var cancel = d.Button(this, "取消", 98, 53, 50, 14);
        AcceptButton = ok;
        CancelButton = cancel;

        ok.Click += (_, _) =>
        {
            if (QueueName.Length == 0) { _name.Focus(); return; }
            DialogResult = DialogResult.OK;
            Close();
        };
        cancel.Click += (_, _) => Close();
    }
}
