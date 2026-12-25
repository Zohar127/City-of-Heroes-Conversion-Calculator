using System.Text.Json;
using System.Text.Json.Serialization;

namespace CohConverter.Core.Data;

/// <summary>
/// Loads enhancement set definitions (conversion groups, level ranges, pieces) from City of Data,
/// which publishes the Homecoming server's own data files. Results are cached on disk per data revision.
/// </summary>
public sealed class CityOfDataClient
{
    public const string DefaultBaseUrl = "https://cod.uberguy.net/homecoming/";

    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly string _baseUrl;

    public CityOfDataClient(HttpClient http, string cacheDir, string? baseUrl = null)
    {
        _http = http;
        _cacheDir = cacheDir;
        _baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/') + "/";
    }

    private string CacheFile => Path.Combine(_cacheDir, "cod_sets.json");

    public async Task<GameData> LoadAsync(bool forceRefresh = false, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_cacheDir);
        var cached = TryReadCache();

        string? revision = null;
        IndexDto? index = null;
        try
        {
            progress?.Report("Checking City of Data revision…");
            index = await GetJsonAsync<IndexDto>("boost_sets/index.json", ct);
            revision = index?.Revision;
        }
        catch (Exception) when (cached is not null)
        {
            progress?.Report("City of Data unreachable; using cached set data.");
            return ToGameData(cached);
        }

        if (!forceRefresh && cached is not null && cached.Revision == revision && cached.Format >= CacheFormat)
            return ToGameData(cached);

        if (index?.SetNames is null || index.SetNames.Count == 0)
            throw new InvalidOperationException("City of Data returned an empty set index.");

        var sets = new SetDto?[index.SetNames.Count];
        var done = 0;
        using var gate = new SemaphoreSlim(6);
        var tasks = index.SetNames.Select(async (name, i) =>
        {
            await gate.WaitAsync(ct);
            try
            {
                sets[i] = await GetJsonAsync<SetDto>($"boost_sets/{Uri.EscapeDataString(name)}.json", ct);
                var n = Interlocked.Increment(ref done);
                if (n % 20 == 0) progress?.Report($"Downloading set data {n}/{index.SetNames.Count}…");
            }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);

        var cache = new CacheDto
        {
            Format = CacheFormat,
            Revision = revision ?? "unknown",
            FetchedUtc = DateTime.UtcNow,
            Sets = sets.Where(s => s is not null).Select(s => s!).Select(ToCompact).ToList(),
        };
        await File.WriteAllTextAsync(CacheFile, JsonSerializer.Serialize(cache, JsonOpts), ct);
        progress?.Report($"Loaded {cache.Sets.Count} sets (revision {cache.Revision}).");
        return ToGameData(cache);
    }

    /// <summary>Load from a JSON file in the cache format (used for tests and offline snapshots).</summary>
    public static GameData LoadFromFile(string path)
    {
        var cache = JsonSerializer.Deserialize<CacheDto>(File.ReadAllText(path), JsonOpts)
                    ?? throw new InvalidDataException("Bad set data file.");
        return ToGameData(cache);
    }

    private CacheDto? TryReadCache()
    {
        try
        {
            return File.Exists(CacheFile) ? JsonSerializer.Deserialize<CacheDto>(File.ReadAllText(CacheFile), JsonOpts) : null;
        }
        catch { return null; }
    }

    private async Task<T?> GetJsonAsync<T>(string relative, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(_baseUrl + relative, ct);
        resp.EnsureSuccessStatusCode();
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        return JsonSerializer.Deserialize<T>(HttpBody.Decode(bytes), JsonOpts);
    }

    private static CompactSet ToCompact(SetDto d)
    {
        var pieces = new List<CompactPiece>();
        for (var i = 0; i < (d.BoostLists?.Count ?? 0); i++)
        {
            var key = d.BoostLists![i].FirstOrDefault() ?? "";
            var name = d.Computed?.Boosts is { } b && i < b.Count ? b[i].FirstOrDefault() : null;
            pieces.Add(new CompactPiece { Name = name ?? key, Key = key });
        }
        return new CompactSet
        {
            Key = d.Name ?? "",
            Name = d.DisplayName ?? d.Name ?? "",
            Group = d.GroupName ?? "",
            Conv = d.ConversionGroups ?? new(),
            Min = d.MinLevel,
            Max = d.MaxLevel,
            Pieces = pieces,
            Icon = d.Computed?.Icons?.FirstOrDefault(),
        };
    }

    private static GameData ToGameData(CacheDto c) => new(c.Revision, c.Sets.Select(s =>
        GameData.CreateSet(s.Key, s.Name, s.Group, s.Conv, s.Min, s.Max, s.Pieces.Select(p => (p.Name, p.Key)).ToList(), s.Icon)));

    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private sealed class IndexDto
    {
        public string? Revision { get; set; }
        public List<string>? SetNames { get; set; }
    }

    private sealed class SetDto
    {
        public string? Name { get; set; }
        public string? DisplayName { get; set; }
        public string? GroupName { get; set; }
        public List<string>? ConversionGroups { get; set; }
        public List<List<string>>? BoostLists { get; set; }
        public int MinLevel { get; set; }
        public int MaxLevel { get; set; }
        public ComputedDto? Computed { get; set; }
    }

    private sealed class ComputedDto
    {
        public List<List<string>>? Boosts { get; set; }
        public List<string>? Icons { get; set; }
    }

    private const int CacheFormat = 2;

    public sealed class CacheDto
    {
        public int Format { get; set; }
        public string Revision { get; set; } = "";
        public DateTime FetchedUtc { get; set; }
        public List<CompactSet> Sets { get; set; } = new();
    }

    public sealed class CompactSet
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Group { get; set; } = "";
        public List<string> Conv { get; set; } = new();
        public int Min { get; set; }
        public int Max { get; set; }
        public List<CompactPiece> Pieces { get; set; } = new();
        public string? Icon { get; set; }
    }

    public sealed class CompactPiece
    {
        public string Name { get; set; } = "";
        public string Key { get; set; } = "";
    }
}
