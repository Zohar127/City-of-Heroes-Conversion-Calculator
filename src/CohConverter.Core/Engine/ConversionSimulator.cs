using CohConverter.Core.Data;

namespace CohConverter.Core.Engine;

/// <summary>One conversion the player can make from what they hold now.</summary>
public sealed record SimChoice(
    ConversionKind Kind,
    int Cost,
    IReadOnlyList<(EnhSet Set, double Weight)> Pool,
    double HitChance,
    double ExpectedToFinish,
    bool IsBest);

/// <summary>One conversion that happened: what you held, what you did, what came out.</summary>
public sealed record SimStep(int Number, Piece From, ConversionKind Kind, int Cost, Piece To, bool Hit, int ConvertersSoFar);

/// <summary>One full run from a starting IO to a target.</summary>
public sealed record SimRun(int Number, Piece Start, IReadOnlyList<SimStep> Steps, bool ReachedTarget)
{
    public int Converters => Steps.Count == 0 ? 0 : Steps[^1].ConvertersSoFar;
    public Piece End => Steps.Count == 0 ? Start : Steps[^1].To;
}

/// <summary>
/// Plays conversions by the server's rules at one level. Manual moves pick any conversion; automatic runs follow
/// the cheapest-on-average policy from <see cref="TargetSolver"/>. Outcomes are drawn with the same odds the planner uses.
/// </summary>
public sealed class ConversionSimulator
{
    private readonly HashSet<Piece> _targets;
    private readonly Random _rng;

    public ConversionSimulator(GameData data, int level, IReadOnlyList<Piece> targets, CostSettings rules, Random? rng = null)
    {
        Level = level;
        _targets = targets.Where(p => !p.Set.IsAttunedOnly && p.Set.CoversLevel(level)).ToHashSet();
        if (_targets.Count == 0) throw new ArgumentException($"No eligible target at level {level}.", nameof(targets));
        _rng = rng ?? new Random();
        var targetSets = _targets.Select(t => t.Set).ToHashSet();
        Model = LevelModel.Build(data, level, rules, s => targetSets.Contains(s));
        var isTarget = Model.States.Select(st => st.Piece is not null && _targets.Contains(st.Piece)).ToArray();
        Solution = TargetSolver.Solve(Model, isTarget);
    }

    public int Level { get; }
    public LevelModel Model { get; }
    public TargetSolution Solution { get; }

    public bool IsTarget(Piece p) => Model.StateOf(p) is { } s && Solution.IsTarget[s];

    /// <summary>Pieces that exist at this level and can be converted, for the start picker.</summary>
    public IEnumerable<Piece> StartablePieces => Model.Sets.SelectMany(s => s.Pieces);

    /// <summary>Expected converters to reach a target from <paramref name="p"/> playing the best moves; infinity when it can't.</summary>
    public double ExpectedFrom(Piece p) =>
        IsTarget(p) ? 0 : Model.StateOf(p) is { } s ? Solution.ExpectedConverters[s] : double.PositiveInfinity;

    public IReadOnlyList<SimChoice> ChoicesFor(Piece p)
    {
        var list = new List<(ConversionKind Kind, int Cost, IReadOnlyList<(EnhSet, double)> Pool, double Hit, double Exp)>();
        if (Model.StateOf(p) is not { } s) return Array.Empty<SimChoice>();
        var ev = Solution.ExpectedConverters;
        var isTarget = Solution.IsTarget;

        foreach (var a in Model.Actions[s])
        {
            if (a.Kind == ConversionKind.InSet) continue; // added below for every set, with the held piece left out
            var hit = a.Outcomes.Where(o => isTarget[o.State]).Sum(o => o.P);
            var exp = a.Cost + a.Outcomes.Sum(o => o.P * (isTarget[o.State] ? 0 : ev[o.State]));
            list.Add((a.Kind, a.Cost, a.Pool, hit, exp));
        }

        if (p.Set.Pieces.Count > 1)
        {
            var others = p.Set.Pieces.Where(x => x != p).ToList();
            var hit = others.Count(IsTarget) / (double)others.Count;
            var exp = ConversionCosts.Of(ConversionKind.InSet) + others.Sum(x => ExpectedFrom(x)) / others.Count;
            list.Add((ConversionKind.InSet, ConversionCosts.Of(ConversionKind.InSet), new[] { (p.Set, 1.0) }, hit, exp));
        }

        var bestKind = BestMove(p);
        return list
            .OrderBy(c => c.Kind)
            .Select(c => new SimChoice(c.Kind, c.Cost, c.Pool, c.Hit, c.Exp, c.Kind == bestKind))
            .ToList();
    }

    /// <summary>The move the best policy makes from <paramref name="p"/>, or null at a target or a dead end.</summary>
    public ConversionKind? BestMove(Piece p)
    {
        if (IsTarget(p) || Model.StateOf(p) is not { } s) return null;
        return Solution.BestAction(s)?.Kind;
    }

    public IEnumerable<Piece> PossibleResults(Piece held, ConversionKind kind) =>
        ChoicesFor(held).Where(c => c.Kind == kind).SelectMany(c => c.Pool)
            .Where(x => x.Weight > 0).SelectMany(x => x.Set.Pieces).Where(p => p != held).Distinct();

    // The policy is fixed. Each conversion consumes a positive number of converters,
    // so every dependency is in a previously completed budget row, even for cycles.
    private readonly List<double[]> _chances = new();

    public double ChanceWithin(Piece held, int budget)
    {
        if (budget is < 0 or > 500) throw new ArgumentOutOfRangeException(nameof(budget));
        var state = RequireState(held);
        while (_chances.Count <= budget)
        {
            var remaining = _chances.Count;
            var row = new double[Solution.IsTarget.Length];
            for (int s = 0; s < row.Length; s++)
            {
                if (Solution.IsTarget[s]) row[s] = 1;
                else if (Solution.BestAction(s) is { } action && action.Cost <= remaining)
                {
                    var prior = _chances[remaining - action.Cost];
                    foreach (var outcome in action.Outcomes)
                        row[s] += outcome.P * prior[outcome.State];
                }
            }
            _chances.Add(row);
        }
        return Math.Clamp(_chances[budget][state], 0, 1);
    }

    private int RequireState(Piece p) => Model.StateOf(p)
        ?? throw new InvalidOperationException($"{p.Name} doesn't exist at level {Level}.");

    /// <summary>Make one conversion and draw what comes out.</summary>
    public Piece Convert(Piece from, ConversionKind kind)
    {
        var s = RequireState(from);
        if (kind == ConversionKind.InSet)
        {
            var others = from.Set.Pieces.Where(x => x != from).ToList();
            if (others.Count == 0) throw new InvalidOperationException("This set has only one piece.");
            return others[_rng.Next(others.Count)];
        }
        var action = Model.Actions[s].FirstOrDefault(a => a.Kind == kind)
                     ?? throw new InvalidOperationException($"{ConversionCosts.Label(kind)} isn't available for {from.Name}.");
        var roll = _rng.NextDouble();
        var outcome = action.Outcomes[^1];
        foreach (var o in action.Outcomes)
        {
            roll -= o.P;
            if (roll <= 0) { outcome = o; break; }
        }
        var st = Model.States[outcome.State];
        return st.Piece ?? st.Set.Pieces[_rng.Next(st.Set.Pieces.Count)];
    }

    /// <summary>Play best moves from <paramref name="start"/> until a target comes out, or the cap is reached.</summary>
    public SimRun Run(int number, Piece start, int startConverters = 0, int maxConverters = 5000)
    {
        RequireState(start);
        var steps = new List<SimStep>();
        var held = start;
        var used = startConverters;
        while (!IsTarget(held) && used - startConverters < maxConverters)
        {
            if (BestMove(held) is not { } kind || used - startConverters + ConversionCosts.Of(kind) > maxConverters) break;
            var next = Convert(held, kind);
            used += ConversionCosts.Of(kind);
            steps.Add(new SimStep(steps.Count + 1, held, kind, ConversionCosts.Of(kind), next, IsTarget(next), used));
            held = next;
        }
        return new SimRun(number, start, steps, IsTarget(held));
    }
}
