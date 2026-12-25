namespace CohConverter.Core.Engine;

/// <summary>"If you are holding X, do Y" for every state the plan can pass through.</summary>
public sealed class PolicyStep
{
    public required ModelState State { get; init; }
    public required ConvAction? Action { get; init; }

    /// <summary>Expected number of times you'll be holding this enhancement.</summary>
    public required double ExpectedVisits { get; init; }

    /// <summary>Expected converters still needed from here.</summary>
    public required double ExpectedConvertersFromHere { get; init; }
}

public sealed class SimulationSummary
{
    public int Runs { get; init; }
    public double MeanConverters { get; init; }
    public int Median { get; init; }
    public int P90 { get; init; }
    public int P99 { get; init; }
    public double AverageConversions { get; init; }
}

public static class PlanDetails
{
    public static IReadOnlyList<PolicyStep> Steps(TargetSolution sol, int start)
    {
        var m = sol.Model;
        var n = m.States.Count;

        // Expected visits: x = e_start + P^T x over the states that still need converting.
        var free = Enumerable.Range(0, n).Where(s => !sol.IsTarget[s] && sol.Policy[s] >= 0).ToArray();
        var idx = free.Select((s, i) => (s, i)).ToDictionary(t => t.s, t => t.i);
        if (!idx.ContainsKey(start)) return Array.Empty<PolicyStep>();

        var k = free.Length;
        var a = new double[k, k];
        var b = new double[k];
        for (var i = 0; i < k; i++) a[i, i] = 1;
        foreach (var s in free)
        {
            var act = sol.BestAction(s)!;
            foreach (var o in act.Outcomes)
                if (idx.TryGetValue(o.State, out var j)) a[j, idx[s]] -= o.P;
        }
        b[idx[start]] = 1;
        var visits = LinearAlgebra.Solve(a, b);

        return free
            .Select(s => new PolicyStep
            {
                State = m.States[s],
                Action = sol.BestAction(s),
                ExpectedVisits = visits[idx[s]],
                ExpectedConvertersFromHere = sol.ExpectedConverters[s],
            })
            .Where(p => p.ExpectedVisits > 1e-4)
            .OrderBy(p => p.State.Id == start ? 0 : 1)
            .ThenByDescending(p => p.ExpectedVisits)
            .ToList();
    }

    /// <summary>Plays the plan many times to show how lucky or unlucky a run can be.</summary>
    public static SimulationSummary Simulate(TargetSolution sol, int start, int runs = 20_000, int seed = 12345)
    {
        var rng = new Random(seed);
        var spent = new int[runs];
        long totalSteps = 0;
        for (var r = 0; r < runs; r++)
        {
            var s = start;
            var cost = 0;
            var steps = 0;
            while (!sol.IsTarget[s] && steps < 100_000)
            {
                var act = sol.BestAction(s);
                if (act is null) { cost = int.MaxValue / 4; break; }
                cost += act.Cost;
                steps++;
                var u = rng.NextDouble();
                var next = act.Outcomes[^1].State;
                foreach (var o in act.Outcomes)
                {
                    u -= o.P;
                    if (u <= 0) { next = o.State; break; }
                }
                s = next;
            }
            spent[r] = cost;
            totalSteps += steps;
        }
        Array.Sort(spent);
        return new SimulationSummary
        {
            Runs = runs,
            MeanConverters = spent.Average(x => (double)x),
            Median = spent[runs / 2],
            P90 = spent[(int)(runs * 0.9)],
            P99 = spent[(int)(runs * 0.99)],
            AverageConversions = (double)totalSteps / runs,
        };
    }
}
