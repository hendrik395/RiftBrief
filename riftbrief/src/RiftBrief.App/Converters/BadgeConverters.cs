using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Media = System.Windows.Media;

namespace RiftBrief.App.Converters;

public enum CockpitStatusPhase
{
    Waiting,
    Connected,
    Loading,
    Ready,
    Error
}

public sealed class BadgeBackgroundConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = BrushHelper.NormalizeBadgeKey(value?.ToString());
        var hex = text switch
        {
            // Blue: Own team / own prio / own pathing
            "◀ WIR" or "ALLY_PRIO" or "TOP → BOT" or "BOT → TOP" or "TOP -> BOT" or "BOT -> TOP" => "#132D3E",
            // Red: Enemy prio / enemy identity
            "GEGNER ▶" or "ENEMY_PRIO" => "#3A191D",
            // Green: Target lane / clear free scuttle or contest opportunity
            "ZIEL" or "2:55 CONTESTEN" or "CONTEST" or "CROSS-MAP · FREE BOT" or "CROSS-MAP · FREE TOP" or "CROSS_MAP_FREE" => "#163326",
            _ when text.StartsWith("ZIEL:", StringComparison.Ordinal) => "#163326",
            // Amber: Warnings, scuttle caution, strategic mode tags
            "2:55 NUR MIT PRIO" or "PRIO_DEPENDENT" or "2:55 AVOID/TRADE" or "AVOID_CROSSMAP" or "FLEX"
                or "VOLATILE-LANE-SNOWBALL" or "INVADE" or "CROSS-MAP / DRAGON" or "MIRROR / COUNTER-GANK" => "#362811",
            // Gray: Neutral / meta
            "EVEN" => "#212A34",
            _ => "#212A34"
        };

        return BrushHelper.FromHex(hex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BadgeForegroundConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = BrushHelper.NormalizeBadgeKey(value?.ToString());
        var hex = text switch
        {
            // Blue: Own team / own prio / own pathing
            "◀ WIR" or "ALLY_PRIO" or "TOP → BOT" or "BOT → TOP" or "TOP -> BOT" or "BOT -> TOP" => "#38BDF8",
            // Red: Enemy prio / enemy identity
            "GEGNER ▶" or "ENEMY_PRIO" => "#F87171",
            // Green: Target lane / clear free scuttle or contest opportunity
            "ZIEL" or "2:55 CONTESTEN" or "CONTEST" or "CROSS-MAP · FREE BOT" or "CROSS-MAP · FREE TOP" or "CROSS_MAP_FREE" => "#22C55E",
            _ when text.StartsWith("ZIEL:", StringComparison.Ordinal) => "#22C55E",
            // Amber: Warnings, scuttle caution, strategic mode tags
            "2:55 NUR MIT PRIO" or "PRIO_DEPENDENT" or "2:55 AVOID/TRADE" or "AVOID_CROSSMAP" or "FLEX"
                or "VOLATILE-LANE-SNOWBALL" or "INVADE" or "CROSS-MAP / DRAGON" or "MIRROR / COUNTER-GANK" => "#F59E0B",
            // Gray: Neutral / meta
            "EVEN" => "#94A3B8",
            _ => "#CBD5E1"
        };

        return BrushHelper.FromHex(hex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class GankabilityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var score = value is int i ? i : 0;
        var hex = score >= 75 ? "#22C55E" : score >= 55 ? "#F59E0B" : "#64748B";
        return BrushHelper.FromHex(hex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToLaneOpacityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool isTarget && isTarget ? 1.0 : 0.68;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StatusPhaseToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var phase = value is CockpitStatusPhase p ? p : CockpitStatusPhase.Waiting;
        var hex = phase switch
        {
            CockpitStatusPhase.Connected => "#38BDF8",
            CockpitStatusPhase.Loading => "#F59E0B",
            CockpitStatusPhase.Ready => "#22C55E",
            CockpitStatusPhase.Error => "#EF4444",
            _ => "#64748B"
        };

        return BrushHelper.FromHex(hex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value?.ToString()) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class FilePathToImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var path = value as string;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

internal static class BrushHelper
{
    private static readonly Dictionary<string, Media.SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string NormalizeBadgeKey(string? raw)
        => (raw ?? string.Empty).Trim().ToUpperInvariant();

    public static Media.SolidColorBrush FromHex(string hex)
    {
        if (Cache.TryGetValue(hex, out var brush))
        {
            return brush;
        }

        var color = (Media.Color)Media.ColorConverter.ConvertFromString(hex);
        brush = new Media.SolidColorBrush(color);
        brush.Freeze();
        Cache[hex] = brush;
        return brush;
    }
}
