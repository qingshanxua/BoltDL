// 「BoltDL 站点抓取」向导与资源嗅探窗口：对应原版 IDD 238 / 257 (步骤1) / 240 (步骤2) / 241 (步骤3，508×286 DLU)。

using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BoltDL.Gui;

internal sealed class GrabberForm : Form
{
    private readonly MainForm _main;
    private readonly DownloadManager _mgr;
    private readonly Dlu _d = Dlu.Default;

    private int _step = 1;
    private readonly Panel _pStep1 = new();
    private readonly Panel _pStep2 = new();
    private readonly Panel _pStep3 = new();

    // 步骤 1 (IDD 257)
    private readonly TextBox _txtProjName = new() { Text = "Grabber Project 1" };
    private readonly TextBox _txtStartUrl = new();
    private readonly ComboBox _cbTemplate = new() { DropDownStyle = ComboBoxStyle.DropDownList };

    // 步骤 2 (IDD 240)
    private readonly TextBox _txtIncludeMask = new();
    private readonly TextBox _txtExcludeMask = new();
    private readonly NumericUpDown _numDepth = new() { Minimum = 0, Maximum = 2, Value = 0 };
    private readonly CheckBox _chkSameHost = new() { Checked = true };
    private readonly CheckBox _chkHideDup = new() { Checked = true };
    private readonly CheckBox _chkStartImmediately = new();

    // 步骤 3 (IDD 241)
    private readonly TreeView _tree = new() { HideSelection = false, ShowLines = true };
    private readonly ListView _lvResults = new() { View = View.Details, FullRowSelect = true, CheckBoxes = true, GridLines = true };
    private readonly Label _lblStatus = new();
    private readonly Button _btnSelectAll;
    private readonly Button _btnInvertSel;
    private readonly Button _btnAddQueue;
    private readonly Button _btnDownloadNow;

    // 底部通用导航按钮
    private readonly Button _btnBack;
    private readonly Button _btnNext;
    private readonly Button _btnClose;

    private CancellationTokenSource? _crawlCts;
    private readonly List<GrabbedLink> _discovered = new();

    private sealed record GrabbedLink(string Url, string FileName, string Category, string Host);

    public GrabberForm(MainForm main, DownloadManager mgr)
    {
        _main = main;
        _mgr = mgr;

        _d.Setup(this, T.GrabTitle, 508, 286);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;

        _d.Place(this, _pStep1, 0, 0, 508, 255);
        _d.Place(this, _pStep2, 0, 0, 508, 255);
        _d.Place(this, _pStep3, 0, 0, 508, 255);

        BuildStep1();
        BuildStep2();
        BuildStep3(out _btnSelectAll, out _btnInvertSel, out _btnAddQueue, out _btnDownloadNow);

        _d.Place(this, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 7, 257, 494, 1);
        _d.Place(this, _lblStatus, 10, 265, 230, 12);

        _btnBack = _d.Button(this, T.GrabBack, 250, 264, 62, 15);
        _btnNext = _d.Button(this, T.GrabNext, 318, 264, 62, 15);
        _btnClose = _d.Button(this, T.GrabClose, 438, 264, 62, 15);
        CancelButton = _btnClose;

        _btnBack.Click += (_, _) =>
        {
            if (_step > 1)
            {
                _crawlCts?.Cancel();
                ShowStep(_step - 1);
            }
        };
        _btnNext.Click += (_, _) =>
        {
            if (_step == 1)
            {
                if (!ValidateUrl()) return;
                ApplyTemplateMasks();
                ShowStep(2);
            }
            else if (_step == 2)
            {
                ShowStep(3);
                StartCrawling();
            }
        };
        _btnClose.Click += (_, _) =>
        {
            _crawlCts?.Cancel();
            Close();
        };

        FormClosing += (_, _) => _crawlCts?.Cancel();

        // 自动预填剪贴板中的网址
        try
        {
            var clip = Clipboard.GetText().Trim();
            if (clip.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                clip.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                _txtStartUrl.Text = clip;
        }
        catch { }

        ShowStep(1);
    }

    private void BuildStep1()
    {
        var side = _d.Place(_pStep1, new Panel { BackColor = Color.FromArgb(225, 238, 248), BorderStyle = BorderStyle.FixedSingle }, 8, 8, 102, 242);
        var pic = new PictureBox { Image = Icons.Toolbar(Icons.Tb.Grabber, 48), SizeMode = PictureBoxSizeMode.CenterImage };
        _d.Place(side, pic, 18, 14, 64, 48);
        _d.Label(side, "步骤 1 / 3\n\n输入起始网页地址并选择站点抓取项目模板。", 8, 72, 86, 80);

        _d.Label(_pStep1, T.GrabProjName + "：", 122, 16, 200, 10);
        _d.Place(_pStep1, _txtProjName, 122, 28, 240, 14);

        _d.Label(_pStep1, T.GrabStartAddr + " (URL)：", 122, 54, 280, 10);
        _d.Place(_pStep1, _txtStartUrl, 122, 66, 368, 14);

        _d.Label(_pStep1, T.GrabTemplate + "：", 122, 94, 280, 10);
        _cbTemplate.Items.AddRange(new object[]
        {
            "1. 网页中的全部文件与媒体资源（推荐）",
            "2. 来自网站的全部图片 (JPG, PNG, GIF, WEBP, SVG)",
            "3. 来自网站的全部音频与视频 (MP4, MKV, WEBM, MP3, M3U8)",
            "4. 来自网站的全部压缩包与程序 (ZIP, RAR, 7Z, EXE, MSI, PDF)",
            "5. 自定义文件扩展名过滤器"
        });
        _cbTemplate.SelectedIndex = 0;
        _d.Place(_pStep1, _cbTemplate, 122, 106, 290, 20);

        _d.Label(_pStep1,
            "说明：\n" +
            "• 站点抓取器将自动请求起始网页并解析页面中的所有下载链接、媒体流、图片及附件。\n" +
            "• 在第三步中，您可以预览所有抓取到的资源，勾选所需文件后一键加入下载队列或立即下载。",
            122, 142, 368, 70);
    }

    private void BuildStep2()
    {
        var side = _d.Place(_pStep2, new Panel { BackColor = Color.FromArgb(225, 238, 248), BorderStyle = BorderStyle.FixedSingle }, 8, 8, 102, 242);
        var pic = new PictureBox { Image = Icons.Toolbar(Icons.Tb.Grabber, 48), SizeMode = PictureBoxSizeMode.CenterImage };
        _d.Place(side, pic, 18, 14, 64, 48);
        _d.Label(side, "步骤 2 / 3\n\n配置文件类型掩码与站点探索范围。", 8, 72, 86, 80);

        _d.Label(_pStep2, "下载下列类型的文件（扩展名掩码，用空格或逗号分隔，* 代表全部）：", 122, 14, 368, 10);
        _d.Place(_pStep2, _txtIncludeMask, 122, 26, 368, 14);

        _d.Label(_pStep2, "不下载下列类型的文件（排除扩展名）：", 122, 50, 368, 10);
        _d.Place(_pStep2, _txtExcludeMask, 122, 62, 368, 14);

        _d.Label(_pStep2, "站内页面跟随探索深度（0 = 仅当前起始页，1~2 = 深入子链接）：", 122, 90, 290, 10);
        _d.Place(_pStep2, _numDepth, 418, 87, 45, 14);

        _chkSameHost.Text = "仅在此站点（相同域名）内搜索文件";
        _d.Place(_pStep2, _chkSameHost, 122, 114, 320, 12);

        _chkHideDup.Text = "隐藏在不同位置发现的重复文件链接";
        _d.Place(_pStep2, _chkHideDup, 122, 132, 320, 12);

        _chkStartImmediately.Text = "探索完成后立即将所有匹配文件加入主列表并开始下载";
        _d.Place(_pStep2, _chkStartImmediately, 122, 150, 350, 12);

        _d.Label(_pStep2,
            "提示：您可以先探索站点，在下一屏勾选需要的文件后再添加到 BoltDL 主列表或下载队列中。",
            122, 174, 368, 36);
    }

    private void BuildStep3(out Button btnSelectAll, out Button btnInvertSel, out Button btnAddQueue, out Button btnDownloadNow)
    {
        _d.Place(_pStep3, _tree, 7, 7, 108, 222);

        _lvResults.Columns.Add(T.ColName, _d.X(135));
        _lvResults.Columns.Add(T.InfoCategory, _d.X(52));
        _lvResults.Columns.Add("站点域名", _d.X(75));
        _lvResults.Columns.Add("完整地址 (URL)", _d.X(180));
        _d.Place(_pStep3, _lvResults, 120, 7, 381, 222);

        btnSelectAll = _d.Button(_pStep3, "全选", 7, 234, 48, 15);
        btnInvertSel = _d.Button(_pStep3, "反选", 59, 234, 48, 15);
        btnAddQueue = _d.Button(_pStep3, "加入下载队列(&Q)", 276, 234, 108, 15);
        btnDownloadNow = _d.Button(_pStep3, "立即下载选中项(&D)", 390, 234, 111, 15);

        btnSelectAll.Click += (_, _) =>
        {
            foreach (ListViewItem it in _lvResults.Items) it.Checked = true;
        };
        btnInvertSel.Click += (_, _) =>
        {
            foreach (ListViewItem it in _lvResults.Items) it.Checked = !it.Checked;
        };
        btnAddQueue.Click += (_, _) => CommitSelected(startNow: false);
        btnDownloadNow.Click += (_, _) => CommitSelected(startNow: true);
        _tree.AfterSelect += (_, _) => FilterResultList();
    }

    private void ShowStep(int s)
    {
        _step = s;
        _pStep1.Visible = s == 1;
        _pStep2.Visible = s == 2;
        _pStep3.Visible = s == 3;
        _btnBack.Enabled = s > 1;
        _btnNext.Enabled = s < 3;
        if (s == 1) _lblStatus.Text = "请输入起始网页地址";
        else if (s == 2) _lblStatus.Text = "点击“下一步 >”开始抓取站点链接";
    }

    private bool ValidateUrl()
    {
        string raw = _txtStartUrl.Text.Trim();
        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            raw = "https://" + raw;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
        {
            _txtStartUrl.Text = u.ToString();
            return true;
        }
        MessageBox.Show(this, "请输入有效的 http:// 或 https:// 起始网址。", T.GrabTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        _txtStartUrl.Focus();
        return false;
    }

    private void ApplyTemplateMasks()
    {
        switch (_cbTemplate.SelectedIndex)
        {
            case 0: // 全部常见下载文件与媒体
                _txtIncludeMask.Text = "*";
                _txtExcludeMask.Text = "css js json xml woff woff2 ttf eot ico";
                break;
            case 1: // 图片
                _txtIncludeMask.Text = "jpg jpeg png gif webp svg bmp avif";
                _txtExcludeMask.Text = "";
                break;
            case 2: // 音视频
                _txtIncludeMask.Text = "mp4 mkv webm avi mov flv m3u8 ts mp3 flac wav m4a aac ogg";
                _txtExcludeMask.Text = "";
                break;
            case 3: // 压缩包与程序
                _txtIncludeMask.Text = "zip rar 7z tar gz bz2 xz exe msi apk dmg iso pdf epub doc docx xls xlsx";
                _txtExcludeMask.Text = "";
                break;
            default:
                if (string.IsNullOrWhiteSpace(_txtIncludeMask.Text)) _txtIncludeMask.Text = "*";
                break;
        }
    }

    private void StartCrawling()
    {
        _crawlCts?.Cancel();
        _crawlCts = new CancellationTokenSource();
        var token = _crawlCts.Token;

        _discovered.Clear();
        _lvResults.Items.Clear();
        _tree.Nodes.Clear();

        var startUri = new Uri(_txtStartUrl.Text.Trim());
        int maxDepth = (int)_numDepth.Value;
        bool sameHost = _chkSameHost.Checked;
        bool hideDup = _chkHideDup.Checked;
        var incSet = ParseExtSet(_txtIncludeMask.Text);
        var excSet = ParseExtSet(_txtExcludeMask.Text);
        bool allowAll = incSet.Contains("*");

        _lblStatus.Text = "正在连接并探索起始页面...";

        Task.Run(async () =>
        {
            var visitedPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<(Uri Uri, int Depth)>();
            queue.Enqueue((startUri, 0));
            visitedPages.Add(startUri.ToString());

            using var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");

            int pagesFetched = 0;
            while (queue.Count > 0 && pagesFetched < 12 && !token.IsCancellationRequested)
            {
                var (pageUri, depth) = queue.Dequeue();
                pagesFetched++;
                UpdateStatusSafe($"正在抓取第 {pagesFetched} 页，已发现 {_discovered.Count} 个文件...");

                string html;
                try
                {
                    using var resp = await client.GetAsync(pageUri, HttpCompletionOption.ResponseHeadersRead, token);
                    var ct = resp.Content.Headers.ContentType?.MediaType ?? "";
                    // 如果起始 URL 本身就是一个直接可下载文件而非 HTML
                    if (!ct.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                        !ct.Contains("text", StringComparison.OrdinalIgnoreCase) &&
                        !ct.Contains("xml", StringComparison.OrdinalIgnoreCase))
                    {
                        AddCandidate(pageUri);
                        continue;
                    }
                    html = await resp.Content.ReadAsStringAsync(token);
                }
                catch
                {
                    continue;
                }

                foreach (var linkUri in ExtractLinks(pageUri, html))
                {
                    if (token.IsCancellationRequested) break;
                    if (sameHost && !linkUri.Host.Equals(startUri.Host, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string ext = Path.GetExtension(linkUri.AbsolutePath).TrimStart('.').ToLowerInvariant();
                    bool isWebPage = ext is "" or "htm" or "html" or "php" or "asp" or "aspx" or "jsp";

                    if (depth < maxDepth && isWebPage && linkUri.Host.Equals(startUri.Host, StringComparison.OrdinalIgnoreCase))
                    {
                        string pageKey = linkUri.GetLeftPart(UriPartial.Path);
                        if (visitedPages.Count < 15 && visitedPages.Add(pageKey))
                            queue.Enqueue((linkUri, depth + 1));
                    }

                    AddCandidate(linkUri);
                }
            }

            void AddCandidate(Uri u)
            {
                string fullUrl = u.ToString();
                string fileName = Fmt.NameFromUrl(fullUrl);
                string ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
                if (excSet.Contains(ext)) return;
                if (!allowAll && !incSet.Contains(ext)) return;
                // 若允许 * 但没有扩展名且是根路径，跳过纯目录链接
                if (string.IsNullOrEmpty(ext) && (u.AbsolutePath == "/" || u.AbsolutePath.EndsWith('/')))
                    return;

                string dedupKey = hideDup ? fileName + "|" + u.AbsolutePath : fullUrl;
                if (!seenFiles.Add(dedupKey)) return;

                string cat = Categories.Classify(fileName, _mgr.Store.Settings);
                var item = new GrabbedLink(fullUrl, fileName, cat, u.Host);
                lock (_discovered) _discovered.Add(item);
            }

            if (!IsDisposed)
            {
                BeginInvoke(() =>
                {
                    PopulateResultTreeAndList();
                    _lblStatus.Text = $"抓取完成：扫描 {pagesFetched} 页，共发现 {_discovered.Count} 个匹配文件。";
                    if (_chkStartImmediately.Checked && _discovered.Count > 0)
                        CommitSelected(startNow: true);
                });
            }
        }, token);
    }

    private void UpdateStatusSafe(string text)
    {
        if (!IsDisposed && IsHandleCreated)
            BeginInvoke(() => { if (!IsDisposed) _lblStatus.Text = text; });
    }

    private void PopulateResultTreeAndList()
    {
        _tree.Nodes.Clear();
        var root = new TreeNode($"全部文件 ({_discovered.Count})") { Tag = "ALL" };
        var byCat = _discovered.GroupBy(d => d.Category).OrderBy(g => g.Key);
        foreach (var g in byCat)
            root.Nodes.Add(new TreeNode($"{g.Key} ({g.Count()})") { Tag = "CAT:" + g.Key });
        _tree.Nodes.Add(root);
        root.Expand();
        _tree.SelectedNode = root;
        FilterResultList();
    }

    private void FilterResultList()
    {
        string tag = _tree.SelectedNode?.Tag as string ?? "ALL";
        IEnumerable<GrabbedLink> query;
        lock (_discovered)
        {
            query = tag.StartsWith("CAT:")
                ? _discovered.Where(d => d.Category == tag[4..]).ToList()
                : _discovered.ToList();
        }

        _lvResults.BeginUpdate();
        _lvResults.Items.Clear();
        foreach (var g in query)
        {
            var lvi = new ListViewItem(new[] { g.FileName, g.Category, g.Host, g.Url })
            {
                Tag = g,
                Checked = true
            };
            _lvResults.Items.Add(lvi);
        }
        _lvResults.EndUpdate();
    }

    private void CommitSelected(bool startNow)
    {
        var checkedLinks = _lvResults.Items.Cast<ListViewItem>()
            .Where(i => i.Checked && i.Tag is GrabbedLink)
            .Select(i => (GrabbedLink)i.Tag!)
            .ToList();

        if (checkedLinks.Count == 0)
        {
            MessageBox.Show(this, "请先勾选至少一个要下载的文件。", T.GrabTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var s = _mgr.Store.Settings;
        foreach (var g in checkedLinks)
        {
            string dir = s.CategoryDirs.TryGetValue(g.Category, out var customDir)
                ? customDir
                : Categories.DefaultDir(g.Category);
            var it = new DownloadItem
            {
                Url = g.Url,
                Referer = _txtStartUrl.Text.Trim(),
                FileName = g.FileName,
                SaveDir = dir,
                Category = g.Category,
                Description = _txtProjName.Text.Trim(),
                Status = ItemStatus.Queued,
                QueueName = T.CatMainQueue,
                Connections = s.DefaultConnections,
                MaxRetries = s.DefaultRetries,
                ShowWindows = checkedLinks.Count == 1
            };
            _mgr.Add(it);
            if (startNow && checkedLinks.Count <= 3)
                _main.StartWithWindow(it);
        }

        if (startNow && checkedLinks.Count > 3)
            _mgr.StartQueue(T.CatMainQueue);

        _main.RefreshList();
        Close();
    }

    private static HashSet<string> ParseExtSet(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            set.Add(part.Trim().TrimStart('.', '*').Length == 0 && part.Contains('*') ? "*" : part.Trim().TrimStart('.'));
        return set;
    }

    private static IEnumerable<Uri> ExtractLinks(Uri baseUri, string html)
    {
        var results = new List<Uri>();
        // 匹配 href / src / data-src / poster 属性
        var attrRegex = new Regex(@"(?:href|src|data-src|poster)\s*=\s*[""']([^""'#<>]+)[""']", RegexOptions.IgnoreCase);
        foreach (Match m in attrRegex.Matches(html))
        {
            string raw = WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
            if (raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;
            if (Uri.TryCreate(baseUri, raw, out var abs) && abs.Scheme is "http" or "https")
                results.Add(abs);
        }

        // 匹配内联脚本或文本中的直链媒体/文件 URL
        var directRegex = new Regex(@"https?://[^\s""'<>\\]+?\.(?:mp4|m3u8|webm|mkv|mp3|flac|zip|rar|7z|exe|msi|pdf|jpg|jpeg|png|webp|gif)(?:\?[^\s""'<>\\]*)?", RegexOptions.IgnoreCase);
        foreach (Match m in directRegex.Matches(html))
        {
            if (Uri.TryCreate(m.Value, UriKind.Absolute, out var abs))
                results.Add(abs);
        }

        return results;
    }
}
