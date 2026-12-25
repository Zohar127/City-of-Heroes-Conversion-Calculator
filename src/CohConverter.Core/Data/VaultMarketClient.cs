using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CohConverter.Core.Data;

/// <summary>
/// Reads the auction market straight from Homecoming's CityVault API with the user's own token
/// (scope auction.read). One request gets everything: the hourly market export, a gzip JSON file with
/// supply and demand counts and the cached sale history for every item. It is downloaded only when the
/// user asks for prices, at most once an hour, and only again when the server says it changed.
/// </summary>
public sealed class VaultMarketClient
{
    public const string BaseUrl = "https://hcvault.cityofheroes.dev/api/v1/";
    public const string TokenPageUrl = "https://hcvault.cityofheroes.dev/settings";
    public const string DocsUrl = "https://hcvault.cityofheroes.dev/api/v1/docs";

    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly string _token;
    private VaultMarket? _market;

    public VaultMarketClient(HttpClient http, string cacheDir, string token)
    {
        _http = http;
        _cacheDir = cacheDir;
        _token = token.Trim();
    }

    private string ExportFile => Path.Combine(_cacheDir, "vault_auction_market.json.gz");

    private HttpRequestMessage Request(string path)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    /// <summary>Checks the token with one small search. Returns null when it works, otherwise a plain reason.</summary>
    public async Task<string?> TestAsync(CancellationToken ct = default)
    {
        using var req = Request("auction/search?q=EnhancementConverter");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (resp.IsSuccessStatusCode && IsOk(body)) return null;
        return resp.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "The Vault didn't accept this token. Check you copied all of it, and that it hasn't expired or been revoked.",
            HttpStatusCode.Forbidden => "This token is missing the \"Read auction data\" (auction.read) permission. Make a new one with that box ticked.",
            (HttpStatusCode)429 => "The token's rate limit was hit. Wait a minute and try again.",
            _ => $"The Vault answered {(int)resp.StatusCode} {resp.ReasonPhrase}. {ErrorText(body)}".Trim(),
        };
    }

    private static bool IsOk(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    private static string ErrorText(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("error", out var e) ? e.ToString() : "";
        }
        catch { return ""; }
    }

    /// <summary>
    /// The latest market export as a snapshot. Uses the file on disk when it is younger than an hour, asks the
    /// server with If-Modified-Since otherwise, and falls back to the file on disk if the Vault can't be reached.
    /// </summary>
    public async Task<MarketSnapshot> LoadAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await CacheGate.WaitAsync(ct);
        try { return await LoadLockedAsync(progress, ct); }
        finally { CacheGate.Release(); }
    }

    private static readonly SemaphoreSlim CacheGate = new(1, 1);
    private DateTime _loadedStamp;

    private static async Task<VaultMarket> ParseAsync(string path, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct);
        return await Task.Run(() => VaultMarket.Read(bytes), ct);
    }

    private async Task<MarketSnapshot> LoadLockedAsync(IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(_cacheDir);
        var file = new FileInfo(ExportFile);
        var validator = ExportFile + ".lastmodified";
        if (!file.Exists || file.LastWriteTimeUtc != _loadedStamp)
        {
            _market = null;
            if (file.Exists)
            {
                try
                {
                    _market = await ParseAsync(ExportFile, ct);
                    _loadedStamp = file.LastWriteTimeUtc;
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or OverflowException)
                {
                    progress?.Report("Cached export unreadable. Downloading a replacement…");
                }
            }
        }
        if (_market != null && DateTime.UtcNow - _loadedStamp < TimeSpan.FromHours(1))
            return _market.Snapshot;

        var tmp = ExportFile + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            progress?.Report("Downloading the Vault market export…");
            using var req = Request("auction/export");
            if (_market != null && File.Exists(validator)
                && DateTimeOffset.TryParseExact(await File.ReadAllTextAsync(validator, ct), "R",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var modified))
                req.Headers.IfModifiedSince = modified;
            using var resp = await _http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotModified && _market != null && req.Headers.IfModifiedSince != null)
            {
                File.SetLastWriteTimeUtc(ExportFile, DateTime.UtcNow);
            }
            else
            {
                if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new VaultTokenException("The Vault didn't accept your API token. Check it in Settings.");
                if (resp.StatusCode == HttpStatusCode.Forbidden) throw new VaultTokenException("Your Vault API token is missing the auction.read permission.");
                resp.EnsureSuccessStatusCode();
                await using (var fs = File.Create(tmp))
                    await resp.Content.CopyToAsync(fs, ct);
                var parsed = await ParseAsync(tmp, ct);
                ct.ThrowIfCancellationRequested();
                File.Delete(validator);
                File.Move(tmp, ExportFile, overwrite: true);
                _market = parsed;
                if (resp.Content.Headers.LastModified is { } stamp)
                    await File.WriteAllTextAsync(validator, stamp.ToString("R"), ct);
            }
            _loadedStamp = File.GetLastWriteTimeUtc(ExportFile);
        }
        catch (Exception ex) when (_market != null && !ct.IsCancellationRequested &&
            ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException or OverflowException)
        {
            progress?.Report($"Vault refresh failed ({ex.Message}). Using the last valid export.");
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        return _market!.Snapshot;
    }

    /// <summary>Sales history as bars, from the export already loaded: hourly for one day, daily for longer.</summary>
    public async Task<IReadOnlyList<PriceBar>> GetBarsAsync(string bucket, int days, CancellationToken ct = default)
    {
        if (_market is null) await LoadAsync(null, ct);
        return _market!.Bars(bucket, days, DateTime.UtcNow);
    }
}

public sealed class VaultTokenException(string message) : Exception(message);

/// <summary>The parsed export: one quote per auction bucket plus every sale, grouped by bucket.</summary>
public sealed class VaultMarket
{
    public readonly record struct Sale(long Epoch, double Price, int Quantity);

    private readonly Dictionary<string, Sale[]> _sales;

    private VaultMarket(MarketSnapshot snapshot, Dictionary<string, Sale[]> sales)
    {
        Snapshot = snapshot;
        _sales = sales;
        snapshot.Market = this;
    }

    public MarketSnapshot Snapshot { get; }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>Reads the export: a gzip file, or plain JSON if something already unpacked it.</summary>
    public static VaultMarket Read(byte[] bytes, DateTime? nowUtc = null)
    {
        using var raw = new MemoryStream(bytes, writable: false);
        using Stream json = bytes.Length > 1 && bytes[0] == 0x1f && bytes[1] == 0x8b
            ? new GZipStream(raw, CompressionMode.Decompress)
            : raw;
        var export = JsonSerializer.Deserialize<ExportDto>(json, Json) ?? new ExportDto();
        if (export.Counts?.Items is { } items && items != export.Items?.Count
            || export.Counts?.History is { } history && history != export.History?.Count)
            throw new InvalidDataException("Vault export counts do not match the downloaded data.");
        if (export.SchemaVersion != 2 || export.GeneratedAt is null || export.Items is not { Count: > 0 }
            || export.History is not { Count: > 0 } || export.Items.Any(i => i is null)
            || export.History.Any(h => h is null))
            throw new InvalidDataException("Incomplete or unsupported Vault export.");
        var market = From(export, nowUtc ?? DateTime.UtcNow);
        if (market._sales.Count == 0 || !market.Snapshot.Aliases.Values.Any(market._sales.ContainsKey))
            throw new InvalidDataException("Vault export contains no usable markets.");
        return market;
    }

    public static VaultMarket From(ExportDto export, DateTime nowUtc)
    {
        var bucketOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var quotes = new Dictionary<string, MarketQuote>(StringComparer.Ordinal);
        foreach (var it in export.Items)
        {
            var id = it.Identifier ?? it.Summary?.RawIdentifier;
            if (string.IsNullOrEmpty(id)) continue;
            var bucket = string.IsNullOrEmpty(it.BucketKey) ? id : it.BucketKey;
            bucketOf[id] = bucket;
            if (!quotes.TryGetValue(bucket, out var q))
            {
                quotes[bucket] = q = new MarketQuote
                {
                    BucketKey = bucket,
                    DisplayName = it.TranslatedName ?? bucket,
                    ItemClass = ClassOf(bucket),
                };
            }
            if (it.Summary is { } s)
            {
                q.QtyForSale += (int)(s.QuantityForSale ?? 0);
                q.QtyBidFor += (int)(s.QuantityBidFor ?? 0);
                if (s.LatestSeenAt is { } seen && (q.SupplyObservedUtc is null || seen > q.SupplyObservedUtc)) q.SupplyObservedUtc = seen;
            }
        }

        var lists = new Dictionary<string, List<Sale>>(StringComparer.Ordinal);
        foreach (var h in export.History)
        {
            if (string.IsNullOrWhiteSpace(h.RawIdentifier) || h.Price is not { } price || !double.IsFinite(price) || price <= 0) continue;
            var bucket = bucketOf.TryGetValue(h.RawIdentifier, out var b) ? b : h.RawIdentifier;
            var epoch = h.SaleTime is { } t ? new DateTimeOffset(Utc(t)).ToUnixTimeSeconds() : 0;
            if (epoch == 0) continue;
            if (!lists.TryGetValue(bucket, out var list)) lists[bucket] = list = new List<Sale>();
            list.Add(new Sale(epoch, price, Math.Max(1, (int)(h.Quantity ?? 1))));
        }

        var sales = new Dictionary<string, Sale[]>(StringComparer.Ordinal);
        var now = new DateTimeOffset(nowUtc).ToUnixTimeSeconds();
        foreach (var (bucket, list) in lists)
        {
            var arr = list.OrderBy(x => x.Epoch).ToArray();
            sales[bucket] = arr;
            if (!quotes.TryGetValue(bucket, out var q))
                quotes[bucket] = q = new MarketQuote { BucketKey = bucket, DisplayName = bucket, ItemClass = ClassOf(bucket) };
            var day = arr.Where(x => x.Epoch >= now - 86_400).ToArray();
            var week = arr.Where(x => x.Epoch >= now - 7 * 86_400).ToArray();
            q.Sales24h = day.Sum(x => x.Quantity);
            q.Sales7d = week.Sum(x => x.Quantity);
            q.Median24h = Median(day);
            q.Median7d = Median(week);
            if (arr.Length > 0)
            {
                q.LatestSalePrice = arr[^1].Price;
                q.LatestSaleUtc = DateTimeOffset.FromUnixTimeSeconds(arr[^1].Epoch).UtcDateTime;
            }
        }

        // Keep aliases separate so exact bucket keys always win.
        foreach (var key in quotes.Keys.Concat(bucketOf.Keys).ToArray())
        {
            var cut = key.LastIndexOf(' ');
            if (cut > 0 && int.TryParse(key[(cut + 1)..], out _))
                bucketOf.TryAdd(key[..cut], quotes.ContainsKey(key) ? key : bucketOf[key]);
        }

        var snap = new MarketSnapshot
        {
            FetchedUtc = Utc(export.GeneratedAt ?? nowUtc),
            Source = "Homecoming Vault (your API token)",
            Aliases = bucketOf,
            Quotes = quotes,
        };
        return new VaultMarket(snap, sales);
    }

    /// <summary>Quantity-weighted median price, or null with no sales.</summary>
    private static double? Median(Sale[] xs)
    {
        if (xs.Length == 0) return null;
        var sorted = xs.OrderBy(x => x.Price).ToArray();
        var half = sorted.Sum(x => x.Quantity) / 2.0;
        var run = 0;
        foreach (var x in sorted)
        {
            run += x.Quantity;
            if (run >= half) return x.Price;
        }
        return sorted[^1].Price;
    }

    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();

    private static string? ClassOf(string bucket) =>
        bucket.StartsWith("5 ", StringComparison.Ordinal) ? "enhancement"
        : bucket.StartsWith("12 ", StringComparison.Ordinal) ? "recipe"
        : null;

    public IEnumerable<Sale> Transactions(string bucket, int days, DateTime nowUtc)
    {
        if (Snapshot.Get(bucket) is not { } quote || !_sales.TryGetValue(quote.BucketKey, out var arr)) yield break;
        var end = new DateTimeOffset(nowUtc).ToUnixTimeSeconds();
        var cutoff = end - days * 86400L;
        foreach (var sale in arr)
            if (sale.Epoch >= cutoff && sale.Epoch <= end) yield return sale;
    }

    public IReadOnlyList<PriceBar> Bars(string bucket, int days, DateTime nowUtc)
    {
        var size = days <= 1 ? 3600L : 86_400L;
        return Transactions(bucket, days, nowUtc)
            .GroupBy(x => x.Epoch / size)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var qty = g.Sum(x => x.Quantity);
                var mean = g.Sum(x => x.Price * x.Quantity) / qty;
                return new PriceBar(DateTimeOffset.FromUnixTimeSeconds(g.Key * size).UtcDateTime, mean, g.Min(x => x.Price), g.Max(x => x.Price), qty);
            })
            .ToList();
    }

    // ---- export file shape (schema_version 2) ----

    public sealed class ExportDto
    {
        [JsonPropertyName("counts")] public CountsDto? Counts { get; set; }
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; }
        [JsonPropertyName("generated_at")] public DateTime? GeneratedAt { get; set; }
        [JsonPropertyName("items")] public List<ItemDto> Items { get; set; } = new();
        [JsonPropertyName("history")] public List<HistoryDto> History { get; set; } = new();
    }

    public sealed class CountsDto
    {
        [JsonPropertyName("items")] public int? Items { get; set; }
        [JsonPropertyName("history")] public int? History { get; set; }
    }

    public sealed class ItemDto
    {
        [JsonPropertyName("identifier")] public string? Identifier { get; set; }
        [JsonPropertyName("bucket_key")] public string? BucketKey { get; set; }
        [JsonPropertyName("translated_name")] public string? TranslatedName { get; set; }
        [JsonPropertyName("summary")] public SummaryDto? Summary { get; set; }
    }

    public sealed class SummaryDto
    {
        [JsonPropertyName("raw_identifier")] public string? RawIdentifier { get; set; }
        [JsonPropertyName("sale_listing_count")] public double? SaleListingCount { get; set; }
        [JsonPropertyName("bid_listing_count")] public double? BidListingCount { get; set; }
        [JsonPropertyName("quantity_for_sale")] public double? QuantityForSale { get; set; }
        [JsonPropertyName("quantity_bid_for")] public double? QuantityBidFor { get; set; }
        [JsonPropertyName("latest_seen_at")] public DateTime? LatestSeenAt { get; set; }
    }

    public sealed class HistoryDto
    {
        [JsonPropertyName("raw_identifier")] public string? RawIdentifier { get; set; }
        [JsonPropertyName("item_level")] public double? ItemLevel { get; set; }
        [JsonPropertyName("sale_time")] public DateTime? SaleTime { get; set; }
        [JsonPropertyName("price")] public double? Price { get; set; }
        [JsonPropertyName("quantity")] public double? Quantity { get; set; }
    }
}
