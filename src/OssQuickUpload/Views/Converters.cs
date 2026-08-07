using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using OssQuickUpload.Core.Upload;

namespace OssQuickUpload.Views;

/// <summary>UploadState -> 行首图标</summary>
public sealed class StateToIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is UploadState s
            ? s switch
            {
                UploadState.Queued    => "○",
                UploadState.Hashing   => "◐",
                UploadState.Uploading => "◆",
                UploadState.Success   => "✓",
                UploadState.Failed    => "✗",
                UploadState.Cancelled => "—",
                _                     => "○",
            }
            : "○";

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => throw new NotSupportedException();
}

/// <summary>UploadState -> 颜色</summary>
public sealed class StateToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Gray    = new(Color.FromRgb(0x9C, 0xA3, 0xAF));
    private static readonly SolidColorBrush Blue    = new(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly SolidColorBrush Green   = new(Color.FromRgb(0x16, 0xA3, 0x4A));
    private static readonly SolidColorBrush Red     = new(Color.FromRgb(0xDC, 0x26, 0x26));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is UploadState s
            ? s switch
            {
                UploadState.Success   => Green,
                UploadState.Failed    => Red,
                UploadState.Uploading => Blue,
                UploadState.Hashing   => Blue,
                _                     => Gray,
            }
            : Gray;

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => throw new NotSupportedException();
}

/// <summary>
/// 状态在参数列表里才可见。用法：Visibility="{Binding State,
/// Converter={StaticResource StateVisibility}, ConverterParameter=Uploading,Hashing}"
/// </summary>
public sealed class StateVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not UploadState state || parameter is not string wanted)
            return Visibility.Collapsed;

        foreach (string part in wanted.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(part.Trim(), state.ToString(), StringComparison.OrdinalIgnoreCase))
                return Visibility.Visible;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => throw new NotSupportedException();
}

/// <summary>非空字符串才可见。</summary>
public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => throw new NotSupportedException();
}

/// <summary>字节数 -> 人类可读大小。</summary>
public sealed class FileSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is long bytes ? UploadTask.FormatSize(bytes) : string.Empty;

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => throw new NotSupportedException();
}
