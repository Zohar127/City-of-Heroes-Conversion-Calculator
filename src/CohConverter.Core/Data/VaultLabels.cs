using System.Text.RegularExpressions;

namespace CohConverter.Core.Data;

/// <summary>
/// The Vault's export gives sets, groups, and conversion groups by the server's internal codes ("ECTargetedAoE").
/// These are the names players see in the game. A code that isn't listed, such as one from a future update, is
/// spelled out from the code itself, so new sets still load.
/// </summary>
internal static partial class VaultLabels
{
    private static readonly Dictionary<string, string> Rarities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ECUncommon"] = "Uncommon",
        ["ECRare"] = "Rare",
        ["ECVeryRare"] = "Very Rare",
        ["ECPvP"] = "PvP",
        ["ECATO"] = "Archetype",
        ["ECSATO"] = "Superior Archetype",
        ["ECWinter"] = "Winter Pack Series",
        ["ECSWinter"] = "Superior Winter Pack Series",
    };

    /// <summary>Conversion categories whose name can't be spelled out from the code.</summary>
    private static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ECTargetedAoE"] = "Ranged AoE",
        ["ECMeleeAoE"] = "Melee AoE",
        ["ECTaunt"] = "Threat",
        ["ECToHitDeBuff"] = "To Hit Debuff",
        ["ECArachnos"] = "Soldiers of Arachnos",
        ["ECSArachnos"] = "Superior Soldiers of Arachnos",
        ["ECSBlaster"] = "Superior Blaster",
        ["ECSBrute"] = "Superior Brute",
        ["ECSController"] = "Superior Controller",
        ["ECSCorruptor"] = "Superior Corruptor",
        ["ECSDefender"] = "Superior Defender",
        ["ECSDominator"] = "Superior Dominator",
        ["ECSKheldian"] = "Superior Kheldian",
        ["ECSMastermind"] = "Superior Mastermind",
        ["ECSScrapper"] = "Superior Scrapper",
        ["ECSSentinel"] = "Superior Sentinel",
        ["ECSStalker"] = "Superior Stalker",
        ["ECSTanker"] = "Superior Tanker",
    };

    /// <summary>Set groups as the auction house and the Vault name them, by the set's power categories.</summary>
    private static readonly Dictionary<string, string> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Melee_Damage_Powers"] = "Melee Damage",
        ["Ranged_Damage_Powers"] = "Ranged Damage",
        ["Ranged_AoE_Powers"] = "Ranged AoE Damage",
        ["Melee_AoE_Powers"] = "Melee AoE Damage",
        ["Sniper_Powers"] = "Sniper Attacks",
        ["Pet_Powers"] = "Pet Damage",
        ["Recharge_Pets_Powers"] = "Recharge Intensive Pets",
        ["Defense_Powers"] = "Defense Sets",
        ["Damage_Resistance_Powers"] = "Resist Damage",
        ["Hold_Powers"] = "Holds",
        ["Disorient_Powers"] = "Stuns",
        ["Movement_Slow_Powers"] = "Slow Movement",
        ["Jump_Powers"] = "Leaping",
        ["Jump_Powers+Sprint_Powers"] = "Leaping & Sprints",
        ["Running_Powers+Sprint_Powers"] = "Running & Sprints",
        ["Teleportation_Powers"] = "Teleport",
        ["Taunt_Powers"] = "Threat Duration",
        ["EndMod_Powers"] = "Endurance Modification",
        ["ToHit_Buff_Powers"] = "To Hit Buff",
        ["ToHit_Debuff_Powers"] = "To Hit Debuff",
        ["Accurate_ToHit_Debuff_Powers"] = "Accurate To-Hit Debuff",
        ["SoldiersofArachnos_Archetype_Sets"] = "Soldiers of Arachnos Archetype Sets",
        ["Universal_Damage_Powers"] = "Universal Damage Sets",
    };

    /// <summary>Sets whose pieces spell the set's name differently from the set itself.</summary>
    private static readonly Dictionary<string, string> SetNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Executioners_Contract"] = "Executioner's Contract",
        ["Superior_Ascendency_of_the_Dominator"] = "Superior Ascendancy of the Dominator",
    };

    /// <summary>"ECRare" → "Rarity: Rare", "ECDefense" → "Category: Defense".</summary>
    public static string ConversionGroup(string code)
    {
        if (Rarities.TryGetValue(code, out var rarity)) return "Rarity: " + rarity;
        if (Categories.TryGetValue(code, out var category)) return "Category: " + category;
        var name = code.StartsWith("EC", StringComparison.Ordinal) ? code[2..] : code;
        return "Category: " + WordStart().Replace(name, " ");
    }

    public static string Group(IReadOnlyList<string> categories)
    {
        if (Groups.TryGetValue(string.Join('+', categories), out var name)) return name;
        var first = categories.Count > 0 ? categories[0] : "";
        if (first.EndsWith("_Powers", StringComparison.OrdinalIgnoreCase)) first = first[..^"_Powers".Length];
        return first.Replace('_', ' ');
    }

    /// <summary>The set's name from its pieces ("Aegis: Resistance/Endurance"), going by the most common spelling.</summary>
    public static string SetName(string key, IEnumerable<string> pieceNames)
    {
        if (SetNames.TryGetValue(key, out var name)) return name;
        return pieceNames
            .Where(p => p.Contains(": ", StringComparison.Ordinal))
            .Select(p => p[..p.IndexOf(": ", StringComparison.Ordinal)])
            .GroupBy(p => p)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault()?.Key ?? key.Replace('_', ' ');
    }

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordStart();
}
