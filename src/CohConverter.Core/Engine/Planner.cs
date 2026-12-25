using CohConverter.Core.Data;

namespace CohConverter.Core.Engine;

public enum MuleSource
{
    /// <summary>Buy the recipe and craft it.</summary>
    Recipe,

    /// <summary>Buy the finished enhancement on the AH at the chosen level.</summary>
    Enhancement,
}

/// <summary>One way to get the target: buy this mule at this level, then follow the conversion policy.</summary>
public sealed class PlanOption
{
    public required Piece Start { get; init; }
    public required int Level { get; init; }
    public required MuleSource Source { get; init; }
    public required double BuyPrice { get; init; }
    public double CraftFee { get; init; }
    public double SalvageCost { get; init; }
    public required double ExpectedConverters { get; init; }
    public required double ConverterPrice { get; init; }
    public required TargetSolution Solution { get; init; }
    public int BuySales7d { get; init; }
    public int BuyQtyForSale { get; init; }

    /// <summary>How many the AH has open bids for: other buyers you compete with.</summary>
    public int BuyQtyBidFor { get; init; }

    /// <summary>Buy the target from its shared AH bucket in attuned form.</summary>
    public bool BuyAttuned { get; init; }

    /// <summary>Use mode: catalyst and boosters added after converting.</summary>
    public double FinishingCost { get; init; }

    /// <summary>Resell mode: expected sale proceeds of the target after AH fees.</summary>
    public double? ExpectedSale { get; init; }

    public double MuleCost => BuyPrice + CraftFee + SalvageCost;
    public double ConverterCost => ExpectedConverters * ConverterPrice;
    public double TotalCost => MuleCost + ConverterCost + FinishingCost;
    public double? Profit => ExpectedSale is { } sale ? sale - TotalCost : null;
    public int StartState => Solution.Model.StateOf(Start)!.Value;
    public ConvAction? FirstAction => Solution.BestAction(StartState);
}

/// <summary>Where the mule comes from: craft it from a recipe, buy it already made, or compare both.</summary>
public enum MuleChoice
{
    Both,
    CraftOnly,
    BuyOnly,
}

public sealed class PlanRequest
{
    public MuleChoice Mules { get; init; } = MuleChoice.Both;

    /// <summary>Any of these pieces counts as done (one piece, or a whole set).</summary>
    public required IReadOnlyList<Piece> Targets { get; init; }

    /// <summary>The level range you are happy to receive the target at. Conversions keep level, so this is also the craft level.</summary>
    public int MinLevel { get; init; } = 1;
    public int MaxLevel { get; init; } = 50;

    public int MaxResults { get; init; } = 100;

    public PlanMode Mode { get; init; } = PlanMode.Use;

    /// <summary>Use mode: attune the result with an Enhancement Catalyst.</summary>
    public bool Attune { get; init; }

    /// <summary>Use mode: number of Enhancement Boosters to apply (0 to 5).</summary>
    public int Boosters { get; init; }
}

public sealed class PlanResult
{
    public required IReadOnlyList<PlanOption> Options { get; init; }

    /// <summary>Direct purchase total including requested boosters. Attuned targets use the same AH price.</summary>
    public double? BuyTargetDirectly { get; init; }
    public Piece? BuyTargetDirectlyPiece { get; init; }

    /// <summary>Cheapest way to craft one of the targets from its own recipe, for comparison. It also appears in the options list.</summary>
    public PlanOption? CraftTargetDirectly { get; init; }

    /// <summary>The best plan of each kind, for the side-by-side line above the list.</summary>
    public PlanOption? BestCrafted { get; init; }
    public PlanOption? BestBought { get; init; }
    public required IReadOnlyList<int> LevelsChecked { get; init; }
}

public static class Planner
{
    public static PlanResult FindPaths(GameData data, PriceBook prices, PlanRequest req, CancellationToken ct = default)
    {
        if (req.Targets.Count == 0) throw new ArgumentException("Select at least one target.", nameof(req));
        if (req.Mode == PlanMode.Use && req.Attune && req.Boosters != 0)
            throw new ArgumentException("Attuned enhancements cannot be boosted.", nameof(req));
        var s = prices.Settings;
        var targetSets = req.Targets.Select(t => t.Set).Distinct().ToHashSet();
        var targetPieces = req.Targets.ToHashSet();

        var lo = Math.Max(Math.Max(req.MinLevel, s.MinCraftLevel), targetSets.Min(t => t.MinLevel));
        var hi = Math.Min(Math.Min(req.MaxLevel, s.MaxCraftLevel), targetSets.Max(t => t.MaxLevel));
        var conv = prices.ConverterPrice;

        var attune = req.Mode == PlanMode.Use && req.Attune;
        var finishing = req.Mode == PlanMode.Use
            ? (req.Attune ? prices.CatalystPrice : 0) + Math.Clamp(req.Boosters, 0, 5) * prices.BoosterPrice
            : 0;
        var keepShare = 1 - s.AuctionFeePercent / 100.0;
        var best = new Dictionary<(Piece, MuleSource), PlanOption>();
        var levels = new List<int>();

        for (var level = lo; level <= hi; level++)
        {
            ct.ThrowIfCancellationRequested();
            if (!targetSets.Any(t => t.CoversLevel(level))) continue;

            var model = LevelModel.Build(data, level, s, set => targetSets.Contains(set));
            var isTarget = model.States.Select(st => st.Piece is not null && targetPieces.Contains(st.Piece)).ToArray();
            if (!isTarget.Any(x => x)) continue;
            levels.Add(level);
            // A missing price for any possible terminal outcome makes expected profit unknown.
            if (req.Mode == PlanMode.Resell && model.States.Any(st =>
                isTarget[st.Id] && prices.EnhancementPrice(st.Piece!) is null)) continue;
            TargetSolution sol;
            double[]? sale = null;
            if (req.Mode == PlanMode.Resell)
            {
                var targetSale = model.States.Select(st => st.Piece is not null && targetPieces.Contains(st.Piece)
                    ? (prices.EnhancementPrice(st.Piece) ?? 0) * keepShare
                    : 0).ToArray();
                sol = TargetSolver.Solve(model, isTarget, targetSale, conv);
                sale = ExpectedEndValue(sol, targetSale);
            }
            else sol = TargetSolver.Solve(model, isTarget);

            foreach (var set in model.Sets)
            {
                foreach (var piece in set.Pieces)
                {
                    var craft = prices.CraftCost(piece, level);
                    var st = model.StateOf(piece)!.Value;
                    var ev = sol.ExpectedConverters[st];
                    if (double.IsInfinity(ev)) continue;

                    if (req.Mules != MuleChoice.BuyOnly && craft is { } c && prices.RecipePrice(piece) is { } rp && prices.IsLiquid(piece.RecipeBucket))
                    {
                        var q = prices.Quote(piece.RecipeBucket);
                        Keep(best, new PlanOption
                        {
                            Start = piece, Level = level, Source = MuleSource.Recipe, BuyPrice = rp,
                            CraftFee = c.Fee, SalvageCost = c.Salvage, ExpectedConverters = ev, ConverterPrice = conv,
                            FinishingCost = finishing, ExpectedSale = sale?[st],
                            Solution = sol, BuySales7d = q?.Sales7d ?? 0, BuyQtyForSale = q?.QtyForSale ?? 0, BuyQtyBidFor = q?.QtyBidFor ?? 0,
                        });
                    }

                    if (req.Mules != MuleChoice.CraftOnly && prices.EnhancementPrice(piece) is { } ep && prices.IsLiquid(piece.EnhancementBucket))
                    {
                        var q = prices.Quote(piece.EnhancementBucket);
                        var buyAttuned = attune && targetPieces.Contains(piece);
                        Keep(best, new PlanOption
                        {
                            Start = piece, Level = level, Source = MuleSource.Enhancement, BuyPrice = ep,
                            ExpectedConverters = ev, ConverterPrice = conv, Solution = sol,
                            BuyAttuned = buyAttuned, FinishingCost = buyAttuned ? 0 : finishing, ExpectedSale = sale?[st],
                            BuySales7d = q?.Sales7d ?? 0, BuyQtyForSale = q?.QtyForSale ?? 0, BuyQtyBidFor = q?.QtyBidFor ?? 0,
                        });
                    }
                }
            }
        }

        var direct = req.Targets
            .Where(t => !t.Set.IsAttunedOnly && levels.Any(t.Set.CoversLevel))
            .Select(t => (t, p: prices.EnhancementPrice(t)))
            .Where(x => x.p is not null)
            .OrderBy(x => x.p)
            .FirstOrDefault();

        // Ticked targets are listed too: crafting the target from its own recipe can be the cheapest path.
        // Buying a finished target to resell it is flipping, not converting, so that row is left out of Resell mode.
        var mules = best.Values
            .Where(o => !(req.Mode == PlanMode.Resell && o.Source == MuleSource.Enhancement && targetPieces.Contains(o.Start)))
            .ToList();
        var craftDirect = best.Values
            .Where(o => targetPieces.Contains(o.Start) && o.Source == MuleSource.Recipe)
            .OrderBy(o => o.TotalCost)
            .FirstOrDefault();

        IEnumerable<PlanOption> Rank(IEnumerable<PlanOption> xs) =>
            (req.Mode == PlanMode.Resell ? xs.OrderByDescending(o => o.Profit ?? double.MinValue) : xs.OrderBy(o => o.TotalCost))
            .ThenBy(o => o.ExpectedConverters);
        var crafted = Rank(mules.Where(o => o.Source == MuleSource.Recipe)).ToList();
        var bought = Rank(mules.Where(o => o.Source == MuleSource.Enhancement)).ToList();

        // When comparing both, keep room for the best finished enhancements so cheaper recipes don't crowd them out.
        var reserve = Math.Min(bought.Count, Math.Min(req.MaxResults / 2, Math.Max(10, req.MaxResults / 4)));
        var options = Rank(mules).Take(req.MaxResults).ToList();
        var shown = options.Count(o => o.Source == MuleSource.Enhancement);
        if (req.Mules == MuleChoice.Both && shown < reserve)
        {
            var extra = bought.Except(options).Take(reserve - shown).ToList();
            var drop = options.Where(o => o.Source == MuleSource.Recipe).Reverse().Take(Math.Max(0, options.Count + extra.Count - req.MaxResults)).ToHashSet();
            options = Rank(options.Where(o => !drop.Contains(o)).Concat(extra)).ToList();
        }

        return new PlanResult
        {
            CraftTargetDirectly = craftDirect,
            BestCrafted = crafted.FirstOrDefault(),
            BestBought = bought.FirstOrDefault(),
            Options = options,
            BuyTargetDirectly = direct.p + (attune ? 0 : finishing),
            BuyTargetDirectlyPiece = direct.t,
            LevelsChecked = levels,
        };
    }

    /// <summary>
    /// Expected value of where the plan ends: E(s) = sum over outcomes of P * E(next), with E(target) given.
    /// </summary>
    public static double[] ExpectedEndValue(TargetSolution sol, double[] targetValue)
    {
        var n = sol.Model.States.Count;
        var result = new double[n];
        var free = Enumerable.Range(0, n).Where(i => !sol.IsTarget[i] && sol.Policy[i] >= 0).ToArray();
        for (var i = 0; i < n; i++) if (sol.IsTarget[i]) result[i] = targetValue[i];
        if (free.Length == 0) return result;
        var idx = free.Select((s, i) => (s, i)).ToDictionary(t => t.s, t => t.i);
        var a = new double[free.Length, free.Length];
        var b = new double[free.Length];
        for (var i = 0; i < free.Length; i++)
        {
            a[i, i] = 1;
            foreach (var o in sol.BestAction(free[i])!.Outcomes)
            {
                if (idx.TryGetValue(o.State, out var j)) a[i, j] -= o.P;
                else if (sol.IsTarget[o.State]) b[i] += o.P * targetValue[o.State];
            }
        }
        var x = LinearAlgebra.Solve(a, b);
        for (var i = 0; i < free.Length; i++) result[free[i]] = x[i];
        return result;
    }

    /// <summary>For each start piece and source keep only the cheapest level.</summary>
    private static void Keep(Dictionary<(Piece, MuleSource), PlanOption> best, PlanOption o)
    {
        var key = (o.Start, o.Source);
        if (!best.TryGetValue(key, out var cur) || Better(o, cur))
            best[key] = o;
    }

    private static bool Better(PlanOption a, PlanOption b) =>
        a.Profit is { } pa && b.Profit is { } pb ? pa > pb + 1e-6 : a.TotalCost < b.TotalCost - 1e-6;
}
