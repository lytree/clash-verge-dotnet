using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ClashVerge.App.Services;

/// <summary>
/// 图标工厂：运行时绘制应用/托盘图标，避免仓库携带二进制资源。
/// <para>
/// 图标为渐变圆角方块 + 白色弧线（形似字母 C），与界面主色一致。
/// 托盘图标按「代理模式 + 内核状态」换色：规则蓝、全局紫、直连绿、启动中橙、异常红、停止灰。
/// </para>
/// </summary>
public static class IconFactory
{
    private static readonly ConcurrentDictionary<string, byte[]> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// 生成应用图标 PNG 字节（固定品牌色）。
    /// </summary>
    /// <param name="size">边长（像素）。</param>
    /// <returns>PNG 字节数组。</returns>
    public static byte[] Create(int size = 64)
        => Render(size, Color.FromArgb(0x3B, 0x82, 0xF6), Color.FromArgb(0x7C, 0x5C, 0xF6));

    /// <summary>
    /// 按代理模式与内核状态生成托盘图标。
    /// </summary>
    /// <param name="mode">代理模式：rule / global / direct。</param>
    /// <param name="status">内核状态：running / starting / stopped / error / missing。</param>
    /// <param name="size">边长（像素）。</param>
    /// <returns>PNG 字节数组。</returns>
    public static byte[] CreateForState(string? mode, string? status, int size = 64)
    {
        var (start, end) = (status, mode) switch
        {
            ("running", "global") => (Color.FromArgb(0x8B, 0x5C, 0xF6), Color.FromArgb(0xD9, 0x46, 0xEF)),
            ("running", "direct") => (Color.FromArgb(0x10, 0xB9, 0x81), Color.FromArgb(0x34, 0xD3, 0x99)),
            ("running", _) => (Color.FromArgb(0x3B, 0x82, 0xF6), Color.FromArgb(0x7C, 0x5C, 0xF6)),
            ("starting", _) => (Color.FromArgb(0xF5, 0x9E, 0x0B), Color.FromArgb(0xFB, 0xBF, 0x24)),
            ("error", _) => (Color.FromArgb(0xEF, 0x44, 0x44), Color.FromArgb(0xF8, 0x71, 0x71)),
            _ => (Color.FromArgb(0x64, 0x74, 0x8B), Color.FromArgb(0x94, 0xA3, 0xB8)),
        };

        var key = $"{start.ToArgb():X8}-{end.ToArgb():X8}-{size}";
        return Cache.GetOrAdd(key, _ => Render(size, start, end));
    }

    /// <summary>
    /// 绘制图标。
    /// </summary>
    /// <param name="size">边长（像素）。</param>
    /// <param name="start">渐变起始色。</param>
    /// <param name="end">渐变结束色。</param>
    /// <returns>PNG 字节数组。</returns>
    private static byte[] Render(int size, Color start, Color end)
    {
        using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);

        using (var path = RoundedRect(new RectangleF(1, 1, size - 2, size - 2), size * 0.28f))
        using (var brush = new LinearGradientBrush(new Rectangle(0, 0, size, size), start, end, 45f))
        {
            graphics.FillPath(brush, path);
        }

        using (var pen = new Pen(Color.White, size * 0.13f)
               {
                   StartCap = LineCap.Round,
                   EndCap = LineCap.Round,
               })
        {
            graphics.DrawArc(pen, size * 0.27f, size * 0.27f, size * 0.46f, size * 0.46f, 55, 250);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    /// <summary>
    /// 构造圆角矩形路径。
    /// </summary>
    /// <param name="rect">矩形。</param>
    /// <param name="radius">圆角半径。</param>
    /// <returns>路径。</returns>
    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
