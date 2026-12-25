using CohConverter.Core.Data;

namespace CohConverter.Core.Engine;

/// <summary>
/// For every enhancement at one level: the best expected sale value if you may either sell it now
/// or keep converting (paying converters) and sell later.
/// </summary>
public sealed class FlipSolution
{
    public FlipSolution(LevelModel model, double[] sellNow, double[] value, int[] policy)
    {
        Model = model;
        SellNow = sellNow;
        Value = value;
        Policy = policy;
    }

    public LevelModel Model { get; }

    /// <summary>What selling this piece right now brings in after AH fees (0 when it doesn't sell).</summary>
    public double[] SellNow { get; }

    /// <summary>Best expected proceeds, net of converters spent from here on.</summary>
    public double[] Value { get; }

    /// <summary>-1 = sell now, otherwise index into Model.Actions[state].</summary>
    public int[] Policy { get; }

    public ConvAction? BestAction(int s) => Policy[s] >= 0 ? Model.Actions[s][Policy[s]] : null;
}

public sealed class FlipOption
{
    public required Piece Start { get; init; }
    public required int Level { get; init; }
    public required MuleSource Source { get; init; }
    public required double BuyPrice { get; init; }
    public double CraftFee { get; init; }
    public double SalvageCost { get; init; }
    public required double ExpectedProceeds { get; init; }
    public required FlipSolution Solution { get; init; }
    public int BuySales7d { get; init; }
    public int BuyQtyForSale { get; init; }

    public double MuleCost => BuyPrice + CraftFee + SalvageCost;
    public double ExpectedProfit => ExpectedProceeds - MuleCost;
    public double ReturnOnCost => MuleCost > 0 ? ExpectedProfit / MuleCost : 0;
    public int StartState => Solution.Model.StateOf(Start)!.Value;
    public ConvAction? FirstAction => Solution.BestAction(StartState);
}

public sealed class FlipRunSummary
{
    public double MeanConverters { get; init; }
    public double MeanProceeds { get; init; }
    public double ChanceOfLoss { get; init; }
    public required IReadOnlyList<(Piece Piece, double Share, double NetSale)> SoldAs { get; init; }
}

public static class FlipFinder
{
    public static FlipSolution Solve(GameData data, PriceBook prices, int level)
    {
        var s = prices.Settings;
        var m = LevelModel.Build(data, level, s, _ => true);
        var n = m.States.Count;
        var cp = prices.ConverterPrice;
        var keep = 1 - s.AuctionFeePercent / 100.0;

        var sell = new double[n];
        for (var i = 0; i < n; i++)
        {
            var p = m.States[i].Piece!;
            sell[i] = prices.EnhancementPrice(p) is { } v && prices.IsLiquid(p.EnhancementBucket) ? v * keep : 0;
        }

        var value = (double[])sell.Clone();
        var policy = Enumerable.Repeat(-1, n).ToArray();
        // Value iteration from "sell now": values only rise, and each conversion costs converters, so it settles.
        for (var sweep = 0; sweep < 5000; sweep++)
        {
            var maxDelta = 0.0;
            for (var i = 0; i < n; i++)
            {
                var best = sell[i];
                var bestA = -1;
                var acts = m.Actions[i];
                for (var ai = 0; ai < acts.Count; ai++)
                {
                    var a = acts[ai];
                    var q = -a.Cost * cp;
                    foreach (var o in a.Outcomes) q += o.P * value[o.State];
                    if (q > best + 1e-6)
                    {
                        best = q;
                        bestA = ai;
                    }
                }
                maxDelta = Math.Max(maxDelta, best - value[i]);
                value[i] = best;
                policy[i] = bestA;
            }
            if (maxDelta < 0.5) break;
        }

        return new FlipSolution(m, sell, value, policy);
    }

    public static IReadOnlyList<FlipOption> FindFlips(GameData data, PriceBook prices, int minLevel, int maxLevel, int maxResults = 200, CancellationToken ct = default)
    {
        var s = prices.Settings;
        var results = new Dictionary<(Piece, MuleSource), FlipOption>();
        for (var level = Math.Max(minLevel, s.MinCraftLevel); level <= Math.Min(maxLevel, s.MaxCraftLevel); level++)
        {
            ct.ThrowIfCancellationRequested();
            var sol = Solve(data, prices, level);
            foreach (var set in sol.Model.Sets)
            {
                foreach (var piece in set.Pieces)
                {
                    var craft = prices.CraftCost(piece, level);
                    var st = sol.Model.StateOf(piece)!.Value;
                    var proceeds = sol.Value[st];

                    if (craft is { } c && prices.RecipePrice(piece) is { } rp && prices.IsLiquid(piece.RecipeBucket))
                    {
                        var q = prices.Quote(piece.RecipeBucket);
                        Keep(results, new FlipOption
                        {
                            Start = piece, Level = level, Source = MuleSource.Recipe, BuyPrice = rp, CraftFee = c.Fee,
                            SalvageCost = c.Salvage, ExpectedProceeds = proceeds, Solution = sol,
                            BuySales7d = q?.Sales7d ?? 0, BuyQtyForSale = q?.QtyForSale ?? 0,
                        });
                    }
                    if (s.AllowEnhancementMules && prices.EnhancementPrice(piece) is { } ep && prices.IsLiquid(piece.EnhancementBucket)
                        && sol.Policy[st] >= 0)
                    {
                        var q = prices.Quote(piece.EnhancementBucket);
                        Keep(results, new FlipOption
                        {
                            Start = piece, Level = level, Source = MuleSource.Enhancement, BuyPrice = ep,
                            ExpectedProceeds = proceeds, Solution = sol,
                            BuySales7d = q?.Sales7d ?? 0, BuyQtyForSale = q?.QtyForSale ?? 0,
                        });
                    }
                }
            }
        }
        return results.Values.OrderByDescending(o => o.ExpectedProfit).Take(maxResults).ToList();
    }

    private static void Keep(Dictionary<(Piece, MuleSource), FlipOption> d, FlipOption o)
    {
        var key = (o.Start, o.Source);
        if (!d.TryGetValue(key, out var cur) || o.ExpectedProfit > cur.ExpectedProfit + 1e-6) d[key] = o;
    }

    public static FlipRunSummary Simulate(FlipSolution sol, int start, double muleCost, double converterPrice, int runs = 20_000, int seed = 777)
    {
        var rng = new Random(seed);
        var soldCounts = new Dictionary<int, int>();
        double totalConv = 0, totalProceeds = 0;
        var losses = 0;
        for (var r = 0; r < runs; r++)
        {
            var s = start;
            var conv = 0;
            for (var guard = 0; guard < 100_000; guard++)
            {
                var a = sol.BestAction(s);
                if (a is null) break;
                conv += a.Cost;
                var u = rng.NextDouble();
                var next = a.Outcomes[^1].State;
                foreach (var o in a.Outcomes)
                {
                    u -= o.P;
                    if (u <= 0) { next = o.State; break; }
                }
                s = next;
            }
            soldCounts[s] = soldCounts.TryGetValue(s, out var c) ? c + 1 : 1;
            totalConv += conv;
            var proceeds = sol.SellNow[s] - conv * converterPrice;
            totalProceeds += proceeds;
            if (proceeds < muleCost) losses++;
        }
        return new FlipRunSummary
        {
            MeanConverters = totalConv / runs,
            MeanProceeds = totalProceeds / runs,
            ChanceOfLoss = (double)losses / runs,
            SoldAs = soldCounts.OrderByDescending(kv => kv.Value)
                .Select(kv => (sol.Model.States[kv.Key].Piece!, (double)kv.Value / runs, sol.SellNow[kv.Key]))
                .ToList(),
        };
    }
}
