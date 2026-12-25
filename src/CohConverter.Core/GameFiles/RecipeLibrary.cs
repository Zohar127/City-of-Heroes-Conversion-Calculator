using System.Text;
using System.Text.RegularExpressions;
using CohConverter.Core.Icons;

namespace CohConverter.Core.GameFiles;

public enum SalvageTier
{
    Common = 1,
    Uncommon = 2,
    Rare = 3,
    Special = 4,
}

/// <summary>One named salvage a recipe needs, for example 1 × Alchemical Silver (Common).</summary>
public sealed record SalvageNeedItem(string InternalName, string DisplayName, int Count, SalvageTier Tier);

/// <summary>An invention recipe at one level, as the game defines it.</summary>
public sealed record RecipeInfo(string RecipeName, string BoostKey, int Level, double CraftFee, IReadOnlyList<SalvageNeedItem> Salvage);

/// <summary>
/// Set recipes (named salvage and crafting fee per level) read at runtime from bin.pigg in the user's own
/// Homecoming install. Nothing is copied to disk and nothing from the game ships with the app.
/// </summary>
public sealed class RecipeLibrary
{
    private readonly Dictionary<(string BoostKey, int Level), RecipeInfo> _recipes;

    private RecipeLibrary(Dictionary<(string, int), RecipeInfo> recipes, string source)
    {
        _recipes = recipes;
        Source = source;
    }

    public int Count => _recipes.Count;
    public string Source { get; }

    public RecipeInfo? Get(string boostKey, int level) =>
        _recipes.TryGetValue((boostKey, level), out var r) ? r : null;

    /// <summary>Finds bin.pigg under the install (live first) and reads the recipe tables, or returns null.</summary>
    public static RecipeLibrary? Load(string installFolder)
    {
        var assets = Path.Combine(installFolder, "assets");
        if (!Directory.Exists(assets)) assets = installFolder;
        if (!Directory.Exists(assets)) return null;

        var candidates = Directory.EnumerateFiles(assets, "bin.pigg", SearchOption.AllDirectories)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "beta" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Contains(Path.DirectorySeparatorChar + "live" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();
        foreach (var path in candidates)
        {
            try
            {
                var pigg = PiggArchive.Open(path);
                var recipes = pigg.Entries.FirstOrDefault(e => e.Name.Equals("bin/baserecipes.bin", StringComparison.OrdinalIgnoreCase));
                var salvage = pigg.Entries.FirstOrDefault(e => e.Name.Equals("bin/salvage.bin", StringComparison.OrdinalIgnoreCase));
                if (recipes is null || salvage is null) continue;
                var lib = FromBins(pigg.Read(recipes), pigg.Read(salvage), path);
                if (lib.Count > 0) return lib;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                // Try the next archive.
            }
        }
        return null;
    }

    /// <summary>Parses the two tables. Public so tests can feed bins directly.</summary>
    public static RecipeLibrary FromBins(byte[] baseRecipes, byte[] salvageBin, string source = "")
    {
        var tiers = ReadSalvageTiers(salvageBin);
        var recipes = new Dictionary<(string, int), RecipeInfo>();
        var bin = new ParseBin(baseRecipes);

        foreach (var (r, end) in bin.Records())
        {
            var src = bin.Str(bin.U32(r));
            if (src is null || !src.StartsWith("DEFS/INVENTION/SETS", StringComparison.OrdinalIgnoreCase)) continue;
            var name = bin.Str(bin.U32(r + 4));
            if (name is null) continue;

            // Inline workbench name, then the component list.
            var q = r + 36;
            var len = bin.U16(q);
            q += (2 + len + 3) & ~3;
            var count = bin.U32(q);
            q += 4;
            if (count > 16) continue;
            var comps = new List<SalvageNeedItem>();
            for (var i = 0; i < count && q + 10 <= end; i++)
            {
                var size = (int)bin.U32(q);
                var n = (int)bin.U32(q + 4);
                var sl = bin.U16(q + 8);
                var sname = Encoding.Latin1.GetString(bin.Bytes, q + 10, sl).TrimEnd('\0');
                var tier = tiers.TryGetValue(sname, out var t) ? t : SalvageTier.Common;
                comps.Add(new SalvageNeedItem(sname, DisplayName(sname), n, tier));
                q += 4 + size;
            }

            // The enhancement this recipe makes, followed by rarity, level and the crafting fee.
            string? boost = null;
            for (; q + 4 <= end; q += 4)
            {
                var s = bin.Str(bin.U32(q));
                if (s is not null && s.StartsWith("Boosts.", StringComparison.Ordinal))
                {
                    boost = s;
                    break;
                }
            }
            if (boost is null || q + 52 > end) continue;
            var level = (int)bin.U32(q + 32);
            var fee = double.TryParse(bin.Str(bin.U32(q + 48)), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 0;
            recipes[(boost, level)] = new RecipeInfo(name, boost, level, fee, comps);
        }
        return new RecipeLibrary(recipes, source);
    }

    private static Dictionary<string, SalvageTier> ReadSalvageTiers(byte[] data)
    {
        var bin = new ParseBin(data);
        var map = new Dictionary<string, SalvageTier>(StringComparer.OrdinalIgnoreCase);
        foreach (var (r, end) in bin.Records())
        {
            if (r + 32 > end) continue;
            var name = bin.Str(bin.U32(r));
            var tier = bin.U32(r + 28);
            if (name is not null && tier is >= 1 and <= 4) map[name] = (SalvageTier)tier;
        }
        return map;
    }

    /// <summary>"S_AlchemicalSilver" → "Alchemical Silver".</summary>
    public static string DisplayName(string internalName)
    {
        var s = internalName.StartsWith("S_", StringComparison.Ordinal) ? internalName[2..] : internalName;
        s = Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        return s.Replace('_', ' ');
    }

    /// <summary>The game's "CrypticS / Parse7" table format: a string pool, then a counted list of sized records.</summary>
    private sealed class ParseBin
    {
        private readonly int _pool;
        private readonly int _poolSize;
        private readonly int _data;

        public ParseBin(byte[] bytes)
        {
            Bytes = bytes;
            if (bytes.Length < 32 || Encoding.ASCII.GetString(bytes, 0, 8) != "CrypticS")
                throw new InvalidDataException("Not a game data table.");
            var typeLen = BitConverter.ToUInt16(bytes, 12);
            var p = 14 + typeLen;
            _poolSize = BitConverter.ToInt32(bytes, p);
            _pool = p + 4;
            _data = (_pool + _poolSize + 3) & ~3;
        }

        public byte[] Bytes { get; }

        public uint U32(int at) => at >= 0 && at + 4 <= Bytes.Length ? BitConverter.ToUInt32(Bytes, at) : 0;
        public int U16(int at) => at >= 0 && at + 2 <= Bytes.Length ? BitConverter.ToUInt16(Bytes, at) : 0;

        /// <summary>A pool string by offset, or null when the value is not a string reference.</summary>
        public string? Str(uint off)
        {
            if (off == 0 || off >= _poolSize) return null;
            var start = _pool + (int)off;
            if (Bytes[start - 1] != 0) return null;
            var end = Array.IndexOf(Bytes, (byte)0, start, _pool + _poolSize - start);
            if (end < 0) return null;
            return Encoding.Latin1.GetString(Bytes, start, end - start);
        }

        public IEnumerable<(int Start, int End)> Records()
        {
            var count = U32(_data + 4);
            var p = _data + 8;
            for (var i = 0; i < count && p + 4 <= Bytes.Length; i++)
            {
                var size = (int)U32(p);
                var start = p + 4;
                var end = start + size;
                if (size <= 0 || end > Bytes.Length) yield break;
                yield return (start, end);
                p = end;
            }
        }
    }
}
