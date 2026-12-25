namespace CohConverter.Core.Engine;

public enum Medal
{
    None,
    Bronze,
    Silver,
    Gold,
}

/// <summary>A medal for one plan and the short reason shown when hovering over its star.</summary>
public sealed record MedalAward(Medal Medal, string Reason);

/// <summary>
/// Picks the best plan and grades the rest. A plan's score is its expected cost (or profit), adjusted for how bad an
/// unlucky run gets and for how hard the mule is to buy: a cheap plan that depends on luck or on an item nobody
/// sells shouldn't beat a slightly dearer plan that reliably works.
/// </summary>
public static class Medals
{
    /// <summary>How much an unlucky run (1 in 10) counts against a plan, as a share of its extra cost.</summary>
    public const double RiskWeight = 0.25;

    /// <summary>Below this many sales a week the mule counts as hard to buy.</summary>
    public const int ThinSales = 3;

    public const double SilverWithin = 0.10;
    public const double BronzeWithin = 0.30;

    /// <summary>Stars only mean something if they're rare: at most this many silvers and bronzes.</summary>
    public const int MaxSilver = 5;
    public const int MaxBronze = 10;

    public static IReadOnlyList<MedalAward> Assign(IReadOnlyList<PlanOption> options, PlanMode mode, double? buyOutright,
        Func<PlanOption, int> unluckyConverters, Func<double, string> money)
    {
        var n = options.Count;
        var awards = new MedalAward[n];
        if (n == 0) return awards;

        var unluckyCost = options.Select(o => o.MuleCost + unluckyConverters(o) * o.ConverterPrice + o.FinishingCost).ToArray();
        var thin = options.Select(o => o.BuySales7d < ThinSales).ToArray();

        // Higher score is better in both modes.
        var score = new double[n];
        var eligible = new bool[n];
        for (var i = 0; i < n; i++)
        {
            var o = options[i];
            var risk = Math.Max(0, unluckyCost[i] - o.TotalCost) * RiskWeight;
            if (mode == PlanMode.Resell)
            {
                var p = (o.Profit ?? double.MinValue) - risk;
                score[i] = thin[i] ? p * 0.85 : p;
                eligible[i] = o.Profit is > 0 && score[i] > 0;
            }
            else
            {
                var c = (o.TotalCost + risk) * (thin[i] ? 1.15 : 1.0);
                score[i] = -c;
                eligible[i] = buyOutright is not { } d || o.TotalCost < d;
            }
        }

        var best = Enumerable.Range(0, n).Where(i => eligible[i]).OrderByDescending(i => score[i]).DefaultIfEmpty(-1).First();
        for (var i = 0; i < n; i++)
        {
            if (!eligible[i] || best < 0)
            {
                awards[i] = new MedalAward(Medal.None, "");
                continue;
            }
            var o = options[i];
            var notes = new List<string>();
            if (thin[i]) notes.Add($"the starting IO is hard to buy ({o.BuySales7d} sold last week)");
            else notes.Add($"the starting IO sells often ({o.BuySales7d} last week)");
            var luck = $"an unlucky run (1 in 10) costs {money(unluckyCost[i])}";

            if (i == best)
            {
                var what = mode == PlanMode.Resell ? $"the most expected profit ({money(o.Profit ?? 0)})" : $"the lowest expected cost ({money(o.TotalCost)})";
                awards[i] = new MedalAward(Medal.Gold,
                    $"Best option: {what} once bad luck and how easy the starting IO is to buy are counted. {Upper(luck)}, and {notes[0]}.");
                continue;
            }

            // How far behind the best, as a share.
            var gap = (score[best] - score[i]) / Math.Abs(score[best]);
            var pct = $"{Math.Max(1, Math.Round(gap * 100)):0}%";
            var gapText = mode == PlanMode.Resell ? $"{pct} less profit than the best" : $"{pct} more than the best";
            if (gap <= SilverWithin && !thin[i])
                awards[i] = new MedalAward(Medal.Silver, $"Good option: only {gapText} after risk, {notes[0]}. {Upper(luck)}.");
            else if (gap <= BronzeWithin || (gap <= SilverWithin && thin[i]))
                awards[i] = new MedalAward(Medal.Bronze, $"Workable: {gapText} after risk{(thin[i] ? ", and " + notes[0] : "")}. {Upper(luck)}.");
            else
                awards[i] = new MedalAward(Medal.None, "");
        }
        // Keep only the best few silvers and bronzes; the rest lose their star.
        void Cap(Medal m, int max)
        {
            foreach (var i in Enumerable.Range(0, n).Where(i => awards[i].Medal == m).OrderByDescending(i => score[i]).Skip(max))
                awards[i] = new MedalAward(Medal.None, "");
        }
        Cap(Medal.Silver, MaxSilver);
        Cap(Medal.Bronze, MaxBronze);
        return awards;
    }

    private static string Upper(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
