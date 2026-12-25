namespace CohConverter.Core.Data;

/// <summary>One enhancement in a set, e.g. "Luck of the Gambler: Defense/Increased Global Recharge Speed".</summary>
public sealed class Piece
{
    public Piece(EnhSet set, int index, string name, string boostKey)
    {
        Set = set;
        Index = index;
        Name = name;
        BoostKey = boostKey;
    }

    public EnhSet Set { get; }
    public int Index { get; }

    /// <summary>Full display name, including the set name.</summary>
    public string Name { get; }

    /// <summary>Server key, e.g. "Boosts.Crafted_Luck_of_the_Gambler_F.Crafted_Luck_of_the_Gambler_F".</summary>
    public string BoostKey { get; }

    /// <summary>The part after "Set Name: ", e.g. "Defense/Endurance".</summary>
    public string ShortName
    {
        get
        {
            var i = Name.IndexOf(": ", StringComparison.Ordinal);
            return i >= 0 ? Name[(i + 2)..] : Name;
        }
    }

    /// <summary>Internal piece id, e.g. "Luck_of_the_Gambler_F".</summary>
    public string InternalId
    {
        get
        {
            var parts = BoostKey.Split('.');
            var last = parts.Length > 1 ? parts[^1] : BoostKey;
            return last.StartsWith("Crafted_", StringComparison.Ordinal) ? last["Crafted_".Length..] : last;
        }
    }

    /// <summary>Auction house bucket for the crafted / attuned enhancement.</summary>
    public string EnhancementBucket => "5 " + BoostKey;

    /// <summary>Auction house bucket for the recipe (all levels share one bucket).</summary>
    public string RecipeBucket => "12 " + InternalId;

    public override string ToString() => Name;
}

/// <summary>An invention enhancement set, as the Homecoming server defines it (via the Vault's City of Data).</summary>
public sealed class EnhSet
{
    private readonly List<Piece> _pieces = new();

    public EnhSet(string key, string displayName, string groupName, IReadOnlyList<string> conversionGroups, int minLevel, int maxLevel)
    {
        Key = key;
        DisplayName = displayName;
        GroupName = groupName;
        ConversionGroups = conversionGroups;
        MinLevel = minLevel;
        MaxLevel = maxLevel;
    }

    public string Key { get; }
    public string DisplayName { get; }

    /// <summary>The AH / browse group, e.g. "Defense Sets".</summary>
    public string GroupName { get; }

    /// <summary>Server conversion groups, e.g. "Rarity: Rare", "Category: Defense".</summary>
    public IReadOnlyList<string> ConversionGroups { get; }

    public int MinLevel { get; }
    public int MaxLevel { get; }

    /// <summary>Icon texture name from the game data, e.g. "e_icon_luckofthegambler.png".</summary>
    public string? Icon { get; init; }

    public IReadOnlyList<Piece> Pieces => _pieces;

    public string? RarityGroup => ConversionGroups.FirstOrDefault(g => g.StartsWith("Rarity: ", StringComparison.Ordinal));
    public string? CategoryGroup => ConversionGroups.FirstOrDefault(g => g.StartsWith("Category: ", StringComparison.Ordinal));

    /// <summary>"Uncommon", "Rare", "Very Rare", "PvP", "Archetype", ... or "None".</summary>
    public string Rarity => RarityGroup?["Rarity: ".Length..] ?? "None";

    public string Category => CategoryGroup?["Category: ".Length..] ?? GroupName;

    /// <summary>Archetype, Winter and other sets that only exist attuned (level 1 in the data).</summary>
    public bool IsAttunedOnly => (MinLevel <= 1 && MaxLevel <= 1)
                                 || (_pieces.Count > 0 && _pieces.All(p => p.BoostKey.StartsWith("Boosts.Attuned_", StringComparison.Ordinal)));

    public bool CoversLevel(int level) => level >= MinLevel && level <= MaxLevel;

    internal void AddPiece(Piece p) => _pieces.Add(p);

    public override string ToString() => DisplayName;
}

public sealed class GameData
{
    public GameData(string revision, IEnumerable<EnhSet> sets)
    {
        Revision = revision;
        Sets = sets.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        SetsByKey = Sets.ToDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);
        AllPieces = Sets.SelectMany(s => s.Pieces).ToList();
    }

    public string Revision { get; }
    public IReadOnlyList<EnhSet> Sets { get; }
    public IReadOnlyDictionary<string, EnhSet> SetsByKey { get; }
    public IReadOnlyList<Piece> AllPieces { get; }

    /// <summary>Build a set from raw fields. Piece names and boost keys must be in the server's order.</summary>
    public static EnhSet CreateSet(string key, string displayName, string groupName, IReadOnlyList<string> conversionGroups,
        int minLevel, int maxLevel, IReadOnlyList<(string Name, string BoostKey)> pieces, string? icon = null)
    {
        var set = new EnhSet(key, displayName, groupName, conversionGroups, minLevel, maxLevel) { Icon = icon };
        for (var i = 0; i < pieces.Count; i++)
            set.AddPiece(new Piece(set, i, pieces[i].Name, pieces[i].BoostKey));
        return set;
    }
}
