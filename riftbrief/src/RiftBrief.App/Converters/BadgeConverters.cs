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
            "HOCH" or "GANK: HOCH" or "DU GEWINNST" or "EARLY DRUCK" or "CONTESTEN" or "LCU OK"
                or "LANE GEWINNBAR" or "GANK-GEFAHR GERING" => "#163326",
            "AGGRESSIV" or "TOP → BOT" or "BOT → TOP" or "WIR DRÜCKEN →" => "#132D3E",
            "MITTEL" or "GANK: MITTEL" or "SKILL-MATCHUP" or "AUSGEGLICHEN" or "AUSGEWOGEN" or "FLEX / INVADE" or "NUR MIT PRIO" or "LCU PRÜFEN"
                or "GANK-GEFAHR MITTEL" => "#362811",
            "MEIDEN" or "OUTSCALING" or "DEFENSIV" or "← GEGNER DRÜCKT" or "MEIDEN / CROSS-MAP" or "LCU FEHLT"
                or "SICHER SPIELEN" or "GANK-GEFAHR HOCH" => "#3A191D",
            "IGNORIEREN" or "WEAKSIDE" or "AUSGEGLICHEN ↔" or "LCU OFFLINE" => "#212A34",
            _ => "#1E293B"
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
            "HOCH" or "GANK: HOCH" or "DU GEWINNST" or "EARLY DRUCK" or "CONTESTEN" or "LCU OK"
                or "LANE GEWINNBAR" or "GANK-GEFAHR GERING" => "#22C55E",
            "AGGRESSIV" or "TOP → BOT" or "BOT → TOP" or "WIR DRÜCKEN →" => "#38BDF8",
            "MITTEL" or "GANK: MITTEL" or "SKILL-MATCHUP" or "AUSGEGLICHEN" or "AUSGEWOGEN" or "FLEX / INVADE" or "← GEGNER DRÜCKT" or "NUR MIT PRIO" or "LCU PRÜFEN"
                or "GANK-GEFAHR MITTEL" => "#F59E0B",
            "MEIDEN" or "OUTSCALING" or "DEFENSIV" or "MEIDEN / CROSS-MAP" or "LCU FEHLT"
                or "SICHER SPIELEN" or "GANK-GEFAHR HOCH" => "#EF4444",
            "IGNORIEREN" or "WEAKSIDE" or "LCU OFFLINE" => "#94A3B8",
            "AUSGEGLICHEN ↔" => "#CBD5E1",
            _ => "#E2E8F0"
        };

        return BrushHelper.FromHex(hex);
    }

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
    {
        var text = (raw ?? string.Empty).Trim().ToUpperInvariant();
        if (text.StartsWith("1V1: ", StringComparison.Ordinal))
        {
            return text[5..];
        }

        if (text.StartsWith("KRABBE: ", StringComparison.Ordinal))
        {
            return text[8..];
        }

        return text;
    }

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
