namespace CohConverter.Core.Engine;

/// <summary>
/// Cheapest expected number of converters to turn each state into one of the target states,
/// choosing the best conversion at every step (a stochastic shortest-path problem).
/// </summary>
public sealed class TargetSolution
{
    public TargetSolution(LevelModel model, bool[] isTarget, double[] expectedConverters, int[] policy)
    {
        Model = model;
        IsTarget = isTarget;
        ExpectedConverters = expectedConverters;
        Policy = policy;
    }

    public LevelModel Model { get; }
    public bool[] IsTarget { get; }

    /// <summary>Expected converters from each state; +Infinity when the target can't be reached for sure.</summary>
    public double[] ExpectedConverters { get; }

    /// <summary>Index into Model.Actions[state] of the best conversion, or -1 (target, or no way to reach it).</summary>
    public int[] Policy { get; }

    public ConvAction? BestAction(int state) => Policy[state] >= 0 ? Model.Actions[state][Policy[state]] : null;
}

public static class TargetSolver
{
    public static TargetSolution Solve(LevelModel m, bool[] isTarget, double[]? proceeds = null, double converterPrice = 1)
    {
        var n = m.States.Count;
        var inW = AlmostSureStates(m, isTarget);

        bool Allowed(int s, ConvAction a) => a.Outcomes.All(o => inW[o.State]);

        // Start from a policy that is guaranteed to finish: always move "closer" to the target.
        var policy = Enumerable.Repeat(-1, n).ToArray();
        var layer = new int[n];
        Array.Fill(layer, int.MaxValue);
        for (var s = 0; s < n; s++) if (isTarget[s]) layer[s] = 0;
        for (var changed = true; changed;)
        {
            changed = false;
            for (var s = 0; s < n; s++)
            {
                if (!inW[s] || isTarget[s] || layer[s] != int.MaxValue) continue;
                var acts = m.Actions[s];
                var bestLayer = int.MaxValue;
                for (var ai = 0; ai < acts.Count; ai++)
                {
                    if (!Allowed(s, acts[ai])) continue;
                    var minL = acts[ai].Outcomes.Min(o => layer[o.State]);
                    if (minL != int.MaxValue && minL + 1 < bestLayer)
                    {
                        bestLayer = minL + 1;
                        policy[s] = ai;
                    }
                }
                if (bestLayer != int.MaxValue)
                {
                    layer[s] = bestLayer;
                    changed = true;
                }
            }
        }

        var free = Enumerable.Range(0, n).Where(s => inW[s] && !isTarget[s] && policy[s] >= 0).ToArray();
        var value = new double[n];
        for (var s = 0; s < n; s++) value[s] = inW[s] ? 0 : double.PositiveInfinity;

        // In resale mode minimize spend minus terminal proceeds. A common offset
        // keeps terminal costs nonnegative without changing any policy comparison.
        var unit = proceeds is null ? 1 : Math.Max(converterPrice, 1e-9);
        if (proceeds is not null)
        {
            var ceiling = proceeds.DefaultIfEmpty().Max();
            for (var s = 0; s < n; s++)
                if (isTarget[s]) value[s] = ceiling - proceeds[s];
        }

        // Policy iteration: evaluate exactly, then improve; stops when no state improves.
        for (var iter = 0; iter < 100; iter++)
        {
            Evaluate(m, free, policy, value, unit);
            var improved = false;
            foreach (var s in free)
            {
                var acts = m.Actions[s];
                var cur = value[s];
                for (var ai = 0; ai < acts.Count; ai++)
                {
                    if (ai == policy[s] || !Allowed(s, acts[ai])) continue;
                    var q = acts[ai].Cost * unit + acts[ai].Outcomes.Sum(o => o.P * value[o.State]);
                    if (q < cur - 1e-9 * Math.Max(1, cur))
                    {
                        cur = q;
                        policy[s] = ai;
                        improved = true;
                    }
                }
            }
            if (!improved) break;
        }

        // The public result always reports converter counts, even for a profit policy.
        if (proceeds is not null)
        {
            for (var s = 0; s < n; s++) if (isTarget[s]) value[s] = 0;
            Evaluate(m, free, policy, value, 1);
        }
        return new TargetSolution(m, isTarget, value, policy);
    }

    /// <summary>States from which some strategy reaches a target with probability 1.</summary>
    public static bool[] AlmostSureStates(LevelModel m, bool[] isTarget)
    {
        var n = m.States.Count;
        var inW = Enumerable.Repeat(true, n).ToArray();
        while (true)
        {
            var reach = (bool[])isTarget.Clone();
            for (var changed = true; changed;)
            {
                changed = false;
                for (var s = 0; s < n; s++)
                {
                    if (reach[s] || !inW[s]) continue;
                    foreach (var a in m.Actions[s])
                    {
                        if (!a.Outcomes.All(o => inW[o.State])) continue;
                        if (a.Outcomes.Any(o => reach[o.State]))
                        {
                            reach[s] = changed = true;
                            break;
                        }
                    }
                }
            }
            var stable = true;
            for (var s = 0; s < n; s++)
            {
                if (inW[s] && !reach[s])
                {
                    inW[s] = false;
                    stable = false;
                }
            }
            if (stable) return inW;
        }
    }

    private static void Evaluate(LevelModel m, int[] free, int[] policy, double[] value, double unit)
    {
        var k = free.Length;
        if (k == 0) return;
        var idx = new Dictionary<int, int>(k);
        for (var i = 0; i < k; i++) idx[free[i]] = i;

        var a = new double[k, k];
        var b = new double[k];
        for (var i = 0; i < k; i++)
        {
            var act = m.Actions[free[i]][policy[free[i]]];
            a[i, i] += 1;
            b[i] = act.Cost * unit;
            foreach (var o in act.Outcomes)
                if (idx.TryGetValue(o.State, out var j)) a[i, j] -= o.P;
                else b[i] += o.P * value[o.State]; // Terminal cost.
        }
        var x = LinearAlgebra.Solve(a, b);
        for (var i = 0; i < k; i++) value[free[i]] = x[i];
    }
}

internal static class LinearAlgebra
{
    /// <summary>Gaussian elimination with partial pivoting. Overwrites its inputs.</summary>
    public static double[] Solve(double[,] a, double[] b)
    {
        var n = b.Length;
        for (var col = 0; col < n; col++)
        {
            var piv = col;
            var best = Math.Abs(a[col, col]);
            for (var r = col + 1; r < n; r++)
            {
                var v = Math.Abs(a[r, col]);
                if (v > best) { best = v; piv = r; }
            }
            if (best < 1e-15) throw new InvalidOperationException("Singular system while solving conversion costs.");
            if (piv != col)
            {
                for (var c = 0; c < n; c++) (a[col, c], a[piv, c]) = (a[piv, c], a[col, c]);
                (b[col], b[piv]) = (b[piv], b[col]);
            }
            for (var r = col + 1; r < n; r++)
            {
                var f = a[r, col] / a[col, col];
                if (f == 0) continue;
                for (var c = col; c < n; c++) a[r, c] -= f * a[col, c];
                b[r] -= f * b[col];
            }
        }
        var x = new double[n];
        for (var r = n - 1; r >= 0; r--)
        {
            var s = b[r];
            for (var c = r + 1; c < n; c++) s -= a[r, c] * x[c];
            x[r] = s / a[r, r];
        }
        return x;
    }
}
