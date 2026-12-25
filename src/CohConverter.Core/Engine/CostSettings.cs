namespace CohConverter.Core.Engine;

/// <summary>The span of sales history used to price items.</summary>
public enum PriceWindow
{
    Today,
    ThisWeek,
    ThisMonth,
    ThisYear,
}

public enum PlanMode
{
    /// <summary>Craft the target to sell it: profit = recent sale price of the target, after fees, minus all costs.</summary>
    Resell,

    /// <summary>Craft the target to slot it: total cost, plus catalysts and boosters if wanted.</summary>
    Use,
}

/// <summary>Assumption about how the game picks a result from a conversion pool.</summary>
public enum OutcomeModel
{
    /// <summary>Every eligible enhancement is equally likely (sets with more pieces are hit more often).</summary>
    EachEnhancementEqual,

    /// <summary>Every eligible set is equally likely, then a piece within it.</summary>
    EachSetEqual,
}

/// <summary>Salvage a recipe needs, by tier. Homecoming has three invention salvage tiers.</summary>
public sealed class SalvageNeed
{
    public int Common { get; set; }
    public int Uncommon { get; set; }
    public int Rare { get; set; }
}

/// <summary>Crafting fee at a given recipe level; fees between rows are interpolated.</summary>
public sealed class FeePoint
{
    public int Level { get; set; }
    public double Fee { get; set; }
}

public sealed class CraftCostRow
{
    /// <summary>"Uncommon", "Rare", "Very Rare", "PvP", or "None" (event sets).</summary>
    public string Rarity { get; set; } = "";
    public List<FeePoint> Fees { get; set; } = new();
    public SalvageNeed Salvage { get; set; } = new();
}

/// <summary>Everything the user can tune. Saved to disk by the app.</summary>
public sealed class CostSettings
{
    public PriceWindow PriceWindow { get; set; } = PriceWindow.Today;
    public OutcomeModel OutcomeModel { get; set; } = OutcomeModel.EachSetEqual;

    /// <summary>Leave null to use the AH price of Enhancement Converters.</summary>
    public double? ConverterPriceOverride { get; set; }

    public double? CommonSalvagePriceOverride { get; set; }
    public double? UncommonSalvagePriceOverride { get; set; }
    public double? RareSalvagePriceOverride { get; set; }
    public double? CatalystPriceOverride { get; set; }
    public double? BoosterPriceOverride { get; set; }

    /// <summary>Share of the sale price lost to AH fees when you sell (flip mode).</summary>
    public double AuctionFeePercent { get; set; } = 10;

    /// <summary>Ignore recipes and enhancements with fewer sales than this in the last 7 days.</summary>
    public int MinSales7d { get; set; } = 1;

    /// <summary>Also consider buying a cheap crafted/attuned enhancement as the mule instead of a recipe.</summary>
    public bool AllowEnhancementMules { get; set; } = true;

    /// <summary>Lowest and highest level the tool may craft a mule at.</summary>
    public int MinCraftLevel { get; set; } = 10;
    public int MaxCraftLevel { get; set; } = 50;

    public List<CraftCostRow> CraftCosts { get; set; } = DefaultCraftCosts();

    /// <summary>
    /// Starting estimates only. The in-game invention table shows the real fee and salvage for a recipe;
    /// enter those here to make the results exact.
    /// </summary>
    public static List<CraftCostRow> DefaultCraftCosts() => new()
    {
        new CraftCostRow
        {
            Rarity = "Uncommon",
            Fees = Points((10, 20_000), (15, 30_000), (20, 50_000), (25, 80_000), (30, 130_000), (35, 200_000), (40, 300_000), (45, 430_000), (50, 600_000)),
            Salvage = new SalvageNeed { Common = 1, Uncommon = 1 },
        },
        new CraftCostRow
        {
            Rarity = "Rare",
            Fees = Points((10, 40_000), (15, 60_000), (20, 100_000), (25, 160_000), (30, 250_000), (35, 380_000), (40, 550_000), (45, 750_000), (50, 1_000_000)),
            Salvage = new SalvageNeed { Uncommon = 1, Rare = 1 },
        },
        new CraftCostRow { Rarity = "Very Rare", Fees = Points((50, 1_500_000)), Salvage = new SalvageNeed { Rare = 2 } },
        new CraftCostRow { Rarity = "PvP", Fees = Points((10, 100_000), (50, 1_500_000)), Salvage = new SalvageNeed { Rare = 2 } },
        new CraftCostRow
        {
            Rarity = "None",
            Fees = Points((10, 20_000), (30, 130_000), (50, 600_000)),
            Salvage = new SalvageNeed { Common = 1, Uncommon = 1 },
        },
    };

    private static List<FeePoint> Points(params (int L, double F)[] pts) =>
        pts.Select(p => new FeePoint { Level = p.L, Fee = p.F }).ToList();

    public CraftCostRow? RowFor(string rarity) =>
        CraftCosts.FirstOrDefault(r => string.Equals(r.Rarity, rarity, StringComparison.OrdinalIgnoreCase));

    /// <summary>Crafting fee at a level, linearly interpolated between table rows and clamped at the ends.</summary>
    public static double InterpolateFee(IReadOnlyList<FeePoint> fees, int level)
    {
        if (fees.Count == 0) return 0;
        var pts = fees.OrderBy(f => f.Level).ToList();
        if (level <= pts[0].Level) return pts[0].Fee;
        if (level >= pts[^1].Level) return pts[^1].Fee;
        for (var i = 1; i < pts.Count; i++)
        {
            if (level <= pts[i].Level)
            {
                var a = pts[i - 1];
                var b = pts[i];
                var t = (double)(level - a.Level) / (b.Level - a.Level);
                return a.Fee + t * (b.Fee - a.Fee);
            }
        }
        return pts[^1].Fee;
    }
}
