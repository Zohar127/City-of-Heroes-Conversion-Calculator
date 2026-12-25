using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace CohConverter.Core.Data;

/// <summary>
/// Loads enhancement set definitions (conversion groups, level ranges, pieces) from City of Data on Homecoming's
/// CityVault, which publishes the live server's own data files. The Vault offers them as one zip of about 18 MB, so
/// only the parts the calculator needs are kept on disk, and the zip is downloaded again only when it has changed.
/// No API token is needed.
/// </summary>
public sealed class CityOfDataClient
{
    public const string DefaultExportUrl = "https://hcvault.cityofheroes.dev/cod/export.zip?branch=live";

    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly string _exportUrl;

    public CityOfDataClient(HttpClient http, string cacheDir, string? exportUrl = null)
    {
        _http = http;
        _cacheDir = cacheDir;
        _exportUrl = exportUrl ?? DefaultExportUrl;
    }

    private string CacheFile => Path.Combine(_cacheDir, "cod_sets.json");

    /// <summary>
    /// The current set data. Asks the Vault whether its export changed and falls back to the copy on disk when the
    /// Vault can't be reached or sends something unusable.
    /// </summary>
    public async Task<GameData> LoadAsync(bool forceRefresh = false, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_cacheDir);
        var cached = TryReadCache();
        try
        {
            return ToGameData(await FetchAsync(forceRefresh ? null : cached, progress, ct));
        }
        catch (Exception ex) when (cached is { Sets.Count: > 0 } && !ct.IsCancellationRequested)
        {
            progress?.Report($"Couldn't update set data from the Vault ({ex.Message}). Using the saved copy.");
            return ToGameData(cached);
        }
    }

    private async Task<CacheDto> FetchAsync(CacheDto? cached, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Checking the Vault for new set data…");
        // Older caches came from another site, so they can stand in while offline but never count as current.
        var current = cached is { Format: >= CacheFormat } ? cached : null;
        using var req = new HttpRequestMessage(HttpMethod.Get, _exportUrl);
        if (current?.ETag is { } known && EntityTagHeaderValue.TryParse(known, out var tag))
            req.Headers.IfNoneMatch.Add(tag);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode == HttpStatusCode.NotModified && current is not null) return current;
        resp.EnsureSuccessStatusCode();

        var tmp = CacheFile + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            progress?.Report("Downloading set data from the Vault (about 18 MB)…");
            await using (var fs = File.Create(tmp))
                await resp.Content.CopyToAsync(fs, ct);
            progress?.Report("Reading set data…");
            var fresh = await ReadExportAsync(tmp, ct);
            fresh.ETag = resp.Headers.ETag?.ToString();
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(fresh, JsonOpts), ct);
            File.Move(tmp, CacheFile, overwrite: true);
            progress?.Report($"Loaded {fresh.Sets.Count} sets from the Vault, version {fresh.Revision}.");
            return fresh;
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private static async Task<CacheDto> ReadExportAsync(string path, CancellationToken ct)
    {
        await using var zip = await ZipFile.OpenReadAsync(path, ct);
        var entry = zip.GetEntry("city-of-data.json") ?? throw new InvalidDataException("The Vault export has no city-of-data.json.");
        // The JSON is over 300 MB unpacked. Reading it as a stream keeps only the fields named in the DTOs below.
        await using var json = await entry.OpenAsync(ct);
        var export = await JsonSerializer.DeserializeAsync<ExportDto>(json, ExportOpts, ct)
                     ?? throw new InvalidDataException("The Vault export is empty.");

        if (export.FormatVersion != 1 || export.Source?.Branch != "live")
            throw new InvalidDataException("The Vault export is in a format this version doesn't know.");
        if (export.EnhancementSets is not { Count: > 0 } sets || export.Powers is not { Count: > 0 } powers)
            throw new InvalidDataException("The Vault export has no enhancement sets.");

        var boosts = new Dictionary<string, PowerDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in powers)
            if (p.FullName is { } name && name.StartsWith("Boosts.", StringComparison.OrdinalIgnoreCase)) boosts[name] = p;

        var revision = export.Source.Ref is { Length: >= 7 } r ? r[..7] : "unknown";
        return new CacheDto
        {
            Format = CacheFormat,
            Revision = export.GeneratedAt is { } at ? $"{at:yyyy-MM-dd} ({revision})" : revision,
            FetchedUtc = DateTime.UtcNow,
            Sets = sets.Select(s => ToCompact(s, boosts)).ToList(),
        };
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

    private static CompactSet ToCompact(SetDto d, Dictionary<string, PowerDto> boosts)
    {
        if (string.IsNullOrEmpty(d.Name) || d.Members is not { Count: > 0 } || d.ConversionGroups is null)
            throw new InvalidDataException($"The Vault export has an incomplete enhancement set ({d.Name ?? "no name"}).");
        var pieces = new List<CompactPiece>();
        string? icon = null;
        foreach (var variants in d.Members)
        {
            // The crafted version is listed first, then the attuned one.
            var key = variants.FirstOrDefault() ?? "";
            if (!boosts.TryGetValue(key, out var boost) || string.IsNullOrEmpty(boost.DisplayName))
                throw new InvalidDataException($"The Vault export has no name for {key}.");
            icon ??= boost.IconName;
            pieces.Add(new CompactPiece { Name = boost.DisplayName, Key = key });
        }
        return new CompactSet
        {
            Key = d.Name,
            Name = VaultLabels.SetName(d.Name, pieces.Select(p => p.Name)),
            Group = VaultLabels.Group(d.Categories ?? new()),
            Conv = d.ConversionGroups.Select(VaultLabels.ConversionGroup).ToList(),
            Min = d.MinLevel,
            Max = d.MaxLevel,
            Pieces = pieces,
            Icon = icon,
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

    // ---- export file shape (formatVersion 1); its names are camelCase ----

    private static readonly JsonSerializerOptions ExportOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed class ExportDto
    {
        public int FormatVersion { get; set; }
        public DateTime? GeneratedAt { get; set; }
        public SourceDto? Source { get; set; }
        public List<SetDto>? EnhancementSets { get; set; }
        public List<PowerDto>? Powers { get; set; }
    }

    private sealed class SourceDto
    {
        public string? Branch { get; set; }
        public string? Ref { get; set; }
    }

    private sealed class SetDto
    {
        public string? Name { get; set; }
        public List<string>? Categories { get; set; }
        public List<string>? ConversionGroups { get; set; }
        public List<List<string>>? Members { get; set; }
        public int MinLevel { get; set; }
        public int MaxLevel { get; set; }
    }

    private sealed class PowerDto
    {
        public string? FullName { get; set; }
        public string? DisplayName { get; set; }
        public string? IconName { get; set; }
    }

    private const int CacheFormat = 3;

    public sealed class CacheDto
    {
        public int Format { get; set; }
        public string Revision { get; set; } = "";
        public string? ETag { get; set; }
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
