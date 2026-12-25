using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CohConverter.App.Services;
using CohConverter.Core.Engine;
using CohConverter.Core.GameFiles;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CohConverter.App.ViewModels;

public partial class CraftRowViewModel : ObservableObject
{
    public CraftRowViewModel(CraftCostRow row)
    {
        Rarity = row.Rarity;
        FeesText = string.Join(", ", row.Fees.OrderBy(f => f.Level).Select(f => $"{f.Level}={f.Fee.ToString("0", CultureInfo.InvariantCulture)}"));
        Common = row.Salvage.Common;
        Uncommon = row.Salvage.Uncommon;
        Rare = row.Salvage.Rare;
    }

    public string Rarity { get; }

    /// <summary>"level=fee" pairs, comma separated.</summary>
    [ObservableProperty] public partial string FeesText { get; set; }
    [ObservableProperty] public partial decimal Common { get; set; }
    [ObservableProperty] public partial decimal Uncommon { get; set; }
    [ObservableProperty] public partial decimal Rare { get; set; }

    public CraftCostRow ToModel()
    {
        var fees = FeesText.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', ':'))
            .Where(p => p.Length == 2
                        && int.TryParse(p[0].Trim(), out _)
                        && double.TryParse(p[1].Trim().Replace("_", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var fee) && double.IsFinite(fee) && fee >= 0)
            .Select(p => new FeePoint
            {
                Level = int.Parse(p[0].Trim(), CultureInfo.InvariantCulture),
                Fee = double.Parse(p[1].Trim().Replace("_", ""), NumberStyles.Any, CultureInfo.InvariantCulture),
            })
            .ToList();
        return new CraftCostRow
        {
            Rarity = Rarity,
            Fees = fees,
            Salvage = new SalvageNeed { Common = (int)Common, Uncommon = (int)Uncommon, Rare = (int)Rare },
        };
    }
}

public partial class SettingsViewModel : ViewModelBase
{
    private readonly AppSettings _app;

    public SettingsViewModel(AppSettings app)
    {
        _app = app;
        Load();
        HasVaultToken = !string.IsNullOrEmpty(TokenStore.Unprotect(_app.VaultToken));
        VaultStatus = HasVaultToken
            ? "A token is saved. Prices come straight from the Vault."
            : "No token saved yet. Live prices need one: follow the steps above.";
    }

    // ---- Vault API token ----

    /// <summary>Set game data for the coverage check, from the main window once it's loaded.</summary>
    public Func<CohConverter.Core.Data.GameData?>? Data { get; set; }

    public Uri TokenPageUrl => new(CohConverter.Core.Data.VaultMarketClient.TokenPageUrl);
    public Uri DocsUrl => new(CohConverter.Core.Data.VaultMarketClient.DocsUrl);

    [ObservableProperty] public partial string VaultTokenInput { get; set; } = "";
    [ObservableProperty] public partial bool HasVaultToken { get; set; }
    [ObservableProperty] public partial string VaultStatus { get; set; } = "";
    [ObservableProperty] public partial bool VaultStatusBad { get; set; }
    [ObservableProperty] public partial bool VaultBusy { get; set; }

    public string AuctionSourceName => HasVaultToken ? "Homecoming Vault (your API token)" : "No Vault token yet: see Settings";
    public Uri AuctionSourceUrl => HasVaultToken ? DocsUrl : TokenPageUrl;
    partial void OnHasVaultTokenChanged(bool value)
    {
        OnPropertyChanged(nameof(AuctionSourceName));
        OnPropertyChanged(nameof(AuctionSourceUrl));
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task SaveTokenAsync()
    {
        var token = VaultTokenInput.Trim();
        if (token.Length == 0) { VaultStatus = "Paste your token first."; VaultStatusBad = true; return; }
        VaultBusy = true;
        try
        {
            VaultStatus = "Checking the token with the Vault…";
            VaultStatusBad = false;
            var svc = AppServices.Instance;
            var client = new CohConverter.Core.Data.VaultMarketClient(svc.Http, svc.CacheDir, token);
            string? problem;
            try { problem = await client.TestAsync(); }
            catch (Exception ex) { problem = $"Couldn't reach the Vault: {ex.Message}"; }
            if (problem is not null)
            {
                VaultStatus = problem + " The token was not saved.";
                VaultStatusBad = true;
                return;
            }
            _app.VaultToken = TokenStore.Protect(token);
            svc.SaveSettings();
            svc.ApplyVaultToken();
            RulesChanged?.Invoke();
            VaultTokenInput = "";
            HasVaultToken = true;
            VaultStatus = (TokenStore.IsEncrypted ? "Token saved and encrypted for your Windows account." : "Token works for this session only.")
                          + " Checking which prices the Vault has…";
            await CheckCoverageAsync(client);
        }
        finally
        {
            VaultBusy = false;
        }
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task TestTokenAsync()
    {
        var token = TokenStore.Unprotect(_app.VaultToken);
        if (token is null) { VaultStatus = "No token saved."; VaultStatusBad = true; return; }
        VaultBusy = true;
        try
        {
            var svc = AppServices.Instance;
            var client = new CohConverter.Core.Data.VaultMarketClient(svc.Http, svc.CacheDir, token);
            string? problem;
            try { problem = await client.TestAsync(); }
            catch (Exception ex) { problem = $"Couldn't reach the Vault: {ex.Message}"; }
            VaultStatusBad = problem is not null;
            VaultStatus = problem ?? "Token works.";
            if (problem is null) await CheckCoverageAsync(client);
        }
        finally
        {
            VaultBusy = false;
        }
    }

    /// <summary>Downloads the market export once and reports how many IOs it has prices for.</summary>
    private async System.Threading.Tasks.Task CheckCoverageAsync(CohConverter.Core.Data.VaultMarketClient client)
    {
        try
        {
            var snap = await client.LoadAsync();
            var data = Data?.Invoke();
            var conv = snap.Get(CohConverter.Core.Engine.PriceBook.ConverterBucket) is not null;
            if (data is null)
            {
                VaultStatus += $" The export has {snap.Quotes.Count:N0} markets.";
                return;
            }
            var pieces = data.AllPieces.Where(p => !p.Set.IsAttunedOnly).ToList();
            var rec = pieces.Count(p => snap.Get(p.RecipeBucket) is not null);
            VaultStatus = VaultStatus.Replace(" Checking which prices the Vault has…", "")
                + " " + PlanService.Coverage(data, snap, _app.Costs.PriceWindow)
                          + (conv ? ", plus converters." : ", but no converter market was found, so the converter price falls back to Settings.");
            if (rec < pieces.Count / 10)
            {
                VaultStatus += " That's fewer than expected: the Vault may name items differently. Please tell the developer what this says.";
                VaultStatusBad = true;
            }
        }
        catch (Exception ex)
        {
            VaultStatus += $" Couldn't read the market export yet ({ex.Message}).";
        }
    }

    [RelayCommand]
    private void RemoveToken()
    {
        TokenStore.Clear();
        _app.VaultToken = null;
        AppServices.Instance.SaveSettings();
        AppServices.Instance.ApplyVaultToken();
        RulesChanged?.Invoke();
        HasVaultToken = false;
        VaultStatusBad = false;
        VaultStatus = "Token removed. Live prices are off until you save a new one. You can also revoke it on the Vault's API Tokens page.";
    }

    public ObservableCollection<CraftRowViewModel> CraftRows { get; } = new();

    [ObservableProperty] public partial string ConverterPrice { get; set; } = "";
    [ObservableProperty] public partial string CatalystPrice { get; set; } = "";
    [ObservableProperty] public partial string BoosterPrice { get; set; } = "";
    [ObservableProperty] public partial string CommonSalvagePrice { get; set; } = "";
    [ObservableProperty] public partial string UncommonSalvagePrice { get; set; } = "";
    [ObservableProperty] public partial string RareSalvagePrice { get; set; } = "";
    [ObservableProperty] public partial decimal AuctionFeePercent { get; set; }
    [ObservableProperty] public partial decimal MinSales7d { get; set; }
    [ObservableProperty] public partial decimal MinCraftLevel { get; set; }
    [ObservableProperty] public partial decimal MaxCraftLevel { get; set; }
    [ObservableProperty] public partial bool AllowEnhancementMules { get; set; }
    [ObservableProperty] public partial int OutcomeModelIndex { get; set; }
    [ObservableProperty] public partial string SavedNote { get; set; } = "";
    [ObservableProperty] public partial string HomecomingFolder { get; set; } = "";
    [ObservableProperty] public partial string IconStatus { get; set; } = "";

    /// <summary>Set by the window: shows a folder picker and returns the chosen path.</summary>
    public Func<System.Threading.Tasks.Task<string?>>? PickFolder { get; set; }

    private void Load()
    {
        var c = _app.Costs;
        CraftRows.Clear();
        foreach (var r in c.CraftCosts) CraftRows.Add(new CraftRowViewModel(r));
        ConverterPrice = Str(c.ConverterPriceOverride);
        CatalystPrice = Str(c.CatalystPriceOverride);
        BoosterPrice = Str(c.BoosterPriceOverride);
        CommonSalvagePrice = Str(c.CommonSalvagePriceOverride);
        UncommonSalvagePrice = Str(c.UncommonSalvagePriceOverride);
        RareSalvagePrice = Str(c.RareSalvagePriceOverride);
        AuctionFeePercent = (decimal)c.AuctionFeePercent;
        MinSales7d = c.MinSales7d;
        MinCraftLevel = c.MinCraftLevel;
        MaxCraftLevel = c.MaxCraftLevel;
        AllowEnhancementMules = c.AllowEnhancementMules;
        OutcomeModelIndex = (int)c.OutcomeModel;
        HomecomingFolder = _app.HomecomingFolder ?? "";
    }

    public event Action? RulesChanged;

    /// <summary>Copy the form into the settings object (without saving to disk).</summary>
    public void Apply()
    {
        var c = _app.Costs;
        var before = System.Text.Json.JsonSerializer.Serialize(c);
        c.CraftCosts = CraftRows.Select(r => r.ToModel()).ToList();
        c.ConverterPriceOverride = Parse(ConverterPrice);
        c.CatalystPriceOverride = Parse(CatalystPrice);
        c.BoosterPriceOverride = Parse(BoosterPrice);
        c.CommonSalvagePriceOverride = Parse(CommonSalvagePrice);
        c.UncommonSalvagePriceOverride = Parse(UncommonSalvagePrice);
        c.RareSalvagePriceOverride = Parse(RareSalvagePrice);
        c.AuctionFeePercent = (double)AuctionFeePercent;
        c.MinSales7d = (int)MinSales7d;
        c.MinCraftLevel = (int)MinCraftLevel;
        c.MaxCraftLevel = (int)MaxCraftLevel;
        c.AllowEnhancementMules = AllowEnhancementMules;
        c.OutcomeModel = (OutcomeModel)OutcomeModelIndex;
        var folder = string.IsNullOrWhiteSpace(HomecomingFolder) ? null : HomecomingFolder.Trim();
        var changed = before != System.Text.Json.JsonSerializer.Serialize(c) || _app.HomecomingFolder != folder;
        _app.HomecomingFolder = folder;
        if (changed) RulesChanged?.Invoke();
    }

    public async System.Threading.Tasks.Task ReloadIconsAsync()
    {
        var folder = _app.HomecomingFolder;
        var plans = AppServices.Instance.Plans;
        if (string.IsNullOrEmpty(folder))
        {
            await IconService.Instance.LoadAsync(null);
            plans.Recipes = null;
            IconStatus = "No Homecoming folder set, so sets are shown without icons and crafting costs are estimates.";
            return;
        }
        IconStatus = "Reading icons and recipes from your install…";
        await IconService.Instance.LoadAsync(folder);
        plans.Recipes = await System.Threading.Tasks.Task.Run(() =>
        {
            try { return RecipeLibrary.Load(folder); }
            catch (Exception) { return null; }
        });
        var svc = IconService.Instance;
        var icons = svc.IsLoaded
            ? $"Found {svc.IconCount} enhancement icons in {svc.ArchivesRead} .pigg files."
            : $"No enhancement icons found under {folder}. Pick the folder that contains \"assets\".";
        var recipes = plans.Recipes is { } r
            ? $" Read {r.Count:N0} set recipes, so salvage and crafting fees are exact."
            : " Couldn't read recipes (bin.pigg), so crafting costs are estimates from the table below.";
        IconStatus = icons + recipes + " Everything is read from your install and never copied.";
        RecipesLoaded?.Invoke();
    }

    /// <summary>Raised after the install's recipes have been (re)read.</summary>
    public event Action? RecipesLoaded;

    [RelayCommand]
    private async System.Threading.Tasks.Task Browse()
    {
        if (PickFolder is null) return;
        var path = await PickFolder();
        if (string.IsNullOrEmpty(path)) return;
        HomecomingFolder = path;
        Apply();
        AppServices.Instance.SaveSettings();
        await ReloadIconsAsync();
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task Save()
    {
        var oldFolder = _app.HomecomingFolder;
        Apply();
        AppServices.Instance.SaveSettings();
        SavedNote = "Saved. The next calculation uses these values.";
        if (!string.Equals(oldFolder, _app.HomecomingFolder, StringComparison.OrdinalIgnoreCase)) await ReloadIconsAsync();
    }

    [RelayCommand]
    private void ResetCraftCosts()
    {
        CraftRows.Clear();
        foreach (var r in CostSettings.DefaultCraftCosts()) CraftRows.Add(new CraftRowViewModel(r));
        SavedNote = "Craft costs reset to the starting estimates. Press Save to keep them.";
    }

    private static string Str(double? v) => v?.ToString("0", CultureInfo.InvariantCulture) ?? "";

    /// <summary>Accepts 60000, 60,000, 60k or 1.5M. Blank means "use the AH price".</summary>
    public static double? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().Replace(",", "").Replace("_", "");
        var mult = 1.0;
        if (s.EndsWith("k", System.StringComparison.OrdinalIgnoreCase)) { mult = 1e3; s = s[..^1]; }
        else if (s.EndsWith("m", System.StringComparison.OrdinalIgnoreCase)) { mult = 1e6; s = s[..^1]; }
        else if (s.EndsWith("b", System.StringComparison.OrdinalIgnoreCase)) { mult = 1e9; s = s[..^1]; }
        return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) && v >= 0 && double.IsFinite(v * mult) ? v * mult : null;
    }
}
