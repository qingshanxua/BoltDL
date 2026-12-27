// 图标：工具栏 12 个大图标全部由代码实时矢量自绘，零外部版权素材依赖；
// 文件类型图标与文件夹图标取自系统外壳（与原版一样走 Shell）。

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BoltDL.Gui;

internal static class Icons
{
    // ───────────── 系统外壳图标 ─────────────

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO psfi, uint cb, uint flags);

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    private const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_LARGEICON = 0x0,
                       SHGFI_USEFILEATTRIBUTES = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80, FILE_ATTRIBUTE_DIRECTORY = 0x10;

    private static readonly Dictionary<string, Image> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>按扩展名取系统文件类型图标（无需文件存在）。</summary>
    public static Image ForExtension(string ext, bool large = false)
    {
        string key = (large ? "L" : "S") + ext;
        if (_cache.TryGetValue(key, out var img)) return img;
        var info = new SHFILEINFO();
        SHGetFileInfo(string.IsNullOrEmpty(ext) ? "file" : "file" + ext, FILE_ATTRIBUTE_NORMAL, ref info,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_USEFILEATTRIBUTES | (large ? SHGFI_LARGEICON : SHGFI_SMALLICON));
        img = FromHIcon(info.hIcon, large ? 32 : 16);
        _cache[key] = img;
        return img;
    }

    public static Image Folder(bool large = false)
    {
        string key = large ? "L<dir>" : "S<dir>";
        if (_cache.TryGetValue(key, out var img)) return img;
        var info = new SHFILEINFO();
        SHGetFileInfo("folder", FILE_ATTRIBUTE_DIRECTORY, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_USEFILEATTRIBUTES | (large ? SHGFI_LARGEICON : SHGFI_SMALLICON));
        img = FromHIcon(info.hIcon, large ? 32 : 16);
        _cache[key] = img;
        return img;
    }

    private static Image FromHIcon(IntPtr h, int size)
    {
        if (h == IntPtr.Zero) return new Bitmap(size, size);
        try { using var ic = Icon.FromHandle(h); return ic.ToBitmap(); }
        finally { DestroyIcon(h); }
    }

    // ───────────── 程序图标 ─────────────

    private static Icon? _app;
    public static Icon App => _app ??= Icon.FromHandle(RenderApp(32).GetHicon());

    private static Bitmap RenderApp(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 32f, size / 32f);
        DrawGlobe(g, new RectangleF(1, 1, 30, 30));
        DrawDownArrow(g, new RectangleF(9, 6, 14, 21), Color.FromArgb(40, 170, 60), Color.FromArgb(20, 110, 30));
        return bmp;
    }

    /// <summary>写多尺寸 PNG 压缩的 .ico（作为 exe 图标）。</summary>
    public static void SaveAppIco(string path)
    {
        int[] sizes = { 16, 32, 48, 256 };
        var pngs = sizes.Select(s =>
        {
            using var b = RenderApp(s);
            using var ms = new MemoryStream();
            b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }

    // ───────────── 工具栏图标（自绘，32px 设计尺寸）─────────────

    public enum Tb { Add, Resume, Stop, StopAll, Delete, DeleteAll, Options, Scheduler, StartQueue, StopQueue, Grabber, TellFriend }

    public static Image Toolbar(Tb kind, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 32f, size / 32f);
        switch (kind)
        {
            case Tb.Add:
                DrawGlobe(g, new RectangleF(1, 1, 26, 26));
                DrawPlusBadge(g, new RectangleF(16, 16, 15, 15));
                break;
            case Tb.Resume:
                DrawBall(g, new RectangleF(2, 2, 28, 28), Color.FromArgb(110, 210, 90), Color.FromArgb(30, 130, 40));
                g.FillPolygon(Brushes.White, new PointF[] { new(12, 8.5f), new(24, 16), new(12, 23.5f) });
                break;
            case Tb.Stop:
                DrawBall(g, new RectangleF(2, 2, 28, 28), Color.FromArgb(250, 120, 100), Color.FromArgb(180, 25, 20));
                g.FillRectangle(Brushes.White, 10.5f, 10.5f, 11, 11);
                break;
            case Tb.StopAll:
                DrawBall(g, new RectangleF(1, 1, 21, 21), Color.FromArgb(250, 150, 130), Color.FromArgb(190, 50, 40));
                DrawBall(g, new RectangleF(10, 10, 21, 21), Color.FromArgb(250, 120, 100), Color.FromArgb(180, 25, 20));
                g.FillRectangle(Brushes.White, 16.5f, 16.5f, 9, 9);
                break;
            case Tb.Delete:
                DrawPage(g, new RectangleF(5, 2, 20, 26));
                DrawCross(g, new RectangleF(14, 14, 16, 16));
                break;
            case Tb.DeleteAll:
                DrawPage(g, new RectangleF(9, 1, 19, 24));
                DrawPage(g, new RectangleF(4, 5, 19, 24));
                DrawCross(g, new RectangleF(14, 14, 16, 16));
                break;
            case Tb.Options:
                DrawGear(g, new PointF(16, 16), 13.5f, 9.5f, 4.5f);
                break;
            case Tb.Scheduler:
                DrawClock(g, new RectangleF(3, 4, 26, 26));
                break;
            case Tb.StartQueue:
                DrawList(g, new RectangleF(2, 3, 22, 24));
                DrawBall(g, new RectangleF(15, 15, 16, 16), Color.FromArgb(110, 210, 90), Color.FromArgb(30, 130, 40));
                g.FillPolygon(Brushes.White, new PointF[] { new(20.5f, 19), new(27, 23), new(20.5f, 27) });
                break;
            case Tb.StopQueue:
                DrawList(g, new RectangleF(2, 3, 22, 24));
                DrawBall(g, new RectangleF(15, 15, 16, 16), Color.FromArgb(250, 120, 100), Color.FromArgb(180, 25, 20));
                g.FillRectangle(Brushes.White, 20, 20, 6, 6);
                break;
            case Tb.Grabber:
                DrawGlobe(g, new RectangleF(1, 1, 24, 24));
                DrawMagnifier(g, new RectangleF(13, 13, 18, 18));
                break;
            case Tb.TellFriend:
                DrawEnvelope(g, new RectangleF(2, 7, 28, 19));
                break;
        }
        return bmp;
    }

    // ───────────── 绘图元件 ─────────────

    private static void DrawBall(Graphics g, RectangleF r, Color light, Color dark)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(r);
        using var br = new PathGradientBrush(path)
        {
            CenterPoint = new PointF(r.X + r.Width * 0.38f, r.Y + r.Height * 0.32f),
            CenterColor = light,
            SurroundColors = new[] { dark },
        };
        g.FillPath(br, path);
        using var pen = new Pen(Color.FromArgb(160, dark), 1f);
        g.DrawEllipse(pen, r);
    }

    private static void DrawGlobe(Graphics g, RectangleF r)
    {
        DrawBall(g, r, Color.FromArgb(150, 210, 255), Color.FromArgb(20, 90, 190));
        using var pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1.1f);
        g.DrawEllipse(pen, r.X + r.Width * 0.28f, r.Y, r.Width * 0.44f, r.Height);
        g.DrawLine(pen, r.Left + 1, r.Y + r.Height / 2, r.Right - 1, r.Y + r.Height / 2);
        g.DrawLine(pen, r.X + r.Width / 2, r.Top + 1, r.X + r.Width / 2, r.Bottom - 1);
        g.DrawArc(pen, r.X + 2, r.Y + r.Height * 0.12f, r.Width - 4, r.Height * 0.36f, 0, 180);
    }

    private static void DrawDownArrow(Graphics g, RectangleF r, Color light, Color dark)
    {
        float cx = r.X + r.Width / 2, sw = r.Width * 0.38f, headY = r.Y + r.Height * 0.52f;
        var pts = new PointF[]
        {
            new(cx - sw / 2, r.Top), new(cx + sw / 2, r.Top), new(cx + sw / 2, headY),
            new(r.Right, headY), new(cx, r.Bottom), new(r.Left, headY), new(cx - sw / 2, headY),
        };
        using var br = new LinearGradientBrush(r, light, dark, LinearGradientMode.Horizontal);
        g.FillPolygon(br, pts);
        using var pen = new Pen(Color.White, 1.2f);
        g.DrawPolygon(pen, pts);
    }

    private static void DrawPlusBadge(Graphics g, RectangleF r)
    {
        DrawBall(g, r, Color.FromArgb(120, 220, 100), Color.FromArgb(25, 125, 35));
        using var pen = new Pen(Color.White, 2.6f);
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, h = r.Width * 0.28f;
        g.DrawLine(pen, cx - h, cy, cx + h, cy);
        g.DrawLine(pen, cx, cy - h, cx, cy + h);
    }

    private static void DrawPage(Graphics g, RectangleF r)
    {
        float fold = r.Width * 0.3f;
        var pts = new PointF[] { new(r.Left, r.Top), new(r.Right - fold, r.Top), new(r.Right, r.Top + fold), new(r.Right, r.Bottom), new(r.Left, r.Bottom) };
        using var br = new LinearGradientBrush(r, Color.White, Color.FromArgb(215, 225, 240), LinearGradientMode.ForwardDiagonal);
        g.FillPolygon(br, pts);
        using var pen = new Pen(Color.FromArgb(110, 120, 140), 1f);
        g.DrawPolygon(pen, pts);
        g.DrawLines(pen, new PointF[] { new(r.Right - fold, r.Top), new(r.Right - fold, r.Top + fold), new(r.Right, r.Top + fold) });
        using var line = new Pen(Color.FromArgb(150, 170, 200), 1f);
        for (float y = r.Top + fold + 3; y < r.Bottom - 3; y += 3.5f)
            g.DrawLine(line, r.Left + 3, y, r.Right - 4, y);
    }

    private static void DrawCross(Graphics g, RectangleF r)
    {
        DrawBall(g, r, Color.FromArgb(250, 120, 100), Color.FromArgb(180, 25, 20));
        using var pen = new Pen(Color.White, 2.4f);
        float m = r.Width * 0.3f;
        g.DrawLine(pen, r.Left + m, r.Top + m, r.Right - m, r.Bottom - m);
        g.DrawLine(pen, r.Right - m, r.Top + m, r.Left + m, r.Bottom - m);
    }

    private static void DrawGear(Graphics g, PointF c, float rOuter, float rInner, float rHole)
    {
        using var path = new GraphicsPath();
        const int teeth = 8;
        var pts = new List<PointF>();
        for (int i = 0; i < teeth * 2; i++)
        {
            double a0 = Math.PI * 2 * i / (teeth * 2), a1 = Math.PI * 2 * (i + 1) / (teeth * 2);
            float rr = i % 2 == 0 ? rOuter : rInner;
            pts.Add(new PointF(c.X + rr * (float)Math.Cos(a0 + 0.08), c.Y + rr * (float)Math.Sin(a0 + 0.08)));
            pts.Add(new PointF(c.X + rr * (float)Math.Cos(a1 - 0.08), c.Y + rr * (float)Math.Sin(a1 - 0.08)));
        }
        path.AddPolygon(pts.ToArray());
        path.AddEllipse(c.X - rHole, c.Y - rHole, rHole * 2, rHole * 2);
        using var br = new LinearGradientBrush(new RectangleF(c.X - rOuter, c.Y - rOuter, rOuter * 2, rOuter * 2),
            Color.FromArgb(225, 228, 235), Color.FromArgb(110, 115, 130), LinearGradientMode.ForwardDiagonal);
        g.FillPath(br, path);
        using var pen = new Pen(Color.FromArgb(80, 85, 100), 1f);
        g.DrawPath(pen, path);
    }

    private static void DrawClock(Graphics g, RectangleF r)
    {
        // 闹铃
        DrawBall(g, new RectangleF(r.Left - 1, r.Top - 3, 9, 9), Color.FromArgb(255, 210, 90), Color.FromArgb(200, 120, 0));
        DrawBall(g, new RectangleF(r.Right - 8, r.Top - 3, 9, 9), Color.FromArgb(255, 210, 90), Color.FromArgb(200, 120, 0));
        DrawBall(g, r, Color.FromArgb(255, 200, 80), Color.FromArgb(210, 110, 0));
        var face = RectangleF.Inflate(r, -3.5f, -3.5f);
        g.FillEllipse(Brushes.White, face);
        using var pen = new Pen(Color.FromArgb(60, 60, 60), 1.8f) { EndCap = LineCap.Round };
        float cx = face.X + face.Width / 2, cy = face.Y + face.Height / 2;
        g.DrawLine(pen, cx, cy, cx, face.Top + 3);
        g.DrawLine(pen, cx, cy, face.Right - 5, cy + 2);
    }

    private static void DrawList(Graphics g, RectangleF r)
    {
        using var br = new LinearGradientBrush(r, Color.White, Color.FromArgb(220, 228, 240), LinearGradientMode.Vertical);
        g.FillRectangle(br, r);
        using var pen = new Pen(Color.FromArgb(110, 120, 140), 1f);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        using var bullet = new SolidBrush(Color.FromArgb(40, 110, 210));
        using var line = new Pen(Color.FromArgb(120, 140, 170), 1.5f);
        for (int i = 0; i < 4; i++)
        {
            float y = r.Top + 4 + i * 5;
            g.FillRectangle(bullet, r.Left + 3, y - 1, 3, 3);
            g.DrawLine(line, r.Left + 8, y, r.Right - 4, y);
        }
    }

    private static void DrawMagnifier(Graphics g, RectangleF r)
    {
        var lens = new RectangleF(r.X, r.Y, r.Width * 0.68f, r.Height * 0.68f);
        using var handle = new Pen(Color.FromArgb(120, 70, 20), 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(handle, lens.Right - 2, lens.Bottom - 2, r.Right - 1, r.Bottom - 1);
        using var glass = new SolidBrush(Color.FromArgb(150, 230, 245, 255));
        g.FillEllipse(glass, lens);
        using var rim = new Pen(Color.FromArgb(70, 70, 80), 2f);
        g.DrawEllipse(rim, lens);
    }

    private static void DrawEnvelope(Graphics g, RectangleF r)
    {
        using var br = new LinearGradientBrush(r, Color.FromArgb(255, 250, 225), Color.FromArgb(235, 215, 150), LinearGradientMode.Vertical);
        g.FillRectangle(br, r);
        using var pen = new Pen(Color.FromArgb(150, 120, 50), 1.2f);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        g.DrawLines(pen, new PointF[] { new(r.Left, r.Top), new(r.X + r.Width / 2, r.Y + r.Height * 0.58f), new(r.Right, r.Top) });
    }
}
