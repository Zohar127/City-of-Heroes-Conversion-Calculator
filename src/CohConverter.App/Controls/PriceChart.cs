using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CohConverter.App.Services;
using CohConverter.Core.Engine;

namespace CohConverter.App.Controls;

/// <summary>Sale price over time, with the bid, list and break-even lines of a flip drawn across it.</summary>
public sealed class PriceChart : Control
{
    public static readonly StyledProperty<FlipAnalysis?> AnalysisProperty =
        AvaloniaProperty.Register<PriceChart, FlipAnalysis?>(nameof(Analysis));

    static PriceChart() => AffectsRender<PriceChart>(AnalysisProperty);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        CohConverter.App.Services.ThemeService.Changed += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CohConverter.App.Services.ThemeService.Changed -= InvalidateVisual;
        base.OnDetachedFromVisualTree(e);
    }

    public FlipAnalysis? Analysis
    {
        get => GetValue(AnalysisProperty);
        set => SetValue(AnalysisProperty, value);
    }

    private static readonly Typeface Face = new("Inter");
    private static IBrush Axis => CohConverter.App.Services.ThemeService.BrushOf(CohConverter.App.Services.ThemeService.Current.Muted);
    private static IBrush Grid => CohConverter.App.Services.ThemeService.BrushOf(CohConverter.App.Services.ThemeService.Current.CardBorder);
    private static readonly IBrush LineBrush = new SolidColorBrush(Color.Parse("#7FD3FF"));
    private static readonly IBrush BidBrush = new SolidColorBrush(Color.Parse("#5BD67A"));
    private static readonly IBrush ListBrush = new SolidColorBrush(Color.Parse("#FF9A2E"));
    private static readonly IBrush EvenBrush = new SolidColorBrush(Color.Parse("#C9CED8"));

    public override void Render(DrawingContext ctx)
    {
        var a = Analysis;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 80 || h < 60) return;
        if (a is null || a.Bars.Count == 0)
        {
            Text(ctx, "No sales in this window.", 8, h / 2 - 8, Axis, 12);
            return;
        }

        const double left = 58, right = 120, top = 8, bottom = 22;
        var pw = w - left - right;
        var ph = h - top - bottom;
        var bars = a.Bars;
        var breakEven = a.BidAt is { } bid ? bid / a.Keep : (double?)null;
        var values = bars.Select(b => b.Mean)
            .Concat(new[] { a.BidAt, a.ListAt, breakEven }.Where(v => v is not null).Select(v => v!.Value))
            .ToList();
        var lo = values.Min();
        var hi = values.Max();
        if (hi - lo < hi * 0.02) { lo *= 0.95; hi *= 1.05; }
        var pad = (hi - lo) * 0.08;
        lo = Math.Max(0, lo - pad);
        hi += pad;
        double Y(double v) => top + ph - (v - lo) / (hi - lo) * ph;

        var t0 = bars[0].StartUtc.Ticks;
        var t1 = Math.Max(t0 + 1, bars[^1].StartUtc.Ticks);
        double X(DateTime t) => left + (t.Ticks - t0) / (double)(t1 - t0) * pw;

        // Grid and price labels.
        var gridPen = new Pen(Grid, 1);
        for (var i = 0; i <= 4; i++)
        {
            var v = lo + (hi - lo) * i / 4;
            var y = Y(v);
            ctx.DrawLine(gridPen, new Point(left, y), new Point(left + pw, y));
            Text(ctx, Format.Inf(v), 4, y - 7, Axis, 11);
        }
        var local0 = bars[0].StartUtc.ToLocalTime();
        var local1 = bars[^1].StartUtc.ToLocalTime();
        var fmt = a.Days <= 1 ? "h tt" : "MMM d";
        Text(ctx, local0.ToString(fmt, CultureInfo.CurrentCulture), left, top + ph + 4, Axis, 11);
        var endLabel = local1.ToString(fmt, CultureInfo.CurrentCulture);
        Text(ctx, endLabel, left + pw - endLabel.Length * 6.2, top + ph + 4, Axis, 11);

        // Reference lines.
        void HLine(double? v, IBrush brush, string label)
        {
            if (v is not { } val) return;
            var y = Y(val);
            ctx.DrawLine(new Pen(brush, 1.2, new DashStyle(new double[] { 4, 3 }, 0)), new Point(left, y), new Point(left + pw, y));
            Text(ctx, $"{label} {Format.Inf(val)}", left + pw + 6, y - 7, brush, 11);
        }
        HLine(breakEven, EvenBrush, "break-even");
        HLine(a.BidAt, BidBrush, "bid");
        HLine(a.ListAt, ListBrush, "list");

        // Price line, with dots sized by how many sold.
        if (bars.Count > 1)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(X(bars[0].StartUtc), Y(bars[0].Mean)), false);
                foreach (var b in bars.Skip(1)) g.LineTo(new Point(X(b.StartUtc), Y(b.Mean)));
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, new Pen(LineBrush, 1.6), geo);
        }
        var maxQ = Math.Max(1, bars.Max(b => b.Quantity));
        foreach (var b in bars)
        {
            var r = 1.5 + 2.5 * Math.Sqrt(b.Quantity / (double)maxQ);
            ctx.DrawEllipse(LineBrush, null, new Point(bars.Count == 1 ? left + pw / 2 : X(b.StartUtc), Y(b.Mean)), r, r);
        }
    }

    private static void Text(DrawingContext ctx, string s, double x, double y, IBrush brush, double size)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush);
        ctx.DrawText(ft, new Point(x, y));
    }
}
