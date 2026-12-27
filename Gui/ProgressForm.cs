// 「下载进度」：对应原版 IDD 103（353×250 DLU），上半部三个标签页分别是
// IDD 363「下载状态」、IDD 365「速度限制」、IDD 364「下载完成选项」。
//
//   Static 1853 (  0,  0 352x106) 顶部底板      Static 1760 (  7,  5 338x101) 标签页区域
//   msctls_progress32 1146 (  7,111 338x10)
//   Button 1178 ( 15,126  93x15) << 隐藏细节   Button 1158 (203,126 56x15) 暂停   Button 2 (277,126 50x15) 取消
//   Static 1305 ( 21,143 306x9 ) 各线程的起始位置以及下载进度
//   Static 1179 (  7,153 338x10) 分段进度条（自绘）
//   SysListView32 1177 (  7,168 338x79) 连接列表

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using BoltDL.Dl;

namespace BoltDL.Gui;

internal sealed class ProgressForm : Form
{
    private readonly DownloadItem _it;
    private readonly DownloadManager _mgr;
    private readonly Dlu _d = Dlu.Default;

    // 下载状态页（IDD 363）
    private readonly Label _fileUrl = new() { AutoEllipsis = true };
    private readonly Label _status = new();
    private readonly Label _fileSize = new();
    private readonly Label _downloaded = new();
    private readonly Label _rate = new();
    private readonly Label _timeLeft = new();
    private readonly Label _resume = new();
    // 速度限制页（IDD 365）
    private readonly Label _rate2 = new();
    private readonly CheckBox _useLimit = new();
    private readonly Label _maxLabel = new();
    private readonly NumericUpDown _maxKBps = new() { Minimum = 1, Maximum = 10_000_000, TextAlign = HorizontalAlignment.Right };
    private readonly Label _unit = new();
    private readonly CheckBox _rememberLimit = new() { Checked = true };
    // 下载完成选项页（IDD 364）
    private readonly CheckBox _showComplete = new();
    private readonly CheckBox _exitWhenDone = new();

    private readonly ProgressBar _bar = new() { Maximum = 1000, Style = ProgressBarStyle.Continuous };
    private readonly Button _details = new();
    private readonly Button _pause = new();
    private readonly SegmentBar _segments = new();
    private readonly ListView _conns = new();
    private bool _detailsShown = true;

    public ProgressForm(DownloadItem it, DownloadManager mgr)
    {
        _it = it;
        _mgr = mgr;
        _d.Setup(this, T.ProgressTitle, 353, 250);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;

        var top = _d.Place(this, new Panel { BackColor = SystemColors.Window }, 0, 0, 352, 106);
        var tabs = new TabControl { Font = Dlu.DialogFont };
        tabs.Bounds = _d.R(7, 5, 338, 101);
        top.Controls.Add(tabs);
        tabs.TabPages.Add(BuildStatusPage());
        tabs.TabPages.Add(BuildLimiterPage());
        tabs.TabPages.Add(BuildCompletionPage());

        _d.Place(this, _bar, 7, 111, 338, 10);
        _d.Place(this, _details, 15, 126, 93, 15).Text = T.PHideDetails;
        _d.Place(this, _pause, 203, 126, 56, 15).Text = T.PPause;
        var cancel = _d.Button(this, T.PCancel, 277, 126, 50, 15);
        _d.Label(this, T.PConnHeader, 21, 143, 306, 9, ContentAlignment.TopCenter);
        _d.Place(this, _segments, 7, 153, 338, 10);
        _d.Place(this, _conns, 7, 168, 338, 79);

        _conns.View = View.Details;
        _conns.FullRowSelect = true;
        _conns.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _conns.Columns.Add(T.PColN, _d.X(20));
        _conns.Columns.Add(T.PColDownloaded, _d.X(70), HorizontalAlignment.Right);
        _conns.Columns.Add(T.PColInfo, _d.X(230));

        _details.Click += (_, _) => ToggleDetails();
        _pause.Click += (_, _) =>
        {
            if (_it.Status == ItemStatus.Downloading) _mgr.Stop(_it);
            else _mgr.Start(_it);
        };
        cancel.Click += (_, _) => { _mgr.Stop(_it); Close(); };

        UpdateFrom(it);
    }

    private TabPage BuildStatusPage()
    {
        var p = new TabPage(T.TabStatus) { UseVisualStyleBackColor = true };
        _d.Place(p, _fileUrl, 7, 4, 329, 9);
        _d.Label(p, T.PStatus, 7, 15, 40, 9);
        _d.Place(p, _status, 53, 15, 281, 9);
        _d.Label(p, T.PFileSize, 7, 28, 63, 9);
        _d.Place(p, _fileSize, 75, 28, 261, 9);
        _d.Label(p, T.PDownloaded, 7, 38, 60, 9);
        _d.Place(p, _downloaded, 75, 38, 261, 9);
        _d.Label(p, T.PRate, 7, 48, 63, 9);
        _d.Place(p, _rate, 75, 48, 261, 9);
        _d.Label(p, T.PTimeLeft, 7, 58, 63, 9);
        _d.Place(p, _timeLeft, 75, 58, 261, 9);
        _d.Label(p, T.PResume, 7, 68, 108, 9);
        _d.Place(p, _resume, 127, 68, 111, 9);
        return p;
    }

    private TabPage BuildLimiterPage()
    {
        var p = new TabPage(T.TabLimiter) { UseVisualStyleBackColor = true };
        _d.Label(p, T.PRate, 7, 7, 63, 9);
        _d.Place(p, _rate2, 75, 7, 202, 9);
        _d.Place(p, _useLimit, 7, 20, 154, 10).Text = T.LUse;
        _d.Place(p, _maxLabel, 7, 32, 170, 9).Text = T.LMax;
        _d.Place(p, _maxKBps, 7, 43, 51, 14);
        _d.Place(p, _unit, 64, 45, 65, 9).Text = T.LUnit;
        _d.Place(p, _rememberLimit, 7, 59, 226, 18).Text = T.LRemember;
        _d.Button(p, T.HideTab, 252, 64, 65, 14).Click += (_, _) => Hide();

        _useLimit.Checked = _it.LimitOn;
        _maxKBps.Value = Math.Clamp(_it.LimitKBps, 1, 10_000_000);
        SyncLimiterEnabled();
        _useLimit.CheckedChanged += (_, _) => { SyncLimiterEnabled(); ApplyLimit(); };
        _maxKBps.ValueChanged += (_, _) => ApplyLimit();
        return p;
    }

    private TabPage BuildCompletionPage()
    {
        var p = new TabPage(T.TabCompletion) { UseVisualStyleBackColor = true };
        var saveTo = _d.Label(p, T.CSaveTo + " " + _it.SaveDir, 7, 3, 316, 9);
        saveTo.AutoEllipsis = true;
        _d.Place(p, _showComplete, 7, 15, 169, 10).Text = T.CShowComplete;
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D }, 7, 27, 316, 1);
        _d.Label(p, T.CPower, 7, 30, 316, 9);
        _d.Place(p, new CheckBox { Enabled = false }, 7, 40, 9, 10);
        _d.Label(p, T.CHangUp, 18, 41, 225, 9).Enabled = false;
        _d.Place(p, _exitWhenDone, 7, 51, 9, 10);
        _d.Label(p, T.CExit, 18, 52, 225, 9);
        _d.Place(p, new CheckBox { Enabled = false }, 7, 62, 9, 10);
        _d.Label(p, T.CShutdown, 18, 63, 141, 9).Enabled = false;
        _d.Place(p, new ComboBox { Enabled = false, DropDownStyle = ComboBoxStyle.DropDownList }, 163, 64, 79, 30);
        _d.Place(p, new CheckBox { Enabled = false }, 20, 72, 9, 10);
        _d.Label(p, T.CForce, 31, 73, 127, 9).Enabled = false;
        _d.Button(p, T.HideTab, 252, 64, 65, 14).Click += (_, _) => Hide();

        _showComplete.Checked = _mgr.Store.Settings.ShowCompleteDialog;
        _showComplete.CheckedChanged += (_, _) => _mgr.Store.Settings.ShowCompleteDialog = _showComplete.Checked;
        _exitWhenDone.CheckedChanged += (_, _) => _it.ExitWhenDone = _exitWhenDone.Checked;
        return p;
    }

    private void SyncLimiterEnabled() => _maxLabel.Enabled = _maxKBps.Enabled = _unit.Enabled = _useLimit.Checked;

    private void ApplyLimit()
    {
        long kbps = (long)_maxKBps.Value;
        _it.Limiter?.SetRate(_useLimit.Checked ? kbps * 1024 : 0);   // 运行中即时生效
        // 勾选「暂停/继续时仍使用当前设置」才记到任务上；否则只影响本次下载
        if (_rememberLimit.Checked) { _it.LimitKBps = kbps; _it.LimitOn = _useLimit.Checked; }
    }

    private void ToggleDetails()
    {
        _detailsShown = !_detailsShown;
        _details.Text = _detailsShown ? T.PHideDetails : T.PShowDetails;
        ClientSize = new Size(ClientSize.Width, _d.Y(_detailsShown ? 250 : 145));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 原版：点右上角 × 只是隐藏进度窗口，下载继续
        if (e.CloseReason == CloseReason.UserClosing && _it.Status == ItemStatus.Downloading)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    public void UpdateFrom(DownloadItem it)
    {
        double pct = it.Percent;
        Text = it.Status switch
        {
            ItemStatus.Error => $"{T.StError} {it.DisplayName}",
            _ when it.Size > 0 || it.Snap is { TotalChunks: > 1 } => $"{pct:0}% {it.DisplayName}",
            _ => it.DisplayName,
        };

        _fileUrl.Text = it.Url;
        _status.Text = it.Status switch
        {
            ItemStatus.Downloading => it.Received > 0 ? T.PReceiving : T.PConnecting,
            ItemStatus.Error => it.Error ?? T.StError,
            ItemStatus.Complete => T.StComplete,
            _ => T.StStopped,
        };
        _fileSize.Text = it.Size > 0 ? Fmt.Size(it.Size) : T.PUnknown;
        _downloaded.Text = it.Size > 0 ? $"{Fmt.Size(it.Received)} ( {pct:F2} % )" : Fmt.Size(it.Received);
        _rate.Text = _rate2.Text = it.Status == ItemStatus.Downloading ? Fmt.Rate(it.Rate) : "";
        _timeLeft.Text = it.Status == ItemStatus.Downloading && it.Size > 0
            ? Fmt.TimeLeft(it.Size - it.Received, it.Rate) : T.PUnknown;
        _resume.Text = it.Snap is null ? T.PUnknown : it.Resumable ? T.PYes : T.PNo;
        _bar.Value = (int)Math.Clamp(pct * 10, 0, 1000);
        _pause.Text = it.Status == ItemStatus.Downloading ? T.PPause : T.PResumeBtn;
        _pause.Enabled = it.Status != ItemStatus.Complete;

        var chunks = it.Snap?.Chunks;
        _segments.Set(chunks, it.Size);
        UpdateConnections(chunks, it);
    }

    private void UpdateConnections(ChunkView[]? chunks, DownloadItem it)
    {
        int n = chunks?.Length ?? (it.Status == ItemStatus.Downloading ? 1 : 0);
        _conns.BeginUpdate();
        while (_conns.Items.Count > n) _conns.Items.RemoveAt(_conns.Items.Count - 1);
        while (_conns.Items.Count < n) _conns.Items.Add(new ListViewItem(new[] { "", "", "" }));
        for (int i = 0; i < n; i++)
        {
            var row = _conns.Items[i];
            row.SubItems[0].Text = (i + 1).ToString();
            if (chunks is null)
            {
                row.SubItems[1].Text = Fmt.Size(it.Received);
                row.SubItems[2].Text = it.Received > 0 ? T.PReceiving : T.PConnecting;
                continue;
            }
            var c = chunks[i];
            row.SubItems[1].Text = Fmt.Size(c.Received);
            row.SubItems[2].Text = c.State switch
            {
                ChunkState.Done => T.StComplete,
                ChunkState.Active => c.Received > 0 ? T.PReceiving : T.PConnecting,
                ChunkState.Failed => T.StError,
                _ => it.Status == ItemStatus.Downloading ? "" : T.StStopped,
            };
        }
        _conns.EndUpdate();
    }
}

/// <summary>原版的分段条：每段从起始位置开始按已下载量填充。</summary>
internal sealed class SegmentBar : Control
{
    private ChunkView[]? _chunks;
    private long _total;

    public SegmentBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public void Set(ChunkView[]? chunks, long total)
    {
        _chunks = chunks;
        _total = total;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = ClientRectangle;
        g.FillRectangle(SystemBrushes.Window, r);
        var inner = Rectangle.Inflate(r, -1, -1);
        if (_chunks is { Length: > 0 } && _total > 0)
        {
            using var br = new LinearGradientBrush(inner, Color.FromArgb(70, 140, 235), Color.FromArgb(0, 70, 170), LinearGradientMode.Vertical);
            foreach (var c in _chunks)
            {
                float x0 = inner.X + (float)c.Start / _total * inner.Width;
                float x1 = inner.X + (float)(c.Start + c.Received) / _total * inner.Width;
                if (x1 > x0) g.FillRectangle(br, x0, inner.Y, Math.Max(1, x1 - x0), inner.Height);
                // 段起点标记
                g.DrawLine(Pens.DarkRed, x0, inner.Y, x0, inner.Bottom - 1);
            }
        }
        ControlPaint.DrawBorder3D(g, r, Border3DStyle.SunkenOuter);
    }
}
