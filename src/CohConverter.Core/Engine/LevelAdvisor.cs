using CohConverter.Core.Data;

namespace CohConverter.Core.Engine;

/// <summary>A band of craft levels that behave the same for one target, ranked by how few converters it needs.</summary>
public sealed record LevelAdvice(
    int FromLevel,
    int ToLevel,
    double BestConverters,
    IReadOnlyList<EnhSet> BestStarts,
    ConvAction? FirstAction,
    double HitChance,
    IReadOnlyList<EnhSet> CategoryPool,
    int FeederSets)
{
    public string Levels => FromLevel == ToLevel ? $"L{FromLevel}" : $"L{FromLevel}–{ToLevel}";
}

/// <summary>
/// Finds the craft levels where conversion pools are smallest, so a cheap starting IO lands on the target fastest.
/// Uses only the game's conversion rules, no prices, so it can run before anything is fetched.
/// </summary>
public static class LevelAdvisor
{
    public static (LevelAdvice Band, int Level)? Suggest(IReadOnlyList<LevelAdvice> bands, int min, int max)
    {
        foreach (var band in bands)
        {
            var level = Math.Max(min, band.FromLevel);
            if (level <= Math.Min(max, band.ToLevel)) return (band, level);
        }
        return null;
    }

    public static IReadOnlyList<LevelAdvice> Analyze(GameData data, IReadOnlyList<Piece> targets, CostSettings rules)
    {
        if (targets.Count == 0) return Array.Empty<LevelAdvice>();
        var targetSets = targets.Select(t => t.Set).Distinct().ToHashSet();
        var targetPieces = targets.ToHashSet();
        var lo = Math.Max(rules.MinCraftLevel, targetSets.Min(s => s.MinLevel));
        var hi = Math.Min(rules.MaxCraftLevel, targetSets.Max(s => s.MaxLevel));
        var main = targets[0].Set;

        var perLevel = new List<(int Level, LevelAdvice A, string Key)>();
        for (var level = lo; level <= hi; level++)
        {
            if (!targetSets.Any(s => s.CoversLevel(level))) continue;
            var model = LevelModel.Build(data, level, rules, s => targetSets.Contains(s));
            var isTarget = model.States.Select(st => st.Piece is not null && targetPieces.Contains(st.Piece)).ToArray();
            if (!isTarget.Any(x => x)) continue;
            var sol = TargetSolver.Solve(model, isTarget);

            // Best starting points: other sets (not the target), the ones a cheap recipe could come from.
            var feeders = model.States
                .Where(st => !isTarget[st.Id] && !targetSets.Contains(st.Set) && !double.IsInfinity(sol.ExpectedConverters[st.Id]))
                .ToList();
            if (feeders.Count == 0) continue;
            var best = feeders.Min(st => sol.ExpectedConverters[st.Id]);
            var bestStates = feeders.Where(st => sol.ExpectedConverters[st.Id] <= best + 0.01).ToList();
            var bestSets = bestStates.Select(st => st.Set).Distinct().OrderBy(s => s.DisplayName).ToList();
            var first = sol.BestAction(bestStates[0].Id);
            var hit = first?.Outcomes.Where(o => isTarget[o.State]).Sum(o => o.P) ?? 0;
            var near = feeders.Count(st => sol.ExpectedConverters[st.Id] <= best * 1.25 + 0.01);

            var pool = main.CategoryGroup is { } g
                ? model.Sets.Where(s => s.ConversionGroups.Contains(g)).OrderBy(s => s.DisplayName).ToList()
                : new List<EnhSet>();

            var key = $"{first?.Kind}|{hit:R}|{near}|{Math.Round(best, 2)}|{string.Join(",", bestSets.Select(s => s.Key))}|{string.Join(",", pool.Select(s => s.Key))}";
            perLevel.Add((level, new LevelAdvice(level, level, best, bestSets, first, hit, pool, near), key));
        }

        // Merge neighbouring levels that give the same result into one band.
        var bands = new List<LevelAdvice>();
        string? lastKey = null;
        foreach (var (level, a, key) in perLevel)
        {
            if (bands.Count > 0 && key == lastKey && bands[^1].ToLevel == level - 1)
                bands[^1] = bands[^1] with { ToLevel = level };
            else
                bands.Add(a);
            lastKey = key;
        }

        return bands
            .OrderBy(b => Math.Round(b.BestConverters, 2))
            .ThenByDescending(b => b.FeederSets)
            .ThenBy(b => b.FromLevel)
            .ToList();
    }
}
