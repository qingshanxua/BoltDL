// 对话框单位（DLU）→ 像素。
//
// 原版所有对话框都是资源模板（字体 Tahoma 8pt），坐标单位是 DLU：
//   x 像素 = x * 基准宽 / 4，y 像素 = y * 基准高 / 8
// 基准宽 = 字体里 52 个英文字母的平均宽度（Windows GdiGetCharDimensions 的算法），
// 基准高 = 字体行高。按同一算法换算，控件位置尺寸就与原版模板一致。

using System.Drawing;
using System.Windows.Forms;

namespace BoltDL.Gui;

internal sealed class Dlu
{
    public static readonly Font DialogFont = new("Tahoma", 8.25f, FontStyle.Regular, GraphicsUnit.Point);

    public readonly int BaseX;
    public readonly int BaseY;

    public Dlu(Font font)
    {
        const string sample = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        var sz = TextRenderer.MeasureText(sample, font, new Size(int.MaxValue, int.MaxValue), flags);
        BaseX = (sz.Width / 26 + 1) / 2;
        BaseY = TextRenderer.MeasureText("Xy", font, new Size(int.MaxValue, int.MaxValue), flags).Height;
    }

    public static readonly Dlu Default = new(DialogFont);

    public int X(int dlu) => (dlu * BaseX + 2) / 4;
    public int Y(int dlu) => (dlu * BaseY + 4) / 8;
    public Rectangle R(int x, int y, int w, int h) => new(X(x), Y(y), X(w), Y(h));
    public Size S(int w, int h) => new(X(w), Y(h));

    /// <summary>按资源表坐标放置控件。</summary>
    public T Place<T>(Control parent, T c, int x, int y, int w, int h) where T : Control
    {
        c.Bounds = R(x, y, w, h);
        c.Font = DialogFont;
        parent.Controls.Add(c);
        return c;
    }

    /// <summary>
    /// 原版风格的标签（Static）。单行左对齐标签允许按文字加宽：模板宽度是按英文定的，
    /// 中文字形（经字体链接回退到 CJK 字体）更宽，固定宽度会把「下载状态：」截成「下载状」。
    /// </summary>
    public Label Label(Control parent, string text, int x, int y, int w, int h,
                       ContentAlignment align = ContentAlignment.TopLeft)
    {
        var l = Place(parent, new Label { Text = text, TextAlign = align, AutoSize = false, UseMnemonic = false }, x, y, w, h);
        if (align == ContentAlignment.TopLeft && h <= 10 && !text.Contains('\n'))
        {
            int need = TextRenderer.MeasureText(text, l.Font).Width;
            if (need > l.Width) l.Width = need;
        }
        return l;
    }

    public Button Button(Control parent, string text, int x, int y, int w, int h)
        => Place(parent, new Button { Text = text, UseVisualStyleBackColor = true }, x, y, w, h);

    /// <summary>按对话框模板设置窗体客户区与字体。</summary>
    public void Setup(Form f, string title, int w, int h)
    {
        f.Text = title;
        f.Font = DialogFont;
        f.AutoScaleMode = AutoScaleMode.None;
        f.ClientSize = S(w, h);
        f.Icon = Icons.App;
    }
}
