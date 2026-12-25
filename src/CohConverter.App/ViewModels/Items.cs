using System.Linq;
using CohConverter.App.Services;
using CohConverter.Core.Data;
using CohConverter.Core.Engine;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CohConverter.App.ViewModels;

public sealed class SetItem
{
    public SetItem(EnhSet set) => Set = set;

    public EnhSet Set { get; }
    public Avalonia.Media.Imaging.Bitmap? Icon => IconService.Instance.Get(Set.Icon);
    public string Name => Set.DisplayName;
    public string Rarity => Set.Rarity;
    public string Info => Set.IsAttunedOnly
        ? $"{Set.Rarity} · {Set.Category}"
        : $"{Set.Rarity} · {Set.Category} · L{Set.MinLevel}–{Set.MaxLevel}";
}

public partial class PieceItem : ObservableObject
{
    public PieceItem(Piece piece) => Piece = piece;

    public Piece Piece { get; }
    public string Name => Piece.ShortName;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed class ResultRow
{
    public ResultRow(int rank, PlanOption o, PriceBook prices, double? buyOutright = null)
    {
        if (o.Profit is { } pf && o.TotalCost > 0)
        {
            TotalNote = $"return {Format.Pct(pf / o.TotalCost)}";
            TotalNoteGood = pf >= 0;
        }
        else if (buyOutright is { } d)
        {
            var save = d - o.TotalCost;
            TotalNote = System.Math.Abs(save) < 0.5 ? "" : save >= 0 ? $"saves {Format.Inf(save)}" : $"{Format.Inf(-save)} more";
            TotalNoteGood = save >= 0;
        }
        IsThin = o.BuySales7d < 3;
        Rank = rank;
        Option = o;
        MuleName = o.Start.Name;
        Icon = IconService.Instance.Get(o.Start.Set.Icon);
        MuleRarity = o.Start.Set.Rarity;
        var isTarget = o.FirstAction is null;
        How = o.BuyAttuned ? "Buy attuned" : (o.Source, isTarget) switch
        {
            (MuleSource.Recipe, true) => $"Craft target L{o.Level}",
            (MuleSource.Recipe, false) => $"Craft L{o.Level} recipe",
            (_, true) => $"Buy target L{o.Level}",
            _ => $"Buy finished L{o.Level}",
        };
        Buy = Format.Inf(o.BuyPrice);
        Craft = o.Source == MuleSource.Recipe ? Format.Inf(o.CraftFee + o.SalvageCost) : "—";
        Converters = Format.Num(o.ExpectedConverters);
        ConverterCost = Format.Inf(o.ConverterCost);
        Total = Format.Inf(o.TotalCost);
        Profit = o.Profit is { } p ? Format.Inf(p) : "";
        IsLoss = o.Profit is < 0;
        FirstStep = o.FirstAction is { } a ? ConversionCosts.Label(a.Kind).Replace("Convert within ", "Within ")
            : o.Source == MuleSource.Recipe ? "Craft the target" : "Buy the target";
        Liquidity = $"{o.BuySales7d} sold / 7d · {o.BuyQtyForSale} listed · {o.BuyQtyBidFor} bids";
    }

    public int Rank { get; }
    public PlanOption Option { get; }

    public Medal Medal { get; set; }
    public string MedalReason { get; set; } = "";
    public bool HasMedal => Medal != Medal.None;
    public bool IsGold => Medal == Medal.Gold;
    public Avalonia.Media.IBrush MedalBrush => Format.MedalBrush(Medal);
    public string MuleName { get; }
    public Avalonia.Media.Imaging.Bitmap? Icon { get; }
    public string MuleRarity { get; }
    public string How { get; }
    public string Buy { get; }
    public string Craft { get; }
    public string Converters { get; }
    public string ConverterCost { get; }
    public string Total { get; }

    /// <summary>Under the total: savings against buying the target outright, or return on spend when reselling.</summary>
    public string TotalNote { get; } = "";
    public bool TotalNoteGood { get; }
    public bool TotalNoteBad => TotalNote.Length > 0 && !TotalNoteGood;

    /// <summary>Hardly any recent sales, so the price is shaky and a bid may take a long time.</summary>
    public bool IsThin { get; }
    public string Profit { get; }
    public bool IsLoss { get; }
    public string FirstStep { get; }
    public string Liquidity { get; }
}

public sealed class StepRow
{
    public StepRow(PolicyStep s)
    {
        Holding = s.State.Label;
        Icon = IconService.Instance.Get(s.State.Set.Icon);
        HoldingRarity = s.State.Set.Rarity;
        Action = s.Action is { } a ? ConversionCosts.Label(a.Kind) : "";
        Visits = Format.Num(s.ExpectedVisits, "0.00");
        Remaining = Format.Num(s.ExpectedConvertersFromHere);
        Pool = s.Action is { } act
            ? string.Join(", ", act.Pool.OrderByDescending(p => p.Weight).Take(8).Select(p => $"{p.Set.DisplayName} {Format.Pct(p.Weight)}"))
              + (act.Pool.Count > 8 ? $", +{act.Pool.Count - 8} more" : "")
            : "";
    }

    public string Holding { get; }
    public Avalonia.Media.Imaging.Bitmap? Icon { get; }
    public string HoldingRarity { get; }
    public string Action { get; }
    public string Visits { get; }
    public string Remaining { get; }
    public string Pool { get; }
}

public sealed class CostLine
{
    public CostLine(string label, string value, string note = "", string? rarity = null)
    {
        Label = label;
        Value = value;
        Note = note;
        Rarity = rarity;
    }

    /// <summary>Set on salvage lines so the name shows in its tier color.</summary>
    public string? Rarity { get; }
    public bool IsSalvage => Rarity is not null;
    public bool IsHeading => Value.Length == 0;
    public string Label { get; }
    public string Value { get; }
    public string Note { get; }
}

/// <summary>One item in the flip list: what to bid, what to list at, and what's left after the fee.</summary>
public sealed class FlipRow
{
    public FlipRow(FlipAnalysis a, Piece piece)
    {
        Analysis = a;
        Name = a.Name;
        Icon = IconService.Instance.Get(piece.Set.Icon);
        Rarity = piece.Set.Rarity;
        Median = Format.Inf(a.Median);
        BidAt = Format.Inf(a.BidAt);
        ListAt = Format.Inf(a.ListAt);
        Profit = Format.Inf(a.ProfitEach);
        Margin = a.Margin is { } m ? Format.Pct(m) : "—";
        IsLoss = a.ProfitEach is < 0;
        PerDay = a.HasData ? Format.Num(a.SalesPerDay, a.SalesPerDay < 10 ? "0.0" : "0") : "0";
        Listed = a.ListedNow.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ListedAge = Format.Ago(a.ListedObservedUtc);
        Verdict = !a.HasData ? "No sales"
            : a.Sold < 5 ? "Too few sales to tell"
            : a.Profitable ? (a.Margin >= 0.15 ? "Worth flipping" : "Thin margin")
            : "Fee eats the swing";
    }

    public FlipAnalysis Analysis { get; }
    public string Name { get; }
    public Avalonia.Media.Imaging.Bitmap? Icon { get; }
    public string Rarity { get; }
    public string Median { get; }
    public string BidAt { get; }
    public string ListAt { get; }
    public string Profit { get; }
    public string Margin { get; }
    public bool IsLoss { get; }
    public string PerDay { get; }
    public string Listed { get; }

    /// <summary>How old the tracker's listing count is.</summary>
    public string ListedAge { get; }
    public string Verdict { get; }
}

public sealed class BreakpointRow
{
    public BreakpointRow(FlipBreakpoint b)
    {
        Label = b.Label;
        Buy = Format.Inf(b.BuyPrice);
        BreakEven = Format.Inf(b.BreakEven);
        Plus10 = Format.Inf(b.Plus10);
        Plus25 = Format.Inf(b.Plus25);
    }

    public string Label { get; }
    public string Buy { get; }
    public string BreakEven { get; }
    public string Plus10 { get; }
    public string Plus25 { get; }
}

/// <summary>A row in the set picker tree: a category, a set, or one enhancement of a set (like the AH browser).</summary>
public partial class TreeNode : ObservableObject
{
    private TreeNode(string title, string subtitle, string? rarity, EnhSet? set, Piece? piece)
    {
        Title = title;
        Subtitle = subtitle;
        Rarity = rarity;
        Set = set;
        Piece = piece;
    }

    public static TreeNode Category(string name, System.Collections.Generic.IEnumerable<TreeNode> sets)
    {
        var n = new TreeNode(name, "", null, null, null);
        foreach (var s in sets) n.Children.Add(s);
        return n;
    }

    public static TreeNode ForSet(EnhSet set, System.Func<Piece, bool>? showPiece = null)
    {
        var n = new TreeNode(set.DisplayName, $"{set.Rarity} · L{set.MinLevel}–{set.MaxLevel}", set.Rarity, set, null);
        foreach (var p in set.Pieces.Where(p => showPiece?.Invoke(p) ?? true))
            n.Children.Add(new TreeNode(p.ShortName, "", set.Rarity, set, p));
        return n;
    }

    public string Title { get; }
    public string Subtitle { get; }
    public string? Rarity { get; }
    public EnhSet? Set { get; }
    public Piece? Piece { get; }
    public bool IsCategory => Set is null;
    public bool IsSet => Set is not null && Piece is null;
    public bool IsPiece => Piece is not null;
    public bool HasSubtitle => Subtitle.Length > 0;
    public string CountText => IsCategory ? $"{Children.Count}" : "";
    public double IconSize => IsPiece ? 20 : 28;
    public Avalonia.Media.Imaging.Bitmap? Icon => Set is null ? null : IconService.Instance.Get(Set.Icon);
    public System.Collections.ObjectModel.ObservableCollection<TreeNode> Children { get; } = new();

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

/// <summary>One suggested craft-level band, shown under the target pieces.</summary>
public sealed class LevelTipRow
{
    /// <summary>A priced tip: crafting (or buying) the target itself beats every conversion path.</summary>
    public LevelTipRow(PlanOption direct, PlanOption? bestConversion, bool resell)
    {
        FromLevel = ToLevel = direct.Level;
        IsBest = true;
        InRange = true;
        ShowLevelButton = !direct.BuyAttuned;
        Button = $"Use L{direct.Level}";
        var what = direct.Source == MuleSource.Recipe
            ? $"Just craft the {direct.Start.Name} recipe at L{direct.Level}"
            : direct.BuyAttuned ? $"Buy {direct.Start.Name} attuned without a catalyst"
            : $"Just buy {direct.Start.Name} at L{direct.Level}";
        string vs;
        if (bestConversion is null) vs = "No conversion path was found.";
        else if (resell && direct.Profit is { } p && bestConversion.Profit is { } q)
            vs = $"Profit about {Format.Inf(p)}, {Format.Inf(p - q)} more than the best conversion.";
        else
            vs = $"About {Format.Inf(direct.TotalCost)}, {Format.Inf(bestConversion.TotalCost - direct.TotalCost)} less than the best conversion.";
        Text = $"{what}: no converters needed. {vs}";
        Tip = "This comparison includes any finishing costs for each route.";
    }

    public LevelTipRow(LevelAdvice a, bool best, bool inRange, int targetCount)
    {
        FromLevel = a.FromLevel;
        ToLevel = a.ToLevel;
        IsBest = best;
        InRange = inRange;
        Button = $"Use {a.Levels}";
        var starts = a.BestStarts.Count <= 3
            ? string.Join(" or ", a.BestStarts.Select(s => s.DisplayName))
            : $"{string.Join(", ", a.BestStarts.Take(2).Select(s => s.DisplayName))} or {a.BestStarts.Count - 2} more";
        var how = a.FirstAction is { } f ? ConversionCosts.Label(f.Kind).Replace("Convert within ", "within ") : "converting";
        var odds = a.HitChance >= 0.995 ? "always hits" : a.HitChance >= 0.01 ? $"hits {Format.Pct(a.HitChance)}" : "gets there in steps";
        Text = $"Start from {starts}, convert {how}: {odds}, about {Format.Num(a.BestConverters)} converters.";
        var pool = a.CategoryPool.Count > 0
            ? $"At {a.Levels} the category holds {a.CategoryPool.Count} sets: {string.Join(", ", a.CategoryPool.Select(s => s.DisplayName))}. "
            : "";
        Tip = pool + "Fewer sets in the pool means each conversion is more likely to give you what you want. "
              + "This uses only the game's conversion rules; press Calculate to see what each level costs with today's prices.";
    }

    public bool ShowLevelButton { get; } = true;
    public int FromLevel { get; }
    public int ToLevel { get; }
    public bool IsBest { get; }
    public bool InRange { get; }
    public string Button { get; }
    public string Text { get; }
    public string Tip { get; }
}
