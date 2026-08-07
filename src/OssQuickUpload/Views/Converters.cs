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

/// <summary>UploadState -> 颜色（取自 Theme.xaml，不在这里写死色值）</summary>
public sealed class StateToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is UploadState s
            ? s switch
            {
                UploadState.Success   => ThemeBrushes.Success,
                UploadState.Failed    => ThemeBrushes.Danger,
                UploadState.Uploading => ThemeBrushes.Accent,
                UploadState.Hashing   => ThemeBrushes.Accent,
                _                     => ThemeBrushes.Faint,
            }
            : ThemeBrushes.Faint;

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
