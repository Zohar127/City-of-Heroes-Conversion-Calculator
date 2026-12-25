using CohConverter.Core.Data;

namespace CohConverter.Core.Engine;

public enum ConversionKind
{
    /// <summary>1 converter: another set of the same rarity.</summary>
    Rarity,

    /// <summary>2 converters: another set in the same category (Uncommon and Rare sets, ATOs).</summary>
    Category,

    /// <summary>3 converters: another piece of the same set.</summary>
    InSet,
}

public static class ConversionCosts
{
    public static int Of(ConversionKind k) => k switch
    {
        ConversionKind.Rarity => 1,
        ConversionKind.Category => 2,
        _ => 3,
    };

    public static string Label(ConversionKind k) => k switch
    {
        ConversionKind.Rarity => "Convert within Rarity (1)",
        ConversionKind.Category => "Convert within Category (2)",
        _ => "Convert within Set (3)",
    };
}

/// <summary>A node in the conversion graph: either one piece, or "any piece" of a set where the piece doesn't matter.</summary>
public sealed class ModelState
{
    public ModelState(int id, EnhSet set, Piece? piece)
    {
        Id = id;
        Set = set;
        Piece = piece;
    }

    public int Id { get; }
    public EnhSet Set { get; }

    /// <summary>Null when this state stands for every piece of the set.</summary>
    public Piece? Piece { get; }

    public string Label => Piece?.Name ?? $"{Set.DisplayName} (any piece)";

    public override string ToString() => Label;
}

public readonly record struct Outcome(int State, double P);

public sealed class ConvAction
{
    public ConvAction(ConversionKind kind, string group, Outcome[] outcomes, IReadOnlyList<(EnhSet Set, double Weight)> pool)
    {
        Kind = kind;
        Group = group;
        Outcomes = outcomes;
        Pool = pool;
    }

    public ConversionKind Kind { get; }

    /// <summary>The server conversion group used, e.g. "Category: Defense".</summary>
    public string Group { get; }

    public int Cost => ConversionCosts.Of(Kind);
    public Outcome[] Outcomes { get; }

    /// <summary>Sets that can come out and their chance (for display).</summary>
    public IReadOnlyList<(EnhSet Set, double Weight)> Pool { get; }
}

/// <summary>
/// Every enhancement that can exist at one level, and what each conversion can turn it into.
/// An unattuned enhancement keeps its level through conversions, so a set only appears in a pool
/// when its level range includes this level.
/// </summary>
public sealed class LevelModel
{
    private readonly Dictionary<Piece, int> _stateOfPiece = new();

    private LevelModel(int level) => Level = level;

    public int Level { get; }
    public List<ModelState> States { get; } = new();
    public List<ConvAction>[] Actions { get; private set; } = Array.Empty<List<ConvAction>>();
    public IReadOnlyList<EnhSet> Sets { get; private set; } = Array.Empty<EnhSet>();

    public int? StateOf(Piece p) => _stateOfPiece.TryGetValue(p, out var s) ? s : null;

    /// <summary>Sets that can exist at <paramref name="level"/> as crafted (unattuned) enhancements.</summary>
    public static IEnumerable<EnhSet> SetsAtLevel(GameData data, int level) =>
        data.Sets.Where(s => !s.IsAttunedOnly && s.Pieces.Count > 0 && s.CoversLevel(level));

    /// <param name="splitSet">True for sets whose individual pieces matter (targets, or everything when selling).</param>
    public static LevelModel Build(GameData data, int level, CostSettings rules, Func<EnhSet, bool> splitSet)
    {
        var m = new LevelModel(level);
        var sets = SetsAtLevel(data, level).ToList();
        m.Sets = sets;

        var setStates = new Dictionary<EnhSet, int[]>();
        foreach (var set in sets)
        {
            if (splitSet(set))
            {
                var ids = new int[set.Pieces.Count];
                for (var i = 0; i < set.Pieces.Count; i++)
                {
                    var st = new ModelState(m.States.Count, set, set.Pieces[i]);
                    m.States.Add(st);
                    ids[i] = st.Id;
                    m._stateOfPiece[set.Pieces[i]] = st.Id;
                }
                setStates[set] = ids;
            }
            else
            {
                var st = new ModelState(m.States.Count, set, null);
                m.States.Add(st);
                setStates[set] = new[] { st.Id };
                foreach (var p in set.Pieces) m._stateOfPiece[p] = st.Id;
            }
        }

        var byGroup = new Dictionary<string, List<EnhSet>>(StringComparer.Ordinal);
        foreach (var set in sets)
        foreach (var g in set.ConversionGroups)
        {
            if (!byGroup.TryGetValue(g, out var list)) byGroup[g] = list = new List<EnhSet>();
            list.Add(set);
        }

        m.Actions = new List<ConvAction>[m.States.Count];
        foreach (var st in m.States)
        {
            var actions = new List<ConvAction>();
            var set = st.Set;

            foreach (var g in set.ConversionGroups)
            {
                var kind = g.StartsWith("Rarity: ", StringComparison.Ordinal) ? ConversionKind.Rarity
                    : g.StartsWith("Category: ", StringComparison.Ordinal) ? ConversionKind.Category
                    : (ConversionKind?)null;
                if (kind is null || !byGroup.TryGetValue(g, out var members)) continue;

                var pool = members.Where(s => s != set).ToList();
                if (pool.Count == 0) continue;

                var weights = PoolWeights(pool, rules.OutcomeModel);
                var outcomes = new Dictionary<int, double>();
                foreach (var (ps, w) in weights)
                {
                    var ids = setStates[ps];
                    if (ids.Length == 1)
                    {
                        Add(outcomes, ids[0], w);
                    }
                    else
                    {
                        foreach (var id in ids) Add(outcomes, id, w / ids.Length);
                    }
                }
                actions.Add(new ConvAction(kind.Value, g, ToArray(outcomes), weights));
            }

            if (st.Piece is not null && set.Pieces.Count > 1)
            {
                var outcomes = new Dictionary<int, double>();
                var share = 1.0 / (set.Pieces.Count - 1);
                foreach (var other in set.Pieces)
                    if (other != st.Piece)
                        Add(outcomes, m._stateOfPiece[other], share);
                actions.Add(new ConvAction(ConversionKind.InSet, "Same set", ToArray(outcomes), new[] { (set, 1.0) }));
            }

            m.Actions[st.Id] = actions;
        }

        return m;
    }

    public static List<(EnhSet Set, double Weight)> PoolWeights(IReadOnlyList<EnhSet> pool, OutcomeModel model)
    {
        if (model == OutcomeModel.EachSetEqual)
            return pool.Select(s => (s, 1.0 / pool.Count)).ToList();
        double total = pool.Sum(s => s.Pieces.Count);
        return pool.Select(s => (s, s.Pieces.Count / total)).ToList();
    }

    private static void Add(Dictionary<int, double> d, int k, double v) => d[k] = d.TryGetValue(k, out var x) ? x + v : v;

    private static Outcome[] ToArray(Dictionary<int, double> d) => d.Select(kv => new Outcome(kv.Key, kv.Value)).ToArray();
}
