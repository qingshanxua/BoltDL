// 「下载文件信息」：对应原版 IDD 130（380×128 DLU）。浏览器捕获到下载或「新建任务」后弹出。
//
//   Static 1277 (  5,  5  54x10) URL          Edit     1007 ( 64,  3 244x14)
//   Static 1297 (  5, 22  54x10) 分类         ComboBox 1209 ( 64, 22 116x64)  Button 1697 (183, 21 16x14) "+"
//   Static 1296 (  5, 41  54x10) 另存为       ComboBox 1008 ( 64, 39 223x86)  Button 1608 (292, 39 16x14) "..."
//   Button(组框) 1817 ( 64, 56 244x32)  CheckBox 1609 ( 69, 55 153x10)  Edit 1815 ( 69, 69 232x14)
//   Static 1298 (  5, 93  54x10) 描述         Edit     1009 ( 64, 91 244x14)
//   Static 1101 (311, 57  64x10) 文件大小     Static   1094 (333, 28  20x20) 文件图标
//   Button 1004 ( 64,110 74x14) 稍后下载  Button 1006 (149,110 74x14) 开始下载  Button 2 (234,110 74x14) 取消

using System.Drawing;
using System.Windows.Forms;
using BoltDL.Dl;
using BoltDL.Http;

namespace BoltDL.Gui;

internal sealed class FileInfoForm : Form
{
    private readonly AddRequest _req;
    private readonly Settings _settings;
    private readonly TextBox _url = new() { ReadOnly = true };
    private readonly ComboBox _cat = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _saveAs = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly CheckBox _remember = new();
    private readonly TextBox _catDir = new() { ReadOnly = true };
    private readonly TextBox _desc = new();
    private readonly Label _size = new();
    private readonly PictureBox _icon = new() { SizeMode = PictureBoxSizeMode.CenterImage };
    private bool _userEditedPath;
    private string _name;

    public DownloadItem? Result { get; private set; }
    public bool StartNow { get; private set; }

    public FileInfoForm(AddRequest req, Settings settings)
    {
        _req = req;
        _settings = settings;
        var d = Dlu.Default;
        d.Setup(this, T.InfoTitle, 380, 128);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;   // 原版这个窗口会压在浏览器之上

        d.Label(this, T.InfoUrl, 5, 5, 54, 10, ContentAlignment.TopRight);
        d.Place(this, _url, 64, 3, 244, 14);
        d.Label(this, T.InfoCategory, 5, 22, 54, 10, ContentAlignment.TopRight);
        d.Place(this, _cat, 64, 22, 116, 64);
        d.Button(this, "+", 183, 21, 16, 14).Enabled = false;
        d.Label(this, T.InfoSaveAs, 5, 41, 54, 10, ContentAlignment.TopRight);
        d.Place(this, _saveAs, 64, 39, 223, 86);
        var browse = d.Button(this, "...", 292, 39, 16, 14);
        var grp = d.Place(this, new GroupBox { Text = "" }, 64, 56, 244, 32);
        d.Place(this, _remember, 69, 55, 153, 10);
        _remember.BringToFront();
        d.Place(this, _catDir, 69, 69, 232, 14);
        _catDir.BringToFront();
        d.Label(this, T.InfoDesc, 5, 93, 54, 10, ContentAlignment.TopRight);
        d.Place(this, _desc, 64, 91, 244, 14);
        d.Place(this, _size, 311, 57, 64, 10);
        _size.TextAlign = ContentAlignment.TopCenter;
        d.Place(this, _icon, 333, 28, 20, 20);
        var later = d.Button(this, T.InfoLater, 64, 110, 74, 14);
        var start = d.Button(this, T.InfoStart, 149, 110, 74, 14);
        var cancel = d.Button(this, T.Cancel, 234, 110, 74, 14);
        AcceptButton = start;
        CancelButton = cancel;
        _ = grp;

        _url.Text = req.Url;
        _name = req.FileName ?? Fmt.NameFromUrl(req.Url);
        if (HlsPlaylist.LooksLikeHls(req.Url, null)) _name = Path.ChangeExtension(_name, ".ts");
        _cat.Items.AddRange(Categories.Names);
        SetCategory(Categories.Classify(_name, _settings), updatePath: req.Dir is null);
        if (req.Dir is not null) _saveAs.Text = Path.Combine(req.Dir, _name);
        UpdateIcon();

        _cat.SelectedIndexChanged += (_, _) =>
        {
            UpdateRememberText();
            if (!_userEditedPath) _saveAs.Text = Path.Combine(DirFor(SelectedCategory), _name);
        };
        _saveAs.TextUpdate += (_, _) => _userEditedPath = true;
        browse.Click += (_, _) => Browse();
        later.Click += (_, _) => Finish(start: false);
        start.Click += (_, _) => Finish(start: true);
        cancel.Click += (_, _) => Close();

        _size.Text = "";
        Shown += (_, _) => ProbeAsync();
    }

    private string SelectedCategory => _cat.SelectedItem as string ?? T.CatGeneral;

    private string DirFor(string cat) =>
        _settings.CategoryDirs.TryGetValue(cat, out var d) ? d : Categories.DefaultDir(cat);

    private void SetCategory(string cat, bool updatePath)
    {
        _cat.SelectedItem = cat;
        UpdateRememberText();
        if (updatePath) _saveAs.Text = Path.Combine(DirFor(cat), _name);
    }

    private void UpdateRememberText()
    {
        _remember.Text = string.Format(T.InfoRemember, SelectedCategory);
        _catDir.Text = DirFor(SelectedCategory);
    }

    private void UpdateIcon() => _icon.Image = Icons.ForExtension(Path.GetExtension(_name), large: true);

    /// <summary>后台探测文件名与大小（原版在此窗口里显示大小）。</summary>
    private void ProbeAsync()
    {
        var req = _req;
        Task.Run(() =>
        {
            try
            {
                if (HlsPlaylist.LooksLikeHls(req.Url, null)) return (null, (long?)null);
                var p = HttpProbe.Probe(req.Url, 15000, new HttpProbe.ReqHeaders(req.UserAgent, req.Referer, req.Cookie));
                return (req.FileName is null ? DownloadEngine.GuessName(p.FinalUrl, p, req.Url) : null, p.ContentLength);
            }
            catch { return ((string?)null, (long?)null); }
        }).ContinueWith(t =>
        {
            if (IsDisposed) return;
            var (name, size) = t.Result;
            if (size is > 0) _size.Text = Fmt.Size(size.Value);
            if (name is not null && name != _name && !_userEditedPath)
            {
                _name = name;
                SetCategory(Categories.Classify(name, _settings), updatePath: _req.Dir is null);
                if (_req.Dir is not null) _saveAs.Text = Path.Combine(_req.Dir, _name);
                UpdateIcon();
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Browse()
    {
        using var dlg = new SaveFileDialog
        {
            FileName = Path.GetFileName(_saveAs.Text),
            InitialDirectory = Path.GetDirectoryName(_saveAs.Text),
            OverwritePrompt = false,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _saveAs.Text = dlg.FileName;
        _userEditedPath = true;
    }

    private void Finish(bool start)
    {
        string full = _saveAs.Text.Trim();
        if (full.Length == 0 || Path.GetFileName(full).Length == 0) { _saveAs.Focus(); return; }
        string dir = Path.GetDirectoryName(full) ?? DirFor(SelectedCategory);
        if (_remember.Checked) _settings.CategoryDirs[SelectedCategory] = dir;

        Result = new DownloadItem
        {
            Url = _req.Url, Referer = _req.Referer, Cookie = _req.Cookie, UserAgent = _req.UserAgent,
            FileName = Path.GetFileName(full), SaveDir = dir,
            Category = SelectedCategory, Description = _desc.Text,
            Status = start ? ItemStatus.Paused : ItemStatus.Queued,
            QueueName = T.CatMainQueue,
            Temp = _req.Temp, ShowWindows = _req.ShowWindow,
            Connections = _req.Connections ?? _settings.DefaultConnections,
            MaxRetries = _settings.DefaultRetries,
            LimitOn = _req.LimitKBps is > 0, LimitKBps = _req.LimitKBps is > 0 ? _req.LimitKBps.Value : 256,
        };
        StartNow = start;
        Close();
    }
}
