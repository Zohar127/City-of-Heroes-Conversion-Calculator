using CohConverter.Core.Data;
using CohConverter.Core.GameFiles;

namespace CohConverter.Core.Engine;

/// <summary>A price worked out from the sales history over the chosen window.</summary>
public readonly record struct WindowPrice(double Average, int Quantity);

/// <summary>Turns AH data plus the user's settings into the prices the solver uses.</summary>
public sealed class PriceBook
{
    public const string ConverterBucket = "11 S_Enhancementconverter 0";
    public const string CommonSalvageBucket = "11 S_SalvageGroupCommon 0";
    public const string UncommonSalvageBucket = "11 S_SalvageGroupUncommon 0";
    public const string RareSalvageBucket = "11 S_SalvageGroupRare 0";
    public const string CatalystBucket = "11 S_EnhancementCatalyst 0";
    public const string BoosterBucket = "11 S_Enhancementbooster 0";

    /// <summary>Used only when neither the AH nor the settings give a converter price.</summary>
    public const double FallbackConverterPrice = 60_000;

    private readonly MarketSnapshot? _snap;
    private readonly Dictionary<string, WindowPrice> _window = new(StringComparer.Ordinal);

    public PriceBook(MarketSnapshot? snapshot, CostSettings settings)
    {
        _snap = snapshot;
        Settings = settings;
    }

    public CostSettings Settings { get; }
    public MarketSnapshot? Snapshot => _snap;

    public MarketQuote? Quote(string bucket) => _snap?.Get(bucket);

    /// <summary>Record the average sale price over the chosen window, fetched from the sales history.</summary>
    public void SetWindowPrice(string bucket, WindowPrice price) => _window[bucket] = price;

    public bool HasWindowPrice(string bucket) => _window.ContainsKey(bucket);

    public WindowPrice? GetWindowPrice(string bucket) => _window.TryGetValue(bucket, out var w) ? w : null;

    /// <summary>
    /// The average over the chosen window when it has been fetched and had sales; otherwise the AH summary
    /// (24 hour median for Today, 7 day median for longer windows) with fallbacks.
    /// </summary>
    public double? Price(string bucket)
    {
        if (_window.TryGetValue(bucket, out var w) && w.Quantity > 0) return w.Average;
        var q = Quote(bucket);
        if (q is null) return null;
        return Settings.PriceWindow == PriceWindow.Today
            ? q.Median24h ?? q.Median7d ?? q.LatestSalePrice
            : q.Median7d ?? q.Median24h ?? q.LatestSalePrice;
    }

    /// <summary>Where the price came from, for display.</summary>
    public string PriceSource(string bucket)
    {
        var custom = bucket switch
        {
            ConverterBucket => Settings.ConverterPriceOverride,
            CatalystBucket => Settings.CatalystPriceOverride,
            BoosterBucket => Settings.BoosterPriceOverride,
            CommonSalvageBucket => Settings.CommonSalvagePriceOverride,
            UncommonSalvageBucket => Settings.UncommonSalvagePriceOverride,
            RareSalvageBucket => Settings.RareSalvagePriceOverride,
            _ => null
        };
        if (custom.HasValue) return "Settings override";
        if (_window.TryGetValue(bucket, out var w) && w.Quantity > 0)
            return $"average of {w.Quantity} sale{(w.Quantity == 1 ? "" : "s")} {WindowLabel(Settings.PriceWindow)}";
        var q = Quote(bucket);
        if (CommonBuckets.Contains(bucket) && Price(bucket) is null) return "fallback estimate";
        if (q is null) return "no AH data";
        if (Settings.PriceWindow == PriceWindow.Today && q.Median24h is not null) return "24h median";
        if (q.Median7d is not null) return "7 day median";
        if (q.Median24h is not null) return "24h median";
        return q.LatestSalePrice is not null ? "last sale" : "no sales";
    }

    public static string WindowLabel(PriceWindow w) => w switch
    {
        PriceWindow.Today => "in the last 24 hours",
        PriceWindow.ThisWeek => "in the last 7 days",
        PriceWindow.ThisMonth => "in the last 30 days",
        _ => "in the last year",
    };

    public bool IsLiquid(string bucket) => (Quote(bucket)?.Sales7d ?? 0) >= Settings.MinSales7d;

    public double ConverterPrice => Settings.ConverterPriceOverride ?? Price(ConverterBucket) ?? FallbackConverterPrice;
    public double CommonSalvagePrice => Settings.CommonSalvagePriceOverride ?? Price(CommonSalvageBucket) ?? 1_000;
    public double UncommonSalvagePrice => Settings.UncommonSalvagePriceOverride ?? Price(UncommonSalvageBucket) ?? 10_000;
    public double RareSalvagePrice => Settings.RareSalvagePriceOverride ?? Price(RareSalvageBucket) ?? 500_000;
    public double CatalystPrice => Settings.CatalystPriceOverride ?? Price(CatalystBucket) ?? 650_000;
    public double BoosterPrice => Settings.BoosterPriceOverride ?? Price(BoosterBucket) ?? 900_000;

    // Only accept sales in the chosen window for recipes and enhancements in live calculations.
    public bool RequireWindowForItems { get; internal set; }
    private double? ItemPrice(string bucket) =>
        RequireWindowForItems && GetWindowPrice(bucket) is not { Quantity: > 0 } ? null : Price(bucket);

    public double? RecipePrice(Piece p) => ItemPrice(p.RecipeBucket);
    public double? EnhancementPrice(Piece p) => ItemPrice(p.EnhancementBucket);

    /// <summary>Exact recipes from the user's install, when a Homecoming folder is set. Null means estimates only.</summary>
    public RecipeLibrary? Recipes { get; init; }

    public static string SalvageBucket(SalvageTier tier) => tier switch
    {
        SalvageTier.Common => CommonSalvageBucket,
        SalvageTier.Uncommon => UncommonSalvageBucket,
        _ => RareSalvageBucket,
    };

    public double SalvagePrice(SalvageTier tier) => tier switch
    {
        SalvageTier.Common => CommonSalvagePrice,
        SalvageTier.Uncommon => UncommonSalvagePrice,
        _ => RareSalvagePrice,
    };

    /// <summary>
    /// What crafting this piece's recipe at this level takes. Uses the game's own recipe (named salvage and the
    /// real crafting fee) when the install is readable, otherwise the estimate table in Settings.
    /// </summary>
    public CraftBreakdown? Craft(Piece piece, int level)
    {
        if (piece.Set.IsAttunedOnly || !piece.Set.CoversLevel(level)) return null;
        if (Recipes is not null)
        {
            var r = Recipes.Get(piece.BoostKey, level);
            if (r is null) return null;
            var lines = r.Salvage
                .Select(x => new CraftSalvageLine(x.DisplayName, x.Count, x.Tier, SalvagePrice(x.Tier), SalvageBucket(x.Tier)))
                .ToList();
            return new CraftBreakdown(r.CraftFee, lines, true, r.RecipeName);
        }

        var row = Settings.RowFor(piece.Set.Rarity);
        if (row is null) return null;
        var est = new List<CraftSalvageLine>();
        if (row.Salvage.Common > 0) est.Add(new("Common invention salvage", row.Salvage.Common, SalvageTier.Common, CommonSalvagePrice, CommonSalvageBucket));
        if (row.Salvage.Uncommon > 0) est.Add(new("Uncommon invention salvage", row.Salvage.Uncommon, SalvageTier.Uncommon, UncommonSalvagePrice, UncommonSalvageBucket));
        if (row.Salvage.Rare > 0) est.Add(new("Rare invention salvage", row.Salvage.Rare, SalvageTier.Rare, RareSalvagePrice, RareSalvageBucket));
        return new CraftBreakdown(CostSettings.InterpolateFee(row.Fees, level), est, false, null);
    }

    /// <summary>Crafting fee plus salvage, or null when nothing says how to craft it.</summary>
    public (double Fee, double Salvage)? CraftCost(Piece piece, int level) =>
        Craft(piece, level) is { } c ? (c.Fee, c.SalvageTotal) : null;

    /// <summary>The non-enhancement buckets every plan uses.</summary>
    public static IEnumerable<string> CommonBuckets =>
        new[] { ConverterBucket, CommonSalvageBucket, UncommonSalvageBucket, RareSalvageBucket, CatalystBucket, BoosterBucket };
}

/// <summary>One salvage line of a recipe, priced at its tier's AH price.</summary>
public sealed record CraftSalvageLine(string Name, int Count, SalvageTier Tier, double EachPrice, string Bucket)
{
    public double Total => Count * EachPrice;
}

/// <summary>Everything crafting one recipe costs. Exact is true when it came from the game's own recipe data.</summary>
public sealed record CraftBreakdown(double Fee, IReadOnlyList<CraftSalvageLine> Salvage, bool Exact, string? RecipeName)
{
    public double SalvageTotal => Salvage.Sum(s => s.Total);
}
