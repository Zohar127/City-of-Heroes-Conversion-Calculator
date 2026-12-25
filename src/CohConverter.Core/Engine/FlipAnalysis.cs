using CohConverter.Core.Data;

namespace CohConverter.Core.Engine;

/// <summary>One "if you buy at this price" row: the sale prices you need to break even or hit a margin, after fees.</summary>
public sealed record FlipBreakpoint(string Label, double BuyPrice, double BreakEven, double Plus10, double Plus25);

/// <summary>
/// Pure buy-low, relist-high analysis of one item from its sales history. All profits are after the AH fee,
/// which comes out of the sale price.
/// </summary>
public sealed class FlipAnalysis
{
    public required string Name { get; init; }
    public required string Bucket { get; init; }
    public required IReadOnlyList<PriceBar> Bars { get; init; }
    public required double FeePercent { get; init; }
    public required int Days { get; init; }

    public int Sold { get; init; }
    public int ListedNow { get; init; }

    /// <summary>When the Vault counted those listings; null if it didn't say.</summary>
    public DateTime? ListedObservedUtc { get; init; }
    public double? Low { get; init; }
    public double? P10 { get; init; }
    public double? P25 { get; init; }
    public double? Median { get; init; }
    public double? P75 { get; init; }
    public double? P90 { get; init; }
    public double? High { get; init; }
    public double? Latest { get; init; }

    /// <summary>Price change from the first to the last part of the window, as a fraction.</summary>
    public double? Trend { get; init; }

    public double Keep => 1 - FeePercent / 100.0;
    public double SalesPerDay => Days > 0 ? Sold / (double)Days : 0;
    public bool HasData => Median is not null;

    /// <summary>The plan: bid around the 25th percentile and list around the 75th.</summary>
    public double? BidAt => P25;
    public double? ListAt => P75;
    public double? ProfitEach => BidAt is { } b && ListAt is { } l ? l * Keep - b : null;
    public double? Margin => ProfitEach is { } p && BidAt is > 0 ? p / BidAt.Value : null;

    /// <summary>The most you can pay and still break even when you sell at the usual high (75th percentile).</summary>
    public double? MaxBid => ListAt is { } l ? l * Keep : null;

    /// <summary>The usual swing (75th over 25th percentile) beats the fee.</summary>
    public bool Profitable => ProfitEach is > 0;

    /// <summary>Days of sales it would take for everything listed now to clear, a rough wait to sell.</summary>
    public double? DaysToClear => SalesPerDay > 0 ? ListedNow / SalesPerDay : null;

    public IReadOnlyList<FlipBreakpoint> Breakpoints()
    {
        var rows = new List<FlipBreakpoint>();
        void Add(string label, double? buy)
        {
            if (buy is not { } b || b <= 0) return;
            rows.Add(new FlipBreakpoint(label, b, b / Keep, b * 1.10 / Keep, b * 1.25 / Keep));
        }
        Add("Lucky buy (10th percentile)", P10);
        Add("Patient bid (25th percentile)", P25);
        Add("Typical price (median)", Median);
        Add("Latest sale", Latest);
        return rows;
    }

    public static FlipAnalysis Analyze(string name, string bucket, IReadOnlyList<PriceBar> bars, MarketQuote? quote, double feePercent, int days,
        IEnumerable<VaultMarket.Sale>? transactions = null)
    {
        var sold = bars.Sum(b => b.Quantity);
        var distribution = transactions?.Select(s => new PriceBar(default, s.Price, null, null, s.Quantity)).ToArray();
        double? Pct(double p) => WeightedPercentile(distribution ?? bars, p);
        double? trend = null;
        if (bars.Count >= 4)
        {
            var third = Math.Max(1, bars.Count / 3);
            var first = Wavg(bars.Take(third));
            var last = Wavg(bars.Skip(bars.Count - third));
            if (first > 0) trend = (last - first) / first;
        }
        return new FlipAnalysis
        {
            Name = name,
            Bucket = bucket,
            Bars = bars,
            FeePercent = feePercent,
            Days = days,
            Sold = sold,
            ListedNow = quote?.QtyForSale ?? 0,
            ListedObservedUtc = quote?.SupplyObservedUtc,
            Low = bars.Count > 0 ? bars.Min(b => b.Low ?? b.Mean) : null,
            High = bars.Count > 0 ? bars.Max(b => b.High ?? b.Mean) : null,
            P10 = Pct(0.10),
            P25 = Pct(0.25),
            Median = Pct(0.50),
            P75 = Pct(0.75),
            P90 = Pct(0.90),
            Latest = quote?.LatestSalePrice ?? (bars.Count > 0 ? bars[^1].Mean : null),
            Trend = trend,
        };
    }

    private static double Wavg(IEnumerable<PriceBar> bars)
    {
        double s = 0, q = 0;
        foreach (var b in bars)
        {
            s += b.Mean * b.Quantity;
            q += b.Quantity;
        }
        return q > 0 ? s / q : 0;
    }

    /// <summary>Percentile of sale prices, each bar's average counted once per item sold in it.</summary>
    public static double? WeightedPercentile(IReadOnlyList<PriceBar> bars, double p)
    {
        var sorted = bars.Where(b => b.Quantity > 0).OrderBy(b => b.Mean).ToList();
        var total = sorted.Sum(b => (double)b.Quantity);
        if (total <= 0) return null;
        var target = p * total;
        double run = 0;
        foreach (var b in sorted)
        {
            run += b.Quantity;
            if (run >= target) return b.Mean;
        }
        return sorted[^1].Mean;
    }
}
