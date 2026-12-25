using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace CohConverter.App.Services;

public static class Format
{
    public static readonly Avalonia.Data.Converters.IValueConverter IndentIfTrue =
        new Avalonia.Data.Converters.FuncValueConverter<bool, Avalonia.Thickness>(b => b ? new Avalonia.Thickness(12, 0, 0, 0) : default);

    public static readonly Avalonia.Data.Converters.IValueConverter OneIfTrue =
        new Avalonia.Data.Converters.FuncValueConverter<bool, double>(b => b ? 1.0 : 0.0);

    public static readonly Avalonia.Data.Converters.IValueConverter HexBrush =
        new Avalonia.Data.Converters.FuncValueConverter<string, Avalonia.Media.IBrush?>(h => h is null ? null : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(h)));

    public static readonly Avalonia.Data.Converters.IValueConverter BoldIfTrue =
        new Avalonia.Data.Converters.FuncValueConverter<bool, Avalonia.Media.FontWeight>(b => b ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal);

    /// <summary>Influence in the short style players use: 950, 12.5k, 3.25M, 1.2B.</summary>
    public static string Inf(double? v)
    {
        if (v is null || double.IsNaN(v.Value)) return "—";
        if (double.IsInfinity(v.Value)) return "∞";
        var x = v.Value;
        var sign = x < 0 ? "-" : "";
        x = Math.Abs(x);
        return sign + (x switch
        {
            >= 1e9 => (x / 1e9).ToString("0.##", CultureInfo.InvariantCulture) + "B",
            >= 1e6 => (x / 1e6).ToString("0.##", CultureInfo.InvariantCulture) + "M",
            >= 1e3 => (x / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + "k",
            _ => x.ToString("0", CultureInfo.InvariantCulture),
        });
    }

    public static string Num(double v, string fmt = "0.0") =>
        double.IsInfinity(v) ? "∞" : v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>"just now", "25 min ago", "3 h ago", "2 days ago"; empty when unknown.</summary>
    public static string Ago(DateTime? utc)
    {
        if (utc is not { } t) return "";
        var d = DateTime.UtcNow - t;
        if (d.TotalMinutes < 2) return "just now";
        if (d.TotalMinutes < 90) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 48) return $"{(int)Math.Round(d.TotalHours)} h ago";
        return $"{(int)d.TotalDays} days ago";
    }

    public static readonly IBrush Gold = new SolidColorBrush(Color.Parse("#FFD24A"));
    public static readonly IBrush Silver = new SolidColorBrush(Color.Parse("#C9D1DC"));
    public static readonly IBrush Bronze = new SolidColorBrush(Color.Parse("#D08A4E"));

    public static IBrush MedalBrush(CohConverter.Core.Engine.Medal m) => m switch
    {
        CohConverter.Core.Engine.Medal.Gold => Gold,
        CohConverter.Core.Engine.Medal.Silver => Silver,
        CohConverter.Core.Engine.Medal.Bronze => Bronze,
        _ => Brushes.Transparent,
    };

    public static string Pct(double v) => (v * 100).ToString(v < 0.1 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%";

    /// <summary>In-game style colors: white common, yellow uncommon, orange rare, purple very rare.</summary>
    public static IBrush RarityBrush(string? rarity) => rarity switch
    {
        "Uncommon" => Uncommon,
        "Rare" => Rare,
        "Very Rare" or "PvP" => VeryRare,
        "Archetype" or "Superior Archetype" => Archetype,
        "Winter Pack Series" or "Superior Winter Pack Series" => Winter,
        _ => Common,
    };

    public static readonly IBrush Common = new SolidColorBrush(Color.Parse("#F2F2F2"));
    public static readonly IBrush Uncommon = new SolidColorBrush(Color.Parse("#FFE14A"));
    public static readonly IBrush Rare = new SolidColorBrush(Color.Parse("#FF9A2E"));
    public static readonly IBrush VeryRare = new SolidColorBrush(Color.Parse("#C77DFF"));
    public static readonly IBrush Archetype = new SolidColorBrush(Color.Parse("#E07BFF"));
    public static readonly IBrush Winter = new SolidColorBrush(Color.Parse("#7FD3FF"));
}

public sealed class RarityBrushConverter : IValueConverter
{
    public static readonly RarityBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Format.RarityBrush(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
