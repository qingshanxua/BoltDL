// 其余对话框，坐标均取自原版资源模板（标准 DLU 布局坐标）。

using System.Drawing;
using System.Windows.Forms;

namespace BoltDL.Gui;

/// <summary>「下载完成」：原版 IDD 286（303×132 DLU）。</summary>
internal sealed class CompleteForm : Form
{
    public CompleteForm(DownloadItem it, Settings settings)
    {
        var d = Dlu.Default;
        d.Setup(this, T.DoneTitle, 303, 132);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;

        //   Static #276 (  7,  7  21x20) 图标     Static 1301 ( 34,  7 262x32) 文字
        d.Place(this, new PictureBox { Image = Icons.ForExtension(Path.GetExtension(it.DisplayName), large: true),
            SizeMode = PictureBoxSizeMode.CenterImage }, 7, 7, 21, 20);
        d.Label(this, T.DoneText + "\n" + string.Format(T.DoneBytes, Fmt.Size(it.Size), it.Size), 34, 7, 262, 32);
        //   Static 1610 (7,38 289x9) 地址          Edit 1603 (7,48 289x14)
        //   Static 1611 (7,66 289x9) 文件另存为    Edit 1040 (7,76 289x14)
        d.Label(this, T.DoneAddress, 7, 38, 289, 9);
        d.Place(this, new TextBox { Text = it.Url, ReadOnly = true }, 7, 48, 289, 14);
        d.Label(this, T.DoneSavedAs, 7, 66, 289, 9);
        d.Place(this, new TextBox { Text = it.SavePath, ReadOnly = true }, 7, 76, 289, 14);
        //   Button 1164 (7,96) 打开  1639 (76,96) 打开方式  1606 (145,96) 打开文件夹  1079 (235,96) 关闭
        d.Button(this, T.DoneOpen, 7, 96, 61, 14).Click += (_, _) => { MainForm.OpenFile(it); Close(); };
        d.Button(this, T.DoneOpenWith, 76, 96, 61, 14).Click += (_, _) => { MainForm.OpenWith(it); Close(); };
        d.Button(this, T.DoneOpenFolder, 145, 96, 61, 14).Click += (_, _) => { MainForm.OpenFolder(it); Close(); };
        var close = d.Button(this, T.DoneClose, 235, 96, 61, 14);
        close.Click += (_, _) => Close();
        CancelButton = close;
        //   CheckBox 1607 (16,117 238x10) 不再显示该对话框
        var dont = d.Place(this, new CheckBox { Text = T.DoneDontShow }, 16, 117, 238, 10);
        dont.CheckedChanged += (_, _) => settings.ShowCompleteDialog = !dont.Checked;
    }
}

/// <summary>「新建任务」地址输入：原版 IDD 135「Enter new address to download」（373×57 DLU）。</summary>
internal sealed class AddUrlForm : Form
{
    private readonly ComboBox _addr = new() { DropDownStyle = ComboBoxStyle.DropDown };
    public string Url => _addr.Text.Trim();

    public AddUrlForm()
    {
        var d = Dlu.Default;
        d.Setup(this, T.AddTitle, 373, 57);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        //   Static 1617 (8,9 35x9) 地址      ComboBox 1007 (45,7 264x153)
        d.Label(this, T.AddAddress, 8, 9, 35, 9);
        d.Place(this, _addr, 45, 7, 264, 153);
        //   组框 1834 (7,24 302x29)  CheckBox 1182 (13,24 70x8) 使用授权
        //   Static 1184 (13,36 60x9) 用户名  Edit 1033 (77,34 78x14)  Static 1186 (160,36 64x9) 密码  Edit 1041 (228,34 75x14)
        d.Place(this, new GroupBox { Text = "" }, 7, 24, 302, 29);
        var auth = d.Place(this, new CheckBox { Text = T.AddAuth, Enabled = false }, 13, 24, 70, 8);
        auth.BringToFront();
        foreach (Control c in new Control[]
        {
            d.Label(this, T.AddLogin, 13, 36, 60, 9, ContentAlignment.TopRight),
            d.Place(this, new TextBox(), 77, 34, 78, 14),
            d.Label(this, T.AddPassword, 160, 36, 64, 9, ContentAlignment.TopRight),
            d.Place(this, new TextBox { UseSystemPasswordChar = true }, 228, 34, 75, 14),
        })
        {
            c.Enabled = false;   // 引擎尚未实现 HTTP 授权，原样显示但置灰
            c.BringToFront();
        }
        //   Button 1022 (316,7 50x13) 确定   Button 1080 (316,24 50x14) 取消
        var ok = d.Button(this, T.Ok, 316, 7, 50, 13);
        var cancel = d.Button(this, T.Cancel, 316, 24, 50, 14);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            if (Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
            { DialogResult = DialogResult.OK; Close(); }
            else _addr.Focus();
        };
        cancel.Click += (_, _) => Close();

        // 原版：剪贴板里是链接时自动填入
        try
        {
            var clip = Clipboard.GetText().Trim();
            if (clip.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                clip.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                _addr.Text = clip;
        }
        catch { }
    }
}

/// <summary>「限速设置」：原版 IDD 337「Speed Limiter settings」（302×89 DLU）。</summary>
internal sealed class LimitSettingsForm : Form
{
    private readonly NumericUpDown _kbps = new() { Minimum = 1, Maximum = 10_000_000, TextAlign = HorizontalAlignment.Right };
    private readonly CheckBox _startup = new();
    public long KBps => (long)_kbps.Value;
    public bool OnStartup => _startup.Checked;

    public LimitSettingsForm(long kbps, bool onStartup)
    {
        var d = Dlu.Default;
        d.Setup(this, "限速设置", 302, 89);   // 337
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        //   Static 1708 (7,7 170x9, 右对齐) 单个文件的最大下载速度   Edit 1660 (183,4 33x14)   Static 1709 (224,7 65x9) KB/秒
        d.Label(this, "单个文件的最大下载速度", 7, 7, 170, 9, ContentAlignment.TopRight);
        d.Place(this, _kbps, 183, 4, 33, 14);
        d.Label(this, T.LUnit, 224, 7, 65, 9);
        //   Static 1710 (7,23 288x26) 提示       CheckBox 1704 (7,52 288x10)
        d.Label(this, "请注意：当速度被限制得太低时，网络服务器可能会断开连接！因此，我们不推荐针对不支持“续传”功能的服务器使用限速功能。", 7, 23, 288, 26);
        d.Place(this, _startup, 7, 52, 288, 10).Text = "BoltDL 启动时自动启用限速功能";
        //   Button 1 (189,68 50x14) 确定   Button 2 (245,68 50x14) 取消
        var ok = d.Button(this, "确定", 189, 68, 50, 14);
        var cancel = d.Button(this, "取消", 245, 68, 50, 14);
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = ok;
        CancelButton = cancel;

        _kbps.Value = Math.Clamp(kbps, 1, 10_000_000);
        _startup.Checked = onStartup;
    }
}

/// <summary>删除确认：全部已完成 → IDD 338（278×86）；含未完成 → IDD 339（249×74）。</summary>
internal sealed class ConfirmDeleteForm : Form
{
    private readonly CheckBox _files = new();
    private readonly CheckBox _dont = new();
    public bool DeleteFiles => _files.Checked;
    public bool DontShowAgain => _dont.Checked;

    public ConfirmDeleteForm(bool allComplete)
    {
        var d = Dlu.Default;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Button yes, no;

        if (allComplete)
        {
            d.Setup(this, "确认删除下载任务", 278, 86);
            //   Static 1715 (7,6 264x18)  CheckBox 1713 (12,26 259x18)  CheckBox 1654 (12,47 247x10)
            //   Button 1163 (76,65 50x14) 确定   Button 1202 (151,65 50x14) 取消
            d.Label(this, "您确定要从 BoltDL 下载列表中移除选中的任务吗？", 7, 6, 264, 18);
            d.Place(this, _files, 12, 26, 259, 18).Text = "同时删除硬盘上相应的文件。[小心使用，防止误删]";
            d.Place(this, _dont, 12, 47, 247, 10).Text = "不再显示该对话框";
            yes = d.Button(this, "确定", 76, 65, 50, 14);
            no = d.Button(this, "取消", 151, 65, 50, 14);
        }
        else
        {
            d.Setup(this, "确认删除下载任务", 249, 74);
            //   Static 1716 (7,7 235x27)  Button 1163 (62,38) 确定  Button 1202 (137,38) 取消  CheckBox 1654 (16,57 220x10)
            d.Label(this, "选中的任务尚未完成。您确定要从 BoltDL 下载列表中移除它们吗？", 7, 7, 235, 27);
            yes = d.Button(this, "确定", 62, 38, 50, 14);
            no = d.Button(this, "取消", 137, 38, 50, 14);
            d.Place(this, _dont, 16, 57, 220, 10).Text = "不再显示该对话框";
        }
        yes.DialogResult = DialogResult.OK;
        no.DialogResult = DialogResult.Cancel;
        AcceptButton = yes;
        CancelButton = no;
    }
}

/// <summary>「添加批量任务」：通配符 `*` 批量地址展开对话框。</summary>
internal sealed class BatchDownloadForm : Form
{
    private readonly TextBox _url = new() { Text = "https://example.com/file_*.zip" };
    private readonly NumericUpDown _from = new() { Minimum = 0, Maximum = 99999, Value = 1 };
    private readonly NumericUpDown _to = new() { Minimum = 0, Maximum = 99999, Value = 10 };
    private readonly NumericUpDown _pad = new() { Minimum = 1, Maximum = 6, Value = 2 };
    private readonly ListBox _preview = new();

    public List<string> GeneratedUrls { get; } = new();

    public BatchDownloadForm()
    {
        var d = Dlu.Default;
        d.Setup(this, T.MiAddBatch, 360, 195);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        d.Label(this, "地址（使用星号 * 表示通配符替换位置）：", 8, 8, 344, 10);
        d.Place(this, _url, 8, 20, 344, 14);

        d.Label(this, "将 * 替换为数字：从", 8, 42, 85, 10);
        d.Place(this, _from, 96, 39, 45, 14);
        d.Label(this, "到", 148, 42, 18, 10);
        d.Place(this, _to, 168, 39, 45, 14);
        d.Label(this, "通配符宽度（补零位数）：", 224, 42, 95, 10);
        d.Place(this, _pad, 320, 39, 32, 14);

        d.Label(this, "生成的链接预览：", 8, 60, 200, 10);
        d.Place(this, _preview, 8, 72, 344, 94);

        var ok = d.Button(this, "确定", 242, 173, 52, 15);
        var cancel = d.Button(this, "取消", 300, 173, 52, 15);
        AcceptButton = ok;
        CancelButton = cancel;

        void UpdatePreview()
        {
            _preview.Items.Clear();
            GeneratedUrls.Clear();
            string tpl = _url.Text.Trim();
            if (!tpl.Contains('*')) return;
            int a = (int)_from.Value, b = (int)_to.Value, w = (int)_pad.Value;
            if (b < a) (a, b) = (b, a);
            int count = Math.Min(500, b - a + 1);
            for (int i = 0; i < count; i++)
            {
                string u = tpl.Replace("*", (a + i).ToString().PadLeft(w, '0'));
                GeneratedUrls.Add(u);
                if (i < 50) _preview.Items.Add(u);
            }
        }

        _url.TextChanged += (_, _) => UpdatePreview();
        _from.ValueChanged += (_, _) => UpdatePreview();
        _to.ValueChanged += (_, _) => UpdatePreview();
        _pad.ValueChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        ok.Click += (_, _) =>
        {
            UpdatePreview();
            if (GeneratedUrls.Count == 0 || !Uri.TryCreate(GeneratedUrls[0], UriKind.Absolute, out _))
            {
                MessageBox.Show(this, "请输入包含 * 通配符的有效 http/https 地址。", T.MiAddBatch, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };
        cancel.Click += (_, _) => Close();
    }
}

/// <summary>「查找文件」对话框：对应原版 IDD 1315（230×90 DLU）。</summary>
internal sealed class FindFileForm : Form
{
    private readonly TextBox _kw = new();
    public string Keyword => _kw.Text.Trim();

    public FindFileForm(string lastKeyword)
    {
        var d = Dlu.Default;
        d.Setup(this, "查找文件", 230, 76);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        d.Label(this, "输入文件名或描述中包含的关键字：", 8, 8, 214, 10);
        _kw.Text = lastKeyword;
        d.Place(this, _kw, 8, 22, 214, 14);

        var ok = d.Button(this, "查找下一个", 104, 48, 56, 15);
        var cancel = d.Button(this, "取消", 166, 48, 56, 15);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            if (Keyword.Length == 0) { _kw.Focus(); return; }
            DialogResult = DialogResult.OK;
            Close();
        };
        cancel.Click += (_, _) => Close();
    }
}

/// <summary>「文件属性」对话框：对应原版 IDD 131（318×182 DLU）。</summary>
internal sealed class FilePropertiesForm : Form
{
    public FilePropertiesForm(DownloadItem it, Settings settings)
    {
        var d = Dlu.Default;
        d.Setup(this, $"{it.DisplayName} 属性", 318, 176);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        d.Place(this, new PictureBox
        {
            Image = Icons.ForExtension(Path.GetExtension(it.DisplayName), large: true),
            SizeMode = PictureBoxSizeMode.CenterImage
        }, 10, 8, 22, 22);
        d.Label(this, $"{it.DisplayName}  ({Fmt.Size(it.Size)}，状态：{Fmt.Status(it)})", 38, 12, 270, 12);

        d.Label(this, "地址 (URL)：", 8, 36, 56, 10);
        var txtUrl = d.Place(this, new TextBox { Text = it.Url, ReadOnly = it.Status == ItemStatus.Downloading }, 68, 34, 240, 14);

        d.Label(this, "另存为：", 8, 58, 56, 10);
        var txtPath = d.Place(this, new TextBox { Text = it.SavePath, ReadOnly = it.Status == ItemStatus.Downloading }, 68, 56, 240, 14);

        d.Label(this, "引用页：", 8, 80, 56, 10);
        var txtRef = d.Place(this, new TextBox { Text = it.Referer ?? "" }, 68, 78, 240, 14);

        d.Label(this, "描述：", 8, 102, 56, 10);
        var txtDesc = d.Place(this, new TextBox { Text = it.Description }, 68, 100, 240, 14);

        d.Label(this, "所属队列：", 8, 124, 56, 10);
        var cbQueue = d.Place(this, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 68, 122, 140, 20);
        cbQueue.Items.Add("（无）");
        foreach (var q in settings.Queues) cbQueue.Items.Add(q.Name);
        cbQueue.SelectedItem = !string.IsNullOrEmpty(it.QueueName) && cbQueue.Items.Contains(it.QueueName) ? it.QueueName : "（无）";

        var ok = d.Button(this, "确定", 198, 152, 52, 15);
        var cancel = d.Button(this, "取消", 256, 152, 52, 15);
        AcceptButton = ok;
        CancelButton = cancel;

        ok.Click += (_, _) =>
        {
            if (it.Status != ItemStatus.Downloading)
            {
                if (Uri.TryCreate(txtUrl.Text.Trim(), UriKind.Absolute, out _))
                    it.Url = txtUrl.Text.Trim();
                string sp = txtPath.Text.Trim();
                if (!string.IsNullOrEmpty(sp))
                {
                    it.FileName = Path.GetFileName(sp);
                    it.SaveDir = Path.GetDirectoryName(sp) ?? it.SaveDir;
                }
            }
            it.Referer = string.IsNullOrWhiteSpace(txtRef.Text) ? null : txtRef.Text.Trim();
            it.Description = txtDesc.Text.Trim();
            string selQ = cbQueue.SelectedItem as string ?? "";
            it.QueueName = selQ == "（无）" ? "" : selQ;
            DialogResult = DialogResult.OK;
            Close();
        };
        cancel.Click += (_, _) => Close();
    }
}
