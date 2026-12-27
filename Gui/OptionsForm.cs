// 「选项」配置窗口：对应原版 IDD 139 (常规) / 143 (保存到) / 下载 / 141 (连接) / 140 (代理服务器) / 145 (站点登录)。

using System.Drawing;
using System.Net;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BoltDL.Gui;

internal sealed class OptionsForm : Form
{
    private readonly Settings _s;
    private readonly Dlu _d = Dlu.Default;

    // 常规 (IDD 139)
    private readonly CheckBox _chkStartup = new();
    private readonly CheckBox _chkClipboard = new();
    private readonly CheckedListBox _browsers = new() { CheckOnClick = true };

    // 保存到 (IDD 143)
    private readonly ComboBox _cbCat = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _lblCatExt = new();
    private readonly TextBox _txtCatExt = new();
    private readonly Label _lblCatDir = new();
    private readonly TextBox _txtCatDir = new();
    private readonly TextBox _txtTempDir = new();
    private readonly Dictionary<string, string> _editDirs = new();
    private readonly Dictionary<string, string> _editExts = new();
    private string _currentCat = T.CatGeneral;

    // 下载
    private readonly CheckBox _chkShowComplete = new();
    private readonly CheckBox _chkConfirmDelete = new();
    private readonly CheckBox _chkLimitStartup = new();
    private readonly NumericUpDown _numGlobalLimit = new() { Minimum = 1, Maximum = 10_000_000, TextAlign = HorizontalAlignment.Right };

    // 连接 (IDD 141)
    private readonly ComboBox _cbMaxConn = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _numRetries = new() { Minimum = 0, Maximum = 99, TextAlign = HorizontalAlignment.Right };

    // 代理服务器 (IDD 140)
    private readonly RadioButton _rbNoProxy = new();
    private readonly RadioButton _rbSysProxy = new();
    private readonly RadioButton _rbManualProxy = new();
    private readonly TextBox _txtProxyHost = new();
    private readonly NumericUpDown _numProxyPort = new() { Minimum = 1, Maximum = 65535 };
    private readonly TextBox _txtProxyUser = new();
    private readonly TextBox _txtProxyPass = new() { UseSystemPasswordChar = true };

    // 站点登录 (IDD 145)
    private readonly ListView _lvLogins = new() { View = View.Details, FullRowSelect = true, GridLines = true };
    private readonly List<SiteLogin> _editLogins = new();

    public OptionsForm(Settings settings)
    {
        _s = settings;
        _s.EnsureDefaults();
        foreach (var kv in _s.CategoryDirs) _editDirs[kv.Key] = kv.Value;
        foreach (var kv in _s.CategoryExts) _editExts[kv.Key] = kv.Value;
        foreach (var lg in _s.SiteLogins) _editLogins.Add(new SiteLogin { Server = lg.Server, User = lg.User, Password = lg.Password });

        _d.Setup(this, T.OptTitle, 284, 302);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        var tabs = new TabControl { Font = Dlu.DialogFont };
        _d.Place(this, tabs, 6, 6, 272, 268);

        tabs.TabPages.Add(BuildGeneralTab());
        tabs.TabPages.Add(BuildSaveToTab());
        tabs.TabPages.Add(BuildDownloadsTab());
        tabs.TabPages.Add(BuildConnectionTab());
        tabs.TabPages.Add(BuildProxyTab());
        tabs.TabPages.Add(BuildSiteLoginsTab());

        var ok = _d.Button(this, "确定", 168, 280, 52, 15);
        var cancel = _d.Button(this, "取消", 226, 280, 52, 15);
        AcceptButton = ok;
        CancelButton = cancel;

        ok.Click += (_, _) =>
        {
            SaveCurrentCatEdits();
            ApplyToSettings();
            DialogResult = DialogResult.OK;
            Close();
        };
        cancel.Click += (_, _) => Close();
    }

    // ── 1. 常规 (IDD 139) ──
    private TabPage BuildGeneralTab()
    {
        var p = new TabPage(T.OptTabGeneral) { BackColor = SystemColors.Window };
        _d.Label(p, "浏览器 / 系统集成", 10, 8, 240, 11);
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 10, 21, 246, 1);

        _d.Label(p, T.OptAdvIntegration, 10, 27, 185, 10);
        _chkStartup.Text = T.OptLaunchStartup;
        _chkStartup.Checked = _s.LaunchOnStartup;
        _d.Place(p, _chkStartup, 12, 44, 240, 12);

        _chkClipboard.Text = T.OptMonitorClip;
        _chkClipboard.Checked = _s.MonitorClipboard;
        _d.Place(p, _chkClipboard, 12, 60, 244, 12);

        var grp = _d.Place(p, new GroupBox { Text = T.OptCaptureBrowsers }, 8, 80, 250, 115);
        _browsers.Items.Add("Google Chrome", true);
        _browsers.Items.Add("Microsoft Edge", true);
        _browsers.Items.Add("Brave Browser", true);
        _browsers.Items.Add("Chromium", true);
        _d.Place(p, _browsers, 16, 95, 234, 88);
        _browsers.BringToFront();
        _ = grp;

        _d.Label(p, "提示：在浏览器中按住 Alt 键点击链接可临时跳过 BoltDL 接管。", 10, 204, 246, 24);
        return p;
    }

    // ── 2. 保存到 (IDD 143) ──
    private TabPage BuildSaveToTab()
    {
        var p = new TabPage(T.OptTabSaveTo) { BackColor = SystemColors.Window };
        _d.Label(p, "分类、文件类型与默认保存文件夹", 10, 8, 240, 11);
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 10, 21, 246, 1);

        var grpCat = _d.Place(p, new GroupBox { Text = "分类设置" }, 8, 28, 250, 132);
        _d.Label(p, "分类", 16, 42, 100, 10).BringToFront();
        _cbCat.Items.AddRange(Categories.Names);
        _d.Place(p, _cbCat, 16, 54, 145, 20).BringToFront();

        _d.Place(p, _lblCatExt, 16, 76, 234, 10).BringToFront();
        _d.Place(p, _txtCatExt, 16, 88, 234, 14).BringToFront();

        _d.Place(p, _lblCatDir, 16, 108, 234, 10).BringToFront();
        _d.Place(p, _txtCatDir, 16, 120, 180, 14).BringToFront();
        var btnBrowseCat = _d.Button(p, "浏览...", 200, 120, 50, 14);
        btnBrowseCat.BringToFront();
        btnBrowseCat.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _txtCatDir.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK) _txtCatDir.Text = dlg.SelectedPath;
        };
        _ = grpCat;

        var grpTemp = _d.Place(p, new GroupBox { Text = T.OptTempDir }, 8, 168, 250, 72);
        _txtTempDir.Text = _s.TempDir;
        _d.Place(p, _txtTempDir, 16, 184, 180, 14).BringToFront();
        var btnBrowseTemp = _d.Button(p, "浏览...", 200, 184, 50, 14);
        btnBrowseTemp.BringToFront();
        btnBrowseTemp.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _txtTempDir.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK) _txtTempDir.Text = dlg.SelectedPath;
        };
        _d.Label(p, "临时文件夹用于在多线程分段下载期间存放文件数据及断点状态。", 16, 204, 234, 30).BringToFront();
        _ = grpTemp;

        _cbCat.SelectedItem = T.CatGeneral;
        LoadCatFields(T.CatGeneral);
        _cbCat.SelectedIndexChanged += (_, _) =>
        {
            SaveCurrentCatEdits();
            _currentCat = _cbCat.SelectedItem as string ?? T.CatGeneral;
            LoadCatFields(_currentCat);
        };
        return p;
    }

    private void LoadCatFields(string cat)
    {
        _lblCatExt.Text = $"自动归入“{cat}”分类的文件扩展名（空格分隔）：";
        _lblCatDir.Text = $"“{cat}”分类的默认下载目录：";
        _txtCatExt.Enabled = cat != T.CatGeneral;
        _txtCatExt.Text = cat == T.CatGeneral
            ? "（其余未匹配扩展名的文件均归入常规分类）"
            : (_editExts.TryGetValue(cat, out var exts) ? exts : Categories.DefaultExts(cat));
        _txtCatDir.Text = _editDirs.TryGetValue(cat, out var dir) ? dir : Categories.DefaultDir(cat);
    }

    private void SaveCurrentCatEdits()
    {
        if (string.IsNullOrEmpty(_currentCat)) return;
        if (_currentCat != T.CatGeneral)
            _editExts[_currentCat] = _txtCatExt.Text.Trim();
        if (!string.IsNullOrWhiteSpace(_txtCatDir.Text))
            _editDirs[_currentCat] = _txtCatDir.Text.Trim();
    }

    // ── 3. 下载 ──
    private TabPage BuildDownloadsTab()
    {
        var p = new TabPage(T.OptTabDownloads) { BackColor = SystemColors.Window };
        _d.Label(p, "下载对话框与行为设置", 10, 8, 240, 11);
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 10, 21, 246, 1);

        _chkShowComplete.Text = "下载完成后显示“下载完成”对话框";
        _chkShowComplete.Checked = _s.ShowCompleteDialog;
        _d.Place(p, _chkShowComplete, 14, 34, 240, 12);

        _chkConfirmDelete.Text = "从列表中删除下载任务时显示确认提示";
        _chkConfirmDelete.Checked = _s.ConfirmDelete;
        _d.Place(p, _chkConfirmDelete, 14, 54, 240, 12);

        var grpLim = _d.Place(p, new GroupBox { Text = "速度限制默认设置" }, 8, 82, 250, 74);
        _chkLimitStartup.Text = "BoltDL 启动时自动启用全局速度限制";
        _chkLimitStartup.Checked = _s.LimitOnStartup;
        _d.Place(p, _chkLimitStartup, 16, 100, 230, 12).BringToFront();

        _d.Label(p, "单个文件的最大下载速度：", 16, 124, 125, 10).BringToFront();
        _numGlobalLimit.Value = Math.Clamp(_s.GlobalLimitKBps, 1, 10_000_000);
        _d.Place(p, _numGlobalLimit, 142, 121, 50, 14).BringToFront();
        _d.Label(p, "KB/秒", 198, 124, 45, 10).BringToFront();
        _ = grpLim;

        return p;
    }

    // ── 4. 连接 (IDD 141) ──
    private TabPage BuildConnectionTab()
    {
        var p = new TabPage(T.OptTabConnection) { BackColor = SystemColors.Window };
        _d.Label(p, "连接数与重试限制", 10, 8, 240, 11);
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 10, 21, 246, 1);

        var grpConn = _d.Place(p, new GroupBox { Text = "最大连接数" }, 8, 30, 250, 80);
        _d.Label(p, T.OptDefaultMaxConn + "：", 16, 48, 130, 10).BringToFront();
        foreach (int n in new[] { 1, 2, 4, 8, 16, 24, 32 }) _cbMaxConn.Items.Add(n);
        _cbMaxConn.SelectedItem = _cbMaxConn.Items.Contains(_s.DefaultConnections) ? _s.DefaultConnections : 8;
        _d.Place(p, _cbMaxConn, 152, 45, 65, 20).BringToFront();

        _d.Label(p, T.SchRetries, 16, 76, 150, 10).BringToFront();
        _numRetries.Value = Math.Clamp(_s.DefaultRetries, 0, 99);
        _d.Place(p, _numRetries, 172, 73, 45, 14).BringToFront();
        _ = grpConn;

        _d.Label(p, "说明：提高分段连接数可显著提升支持 Range 分段协议的服务器下载速度。", 12, 122, 244, 30);
        return p;
    }

    // ── 5. 代理服务器 (IDD 140) ──
    private TabPage BuildProxyTab()
    {
        var p = new TabPage(T.OptTabProxy) { BackColor = SystemColors.Window };
        _d.Label(p, "代理服务器 / Socks 配置", 10, 8, 170, 11);
        var btnGetSys = _d.Button(p, "获取系统设置", 188, 5, 68, 14);
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 10, 22, 246, 1);

        _rbNoProxy.Text = "不使用代理服务器";
        _rbSysProxy.Text = "使用系统代理设置";
        _rbManualProxy.Text = "手动配置 HTTP / HTTPS 代理服务器";
        _d.Place(p, _rbNoProxy, 12, 32, 230, 12);
        _d.Place(p, _rbSysProxy, 12, 50, 230, 12);
        _d.Place(p, _rbManualProxy, 12, 68, 230, 12);

        var grpMan = _d.Place(p, new GroupBox { Text = "手动代理参数" }, 8, 88, 250, 90);
        _d.Label(p, "代理服务器地址", 16, 104, 110, 10).BringToFront();
        _d.Label(p, "端口", 160, 104, 50, 10).BringToFront();
        _txtProxyHost.Text = _s.ProxyAddress;
        _numProxyPort.Value = Math.Clamp(_s.ProxyPort, 1, 65535);
        _d.Place(p, _txtProxyHost, 16, 116, 136, 14).BringToFront();
        _d.Place(p, _numProxyPort, 160, 116, 55, 14).BringToFront();

        _d.Label(p, "用户名（可选）", 16, 138, 100, 10).BringToFront();
        _d.Label(p, "密码（可选）", 136, 138, 100, 10).BringToFront();
        _txtProxyUser.Text = _s.ProxyUser;
        _txtProxyPass.Text = _s.ProxyPassword;
        _d.Place(p, _txtProxyUser, 16, 150, 110, 14).BringToFront();
        _d.Place(p, _txtProxyPass, 136, 150, 110, 14).BringToFront();
        _ = grpMan;

        void UpdateProxyInputs()
        {
            bool man = _rbManualProxy.Checked;
            _txtProxyHost.Enabled = _numProxyPort.Enabled = _txtProxyUser.Enabled = _txtProxyPass.Enabled = man;
        }
        _rbNoProxy.CheckedChanged += (_, _) => UpdateProxyInputs();
        _rbSysProxy.CheckedChanged += (_, _) => UpdateProxyInputs();
        _rbManualProxy.CheckedChanged += (_, _) => UpdateProxyInputs();

        if (_s.ProxyMode == 0) _rbNoProxy.Checked = true;
        else if (_s.ProxyMode == 2) _rbManualProxy.Checked = true;
        else _rbSysProxy.Checked = true;
        UpdateProxyInputs();

        btnGetSys.Click += (_, _) =>
        {
            try
            {
                var u = WebRequest.GetSystemWebProxy().GetProxy(new Uri("https://www.example.com"));
                if (u is not null && u.Host != "www.example.com")
                {
                    _txtProxyHost.Text = u.Host;
                    if (u.Port > 0) _numProxyPort.Value = u.Port;
                    _rbManualProxy.Checked = true;
                }
                else
                {
                    _rbSysProxy.Checked = true;
                }
            }
            catch { }
        };
        return p;
    }

    // ── 6. 站点登录 (IDD 145) ──
    private TabPage BuildSiteLoginsTab()
    {
        var p = new TabPage(T.OptTabSiteLogins) { BackColor = SystemColors.Window };
        _d.Label(p, "服务器 / 站点的用户名与密码", 10, 8, 240, 11);
        _d.Place(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 10, 21, 246, 1);

        _lvLogins.Columns.Add("站点 / 服务器", _d.X(130));
        _lvLogins.Columns.Add("用户名", _d.X(100));
        _d.Place(p, _lvLogins, 8, 28, 250, 172);
        RefreshLoginsList();

        var btnNew = _d.Button(p, "新建...", 12, 206, 52, 14);
        var btnDel = _d.Button(p, "删除", 72, 206, 52, 14);
        btnNew.Click += (_, _) =>
        {
            using var dlg = new SiteLoginEditForm();
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _editLogins.Add(new SiteLogin { Server = dlg.Server, User = dlg.User, Password = dlg.Password });
            RefreshLoginsList();
        };
        btnDel.Click += (_, _) =>
        {
            if (_lvLogins.SelectedIndices.Count == 0) return;
            int idx = _lvLogins.SelectedIndices[0];
            if (idx >= 0 && idx < _editLogins.Count) _editLogins.RemoveAt(idx);
            RefreshLoginsList();
        };
        return p;
    }

    private void RefreshLoginsList()
    {
        _lvLogins.Items.Clear();
        foreach (var lg in _editLogins)
            _lvLogins.Items.Add(new ListViewItem(new[] { lg.Server, lg.User }));
    }

    private void ApplyToSettings()
    {
        _s.LaunchOnStartup = _chkStartup.Checked;
        _s.MonitorClipboard = _chkClipboard.Checked;
        _s.ShowCompleteDialog = _chkShowComplete.Checked;
        _s.ConfirmDelete = _chkConfirmDelete.Checked;
        _s.LimitOnStartup = _chkLimitStartup.Checked;
        _s.GlobalLimitKBps = (long)_numGlobalLimit.Value;
        _s.DefaultConnections = _cbMaxConn.SelectedItem is int c ? c : 8;
        _s.DefaultRetries = (int)_numRetries.Value;
        if (!string.IsNullOrWhiteSpace(_txtTempDir.Text))
            _s.TempDir = _txtTempDir.Text.Trim();

        _s.ProxyMode = _rbNoProxy.Checked ? 0 : _rbManualProxy.Checked ? 2 : 1;
        _s.ProxyAddress = _txtProxyHost.Text.Trim();
        _s.ProxyPort = (int)_numProxyPort.Value;
        _s.ProxyUser = _txtProxyUser.Text.Trim();
        _s.ProxyPassword = _txtProxyPass.Text;

        _s.CategoryDirs.Clear();
        foreach (var kv in _editDirs) _s.CategoryDirs[kv.Key] = kv.Value;
        _s.CategoryExts.Clear();
        foreach (var kv in _editExts) _s.CategoryExts[kv.Key] = kv.Value;

        _s.SiteLogins.Clear();
        _s.SiteLogins.AddRange(_editLogins);

        ApplyStartupRegistry(_s.LaunchOnStartup);
    }

    private static void ApplyStartupRegistry(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue("BoltDL", $"\"{exe}\" --background");
            }
            else
            {
                key.DeleteValue("BoltDL", throwOnMissingValue: false);
            }
        }
        catch { }
    }
}

/// <summary>新建站点登录对话框（对应原版 IDD 146，300×94 DLU）。</summary>
internal sealed class SiteLoginEditForm : Form
{
    private readonly TextBox _srv = new();
    private readonly TextBox _usr = new();
    private readonly TextBox _pwd = new() { UseSystemPasswordChar = true };

    public string Server => _srv.Text.Trim();
    public string User => _usr.Text.Trim();
    public string Password => _pwd.Text;

    public SiteLoginEditForm()
    {
        var d = Dlu.Default;
        d.Setup(this, "站点登录", 280, 92);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        d.Label(this, "服务器 / 路径 (如 http://example.com)：", 8, 8, 260, 10);
        d.Place(this, _srv, 8, 20, 264, 14);
        d.Label(this, "用户名：", 8, 42, 120, 10);
        d.Label(this, "密码：", 144, 42, 120, 10);
        d.Place(this, _usr, 8, 54, 126, 14);
        d.Place(this, _pwd, 144, 54, 128, 14);

        var ok = d.Button(this, "确定", 162, 73, 52, 14);
        var cancel = d.Button(this, "取消", 220, 73, 52, 14);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            if (Server.Length == 0 || User.Length == 0) { _srv.Focus(); return; }
            DialogResult = DialogResult.OK;
            Close();
        };
        cancel.Click += (_, _) => Close();
    }
}
