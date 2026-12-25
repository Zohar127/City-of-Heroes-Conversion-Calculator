using System.Globalization;
using System.Text;
using CohConverter.Core.Data;

namespace CohConverter.Core.Engine;

/// <summary>What a simulated run costs. Break-even lines are null when the price is unknown.</summary>
public sealed record SimCosts(double StartCost, double ConverterPrice, double? BuyOutright, double? ResaleAfterFee,
    IReadOnlyDictionary<Piece, double?>? Proceeds = null, double FinishingCost = 0)
{
    public double Total(int converters) => StartCost + converters * ConverterPrice + FinishingCost;
    public double? Net(Piece target) => Proceeds is null ? ResaleAfterFee : Proceeds.GetValueOrDefault(target);
    public int? Ceiling(double? price) => price is { } value && ConverterPrice > 0
        ? (int)Math.Clamp(Math.Floor((value - Total(0)) / ConverterPrice), int.MinValue, int.MaxValue) : null;
    public int? UseBreakEven => Ceiling(BuyOutright);
    public int? ResellBreakEven => Ceiling(ResaleAfterFee);

    public double? RestartSavings(double heldNet, double replacement, double remaining, double fromStart) =>
        double.IsFinite(remaining) && double.IsFinite(fromStart)
            ? remaining * ConverterPrice - (replacement + fromStart * ConverterPrice - heldNet) : null;
}

public sealed record SimStats(
    int Runs, int Reached, double MeanConverters, int MedianConverters, int MinConverters, int MaxConverters, int P90Converters,
    double MeanCost, double BeatOutrightShare, double ProfitableShare);

public static class SimulatorReport
{
    public static SimStats Stats(IReadOnlyList<SimRun> runs, SimCosts costs)
    {
        if (runs.Count == 0) return new SimStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var conv = runs.Select(r => r.Converters).OrderBy(x => x).ToArray();
        int Pct(double q) => conv[Math.Min(conv.Length - 1, (int)Math.Ceiling(q * conv.Length) - 1)];
        var unknown = runs.Any(r => r.ReachedTarget && costs.Net(r.End) is null);
        return new SimStats(
            runs.Count,
            runs.Count(r => r.ReachedTarget),
            conv.Average(),
            Pct(0.5), conv[0], conv[^1], Pct(0.9),
            runs.Average(r => costs.Total(r.Converters)),
            costs.BuyOutright is { } price ? runs.Count(r => r.ReachedTarget && costs.Total(r.Converters) < price) / (double)runs.Count : double.NaN,
            unknown ? double.NaN : runs.Count(r => r.ReachedTarget && costs.Total(r.Converters) < costs.Net(r.End)) / (double)runs.Count);
    }

    /// <summary>A plain-text report: settings, summary, then every run with each IO created along the way.</summary>
    public static string Text(IReadOnlyList<SimRun> runs, SimCosts costs, string targetName, int level, string startHow,
        Func<double, string> money, int? maxRunsListed = null)
    {
        var sb = new StringBuilder();
        var st = Stats(runs, costs);
        string Pct(double v) => double.IsNaN(v) ? "n/a" : (v * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";

        sb.AppendLine($"Simulation report: {targetName}, level {level}");
        sb.AppendLine($"Starting IO: {startHow}, costs {money(costs.StartCost)}");
        if (costs.FinishingCost > 0) sb.AppendLine($"Finishing included in totals: {money(costs.FinishingCost)}");
        sb.AppendLine($"Converters: {money(costs.ConverterPrice)} each. Every run follows the best move at each step.");
        if (costs.BuyOutright is { } b)
            sb.AppendLine($"Buying the target outright: {money(b)}. Break-even: {Describe(costs.UseBreakEven)}.");
        if (costs.ResaleAfterFee is { } r)
            sb.AppendLine($"Selling the target after the fee: {money(r)}. Break-even: {Describe(costs.ResellBreakEven)}.");
        sb.AppendLine();
        sb.AppendLine($"Runs: {st.Runs}, reached a target: {st.Reached}");
        sb.AppendLine($"Converters: average {st.MeanConverters:0.0}, median {st.MedianConverters}, best {st.MinConverters}, worst {st.MaxConverters}, 9 in 10 within {st.P90Converters}");
        sb.AppendLine($"Average total cost: {money(st.MeanCost)}");
        if (costs.BuyOutright is not null) sb.AppendLine($"Runs cheaper than buying outright: {Pct(st.BeatOutrightShare)}");
        sb.AppendLine($"Runs that would sell at a profit after fees (by finished IO): {Pct(st.ProfitableShare)}");
        sb.AppendLine();

        var listed = maxRunsListed is { } m ? runs.Take(m) : runs;
        foreach (var run in listed)
        {
            sb.AppendLine(RunHeader(run, costs, money));
            sb.AppendLine($"   start  {run.Start.Name}");
            foreach (var step in run.Steps)
            {
                var mark = step.Hit ? "  << TARGET" : "";
                var be = "";
                if (costs.UseBreakEven is { } u && step.ConvertersSoFar > u && step.ConvertersSoFar - step.Cost <= u) be += "  [passed break-even vs buying]";
                if (run.ReachedTarget && costs.Ceiling(costs.Net(run.End)) is { } s && step.ConvertersSoFar > s && step.ConvertersSoFar - step.Cost <= s) be += "  [passed resale break-even]";
                sb.AppendLine($"   {step.Number,4}.  {ConversionCosts.Label(step.Kind),-28} -> {step.To.Name}   ({step.ConvertersSoFar} used, {money(costs.Total(step.ConvertersSoFar))}){mark}{be}");
            }
            sb.AppendLine();
        }
        if (maxRunsListed is { } max && runs.Count > max)
            sb.AppendLine($"… {runs.Count - max} more runs not listed.");
        return sb.ToString();
    }

    public static string RunHeader(SimRun run, SimCosts costs, Func<double, string> money)
    {
        var outcome = run.ReachedTarget ? $"got {run.End.Name}" : "stopped before a target";
        var flags = "";
        var total = costs.Total(run.Converters);
        if (costs.BuyOutright is { } price && total >= price)
            flags += total == price ? " · tied direct purchase" : " · past break-even vs buying";
        if (run.ReachedTarget)
            flags += costs.Net(run.End) is { } net
                ? $" · resale net {money(net)} · " + (net == total ? "break-even" : net > total ? $"profit {money(net - total)}" : $"loss {money(total - net)}")
                : " · resale unavailable";
        return $"Run {run.Number}: {outcome} after {Plural(run.Steps.Count, "conversion")}, {Plural(run.Converters, "converter")}, {money(costs.Total(run.Converters))}{flags}";
    }

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    public static string Describe(int? converters) => converters switch
    {
        null => "unknown",
        < 0 => "already past it before converting",
        0 => "no converters to spare",
        1 => "up to 1 converter",
        { } n => $"up to {n} converters",
    };
}
