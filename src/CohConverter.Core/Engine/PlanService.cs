using CohConverter.Core.Data;
using CohConverter.Core.GameFiles;

namespace CohConverter.Core.Engine;

/// <summary>
/// Prices every candidate from the same export before applying the result limit.
/// </summary>
public sealed class PlanService
{
    private readonly AuctionClient _auction;

    public PlanService(AuctionClient auction) => _auction = auction;

    public static int WindowDays(PriceWindow w) => w switch
    {
        PriceWindow.Today => 1,
        PriceWindow.ThisWeek => 7,
        PriceWindow.ThisMonth => 30,
        _ => 365,
    };

    /// <summary>Recipes read from the user's install; null falls back to the estimate table.</summary>
    public RecipeLibrary? Recipes { get; set; }

    public async Task<(PlanResult Result, PriceBook Prices)> CalculateAsync(GameData data, CostSettings settings, PlanRequest request,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var book = await PricesAsync(settings, data.AllPieces.SelectMany(p =>
            new[] { p.RecipeBucket, p.EnhancementBucket }), progress, ct);
        progress?.Report("Searching conversion paths…");
        return (await Task.Run(() => Planner.FindPaths(data, book, request, ct), ct), book);
    }

    /// <summary>A price book with window prices for the given items, for the simulator.</summary>
    public async Task<PriceBook> PricesAsync(CostSettings settings, IEnumerable<string> buckets,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var snap = await _auction.LoadAsync(progress, ct);
        var book = new PriceBook(snap, settings) { Recipes = Recipes, RequireWindowForItems = true };
        progress?.Report("Reading sales history…");
        await RefineAsync(book, PriceBook.CommonBuckets.Concat(buckets), ct);
        return book;
    }

    public Task RefineAsync(PriceBook book, IEnumerable<string> buckets, CancellationToken ct) => Task.Run(() =>
    {
        var days = WindowDays(book.Settings.PriceWindow);
        var now = DateTime.UtcNow;
        if (book.Snapshot?.Market is not { } market) return;
        foreach (var key in buckets.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            if (book.HasWindowPrice(key)) continue;
            double sum = 0;
            int count = 0;
            foreach (var sale in market.Transactions(key, days, now))
            {
                sum += sale.Price * sale.Quantity;
                count += sale.Quantity;
            }
            if (count > 0) book.SetWindowPrice(key, new WindowPrice(sum / count, count));
        }
    }, ct);

    public static string Coverage(GameData data, MarketSnapshot snap, PriceWindow window)
    {
        var pieces = data.AllPieces.Where(p => !p.Set.IsAttunedOnly).ToList();
        var now = DateTime.UtcNow;
        string Count(IEnumerable<string> keys)
        {
            int matched = 0, priced = 0;
            foreach (var key in keys)
            {
                if (snap.Get(key) is null) continue;
                matched++;
                if (snap.Market?.Transactions(key, WindowDays(window), now).Any() == true) priced++;
            }
            return $"{priced}/{matched}";
        }
        var warning = now - snap.FetchedUtc > TimeSpan.FromHours(2) ? "STALE · " : "";
        return $"{warning}Vault {snap.FetchedUtc.ToUniversalTime():MMM d HH:mm} UTC · {PriceBook.WindowLabel(window)}"
            + $" · priced/matched of {pieces.Count} IOs · recipes {Count(pieces.Select(p => p.RecipeBucket))}"
            + $" · enhancements {Count(pieces.Select(p => p.EnhancementBucket))}";
    }
}
