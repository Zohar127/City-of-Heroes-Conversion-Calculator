namespace CohConverter.Core.Data;

/// <summary>Sales in one hour or day: average price, the low and high when the source gives them, and how many sold.</summary>
public sealed record PriceBar(DateTime StartUtc, double Mean, double? Low, double? High, int Quantity);

/// <summary>Price snapshot for one auction house bucket.</summary>
public sealed class MarketQuote
{
    public string BucketKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? ItemClass { get; set; }
    public string? Variant { get; set; }
    public double? Median7d { get; set; }
    public double? Median24h { get; set; }
    public double? LatestSalePrice { get; set; }
    public DateTime? LatestSaleUtc { get; set; }
    public int QtyForSale { get; set; }

    /// <summary>When the listings were last counted. The count can be hours older than the prices.</summary>
    public DateTime? SupplyObservedUtc { get; set; }
    public int QtyBidFor { get; set; }
    public int Sales24h { get; set; }
    public int Sales7d { get; set; }
}

public sealed class MarketSnapshot
{
    public DateTime FetchedUtc { get; set; }
    public string Source { get; set; } = "";
    public Dictionary<string, MarketQuote> Quotes { get; set; } = new(StringComparer.Ordinal);

    internal Dictionary<string,string> Aliases { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public VaultMarket? Market { get; internal set; }
    private Dictionary<string, MarketQuote>? _ci;

    /// <summary>Bucket keys are matched ignoring case: the AH spells a few of them differently (e.g. "Rope_a_dope_E").</summary>
    public MarketQuote? Get(string bucket)
    {
        if (Quotes.TryGetValue(bucket, out var q)) return q;
        _ci ??= Quotes.GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
        MarketQuote? Resolve(string key) => _ci.GetValueOrDefault(key)
            ?? (Aliases.TryGetValue(key, out var alias) ? _ci.GetValueOrDefault(alias) : null);
        if (Resolve(bucket) is { } exact) return exact;
        if (!bucket.StartsWith("12 ", StringComparison.Ordinal)) return null;
        return Resolve(bucket.StartsWith("12 Crafted_", StringComparison.OrdinalIgnoreCase)
            ? "12 " + bucket[11..] : "12 Crafted_" + bucket[3..]);
    }

    /// <summary>Find a non-enhancement item (salvage, converters) by words in its name.</summary>
    public MarketQuote? FindByName(params string[] words) =>
        Quotes.Values
            .Where(q => q.ItemClass is not ("recipe" or "enhancement"))
            .Where(q => words.All(w => q.DisplayName.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(q => q.DisplayName.Length)
            .FirstOrDefault();
}

/// <summary>Thrown when prices are asked for and no Vault API token has been saved.</summary>
public sealed class MissingVaultTokenException()
    : InvalidOperationException("Live prices need your own Vault API token. Open Settings and follow \"How to get one\" under Vault API token.");

/// <summary>
/// Where the app gets auction prices: Homecoming's CityVault, with the player's own API token.
/// Without a token there are no live prices; nothing else is contacted.
/// </summary>
public sealed class AuctionClient
{
    /// <summary>Set when the user saved a Vault API token. Null means no live prices.</summary>
    public VaultMarketClient? Vault { get; set; }

    public bool HasToken => Vault is not null;

    private VaultMarketClient Require() => Vault ?? throw new MissingVaultTokenException();

    /// <summary>The Vault market export, downloaded at most once an hour and only when asked for.</summary>
    public Task<MarketSnapshot> LoadAsync(IProgress<string>? progress = null, CancellationToken ct = default) =>
        Require().LoadAsync(progress, ct);

    /// <summary>Quantity-weighted average sale price over the last <paramref name="days"/> days, or null with no sales.</summary>
    public async Task<(double Average, int Quantity)?> GetAverageAsync(string bucket, int days, CancellationToken ct = default)
    {
        var bars = await GetBarsAsync(bucket, days, ct);
        double sum = 0;
        var qty = 0;
        foreach (var b in bars)
        {
            sum += b.Mean * b.Quantity;
            qty += b.Quantity;
        }
        return qty > 0 ? (sum / qty, qty) : null;
    }

    /// <summary>Sales history as bars (hourly for one day, daily for longer), oldest first, from the loaded export.</summary>
    public Task<IReadOnlyList<PriceBar>> GetBarsAsync(string bucket, int days, CancellationToken ct = default) =>
        Require().GetBarsAsync(bucket, days, ct);
}
