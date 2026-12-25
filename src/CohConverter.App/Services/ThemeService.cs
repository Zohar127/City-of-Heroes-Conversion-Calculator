using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;

namespace CohConverter.App.Services;

/// <summary>One colour scheme. Every theme is an original palette: plain colours only, no game art.</summary>
public sealed record AppTheme(
    string Name,
    string Blurb,
    string WindowBg,
    string HeaderBg,
    string CardBg,
    string CardBorder,
    string PanelBg,
    string DrawerBg,
    string SubtleBg,
    string SubtleHover,
    string Accent,
    string OnAccent,
    string Muted,
    string Heading,
    string Body);

/// <summary>Swaps the brush resources the window binds to with DynamicResource.</summary>
public static class ThemeService
{
    public static IReadOnlyList<AppTheme> All { get; } = new[]
    {
        new AppTheme("Classic", "The original dark look with an orange accent.",
            WindowBg: "#12141A", HeaderBg: "#0E1015", CardBg: "#1B1F28", CardBorder: "#2A3040",
            PanelBg: "#161A22", DrawerBg: "#1E2330", SubtleBg: "#232A38", SubtleHover: "#2C3446",
            Accent: "#FF9A2E", OnAccent: "#12141A", Muted: "#8C93A3", Heading: "#9AA6BF", Body: "#D5DAE5"),

        new AppTheme("Hero", "Deep navy and steel with a bright blue accent.",
            WindowBg: "#0D1424", HeaderBg: "#091020", CardBg: "#142038", CardBorder: "#26385E",
            PanelBg: "#111B30", DrawerBg: "#172644", SubtleBg: "#1C2C4C", SubtleHover: "#25395F",
            Accent: "#4DA3FF", OnAccent: "#08101E", Muted: "#8A9BBD", Heading: "#A9C4F0", Body: "#DCE6F7"),

        new AppTheme("Villain", "Near-black and oxblood with a crimson accent.",
            WindowBg: "#140C0E", HeaderBg: "#0D0708", CardBg: "#1E1215", CardBorder: "#40222A",
            PanelBg: "#190F12", DrawerBg: "#24151A", SubtleBg: "#2C1A20", SubtleHover: "#3A222A",
            Accent: "#E5404F", OnAccent: "#140C0E", Muted: "#A38A90", Heading: "#D49AA4", Body: "#EADADD"),

        new AppTheme("Praetorian", "Polished slate and ivory with a gilded accent.",
            WindowBg: "#14171A", HeaderBg: "#0E1012", CardBg: "#1D2125", CardBorder: "#3A4148",
            PanelBg: "#181B1F", DrawerBg: "#20252A", SubtleBg: "#272D33", SubtleHover: "#323940",
            Accent: "#D9C27E", OnAccent: "#14171A", Muted: "#9A9F9A", Heading: "#E6DFC8", Body: "#ECEAE2"),
    };

    public static AppTheme Current { get; private set; } = All[0];

    /// <summary>Raised after a theme is applied, for anything that draws its own colours.</summary>
    public static event Action? Changed;

    public static AppTheme Find(string? name) =>
        All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static void Apply(string? name) => Apply(Find(name));

    public static void Apply(AppTheme t)
    {
        var app = Application.Current;
        if (app is null) return;
        var r = app.Resources;

        void Brush(string key, string hex) => r[key] = new SolidColorBrush(Color.Parse(hex));
        Brush("WindowBg", t.WindowBg);
        Brush("HeaderBg", t.HeaderBg);
        Brush("CardBg", t.CardBg);
        Brush("CardBorder", t.CardBorder);
        Brush("PanelBg", t.PanelBg);
        Brush("DrawerBg", t.DrawerBg);
        Brush("SubtleBg", t.SubtleBg);
        Brush("SubtleHover", t.SubtleHover);
        Brush("Accent", t.Accent);
        Brush("OnAccent", t.OnAccent);
        Brush("Muted", t.Muted);
        Brush("Heading", t.Heading);
        Brush("Body", t.Body);

        // Tint the stock controls (check boxes, toggles, selection) to match.
        var accent = Color.Parse(t.Accent);
        r["SystemAccentColor"] = accent;
        r["SystemAccentColorLight1"] = Mix(accent, Colors.White, 0.15);
        r["SystemAccentColorLight2"] = Mix(accent, Colors.White, 0.30);
        r["SystemAccentColorLight3"] = Mix(accent, Colors.White, 0.45);
        r["SystemAccentColorDark1"] = Mix(accent, Colors.Black, 0.15);
        r["SystemAccentColorDark2"] = Mix(accent, Colors.Black, 0.30);
        r["SystemAccentColorDark3"] = Mix(accent, Colors.Black, 0.45);

        Current = t;
        Changed?.Invoke();
    }

    public static IBrush BrushOf(string hex) => new SolidColorBrush(Color.Parse(hex));

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}
