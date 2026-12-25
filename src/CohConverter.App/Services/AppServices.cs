using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using CohConverter.Core.Data;
using CohConverter.Core.Engine;

namespace CohConverter.App.Services;

/// <summary>Shared clients and the settings file. Nothing here polls: every network call is made on a user action.</summary>
public sealed class AppServices
{
    public static AppServices Instance { get; } = new();

    private AppServices()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local)) local = AppContext.BaseDirectory;
        DataDir = Path.Combine(local, "CohConverterCalc");
        CacheDir = Path.Combine(DataDir, "cache");
        Directory.CreateDirectory(CacheDir);

        Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("CohConverterCalc/0.13.0");

        Settings = LoadSettings();
        if (Settings.VaultToken?.StartsWith("plain:", StringComparison.Ordinal) == true)
        {
            Settings.VaultToken = null;
            SaveSettings();
        }
        CityOfData = new CityOfDataClient(Http, CacheDir);
        Auction = new AuctionClient();
        Plans = new PlanService(Auction);
        ApplyVaultToken();
    }

    public string DataDir { get; }
    public string CacheDir { get; }
    public HttpClient Http { get; }
    public AppSettings Settings { get; }
    public CityOfDataClient CityOfData { get; }
    public AuctionClient Auction { get; }
    public PlanService Plans { get; }

    private string SettingsFile => Path.Combine(DataDir, "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), Json) ?? new AppSettings();
        }
        catch
        {
            // A broken settings file falls back to defaults.
        }
        return new AppSettings();
    }

    /// <summary>Use the saved Vault token for prices. Without one there are no live prices.</summary>
    public void ApplyVaultToken()
    {
        var token = TokenStore.Unprotect(Settings.VaultToken);
        Auction.Vault = string.IsNullOrWhiteSpace(token) ? null : new VaultMarketClient(Http, CacheDir, token);
    }

    public void SaveSettings() => File.WriteAllText(SettingsFile, JsonSerializer.Serialize(Settings, Json));
}

public sealed class AppSettings
{
    public CostSettings Costs { get; set; } = new();

    /// <summary>The user's Homecoming install. Icons are read from its .pigg files; nothing is copied.</summary>
    public string? HomecomingFolder { get; set; }

    /// <summary>The last target and options, restored on the next start.</summary>
    public LastPlan? Last { get; set; }

    /// <summary>Set picker style: false is the plain list, true the Category > Set > IO tree.</summary>
    public bool TreeView { get; set; }

    /// <summary>The user's CityVault API token, encrypted with <see cref="TokenStore"/>. Never stored as plain text on Windows.</summary>
    public string? VaultToken { get; set; }

    /// <summary>Colour theme: Classic, Hero, Villain or Praetorian.</summary>
    public string? Theme { get; set; }
}

public sealed class LastPlan
{
    public string? SetKey { get; set; }
    public List<string> Pieces { get; set; } = new();
    public bool Resell { get; set; }
    public bool Flip { get; set; }
    public bool Attune { get; set; }
    public int Boosters { get; set; }
    public int Mules { get; set; }
    public int MinLevel { get; set; }
    public int MaxLevel { get; set; }
}
