using System.Windows;
using System.Windows.Media;

namespace OssQuickUpload.Views;

/// <summary>
/// 从 Theme.xaml 取画刷，避免在代码里写死颜色值。
/// 改配色时只需要动 Theme.xaml 一处。
/// </summary>
internal static class ThemeBrushes
{
    private static Brush Get(string key, Brush fallback)
    {
        // 设计期或资源缺失时不至于抛异常
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        return fallback;
    }

    public static Brush Ink     => Get("Brush.Ink",      Brushes.Black);
    public static Brush Muted   => Get("Brush.InkMuted", Brushes.Gray);
    public static Brush Faint   => Get("Brush.InkFaint", Brushes.DarkGray);
    public static Brush Accent  => Get("Brush.Accent",   Brushes.Teal);
    public static Brush Success => Get("Brush.Success",  Brushes.Green);
    public static Brush Danger  => Get("Brush.Danger",   Brushes.Firebrick);
    public static Brush Warning => Get("Brush.Warning",  Brushes.DarkOrange);
}
