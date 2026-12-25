using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CohConverter.Core.Data;

namespace CohConverter.Tests;

public sealed class CityOfDataTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();

    public void Dispose() => _folder.Delete(true);

    private const string Good = """
        {"formatVersion":1,"generatedAt":"2026-12-08T15:13:42Z","source":{"branch":"live","ref":"83fd859d5fe7"},
         "archetypes":[{"name":"Blaster","extra":[1,2]}],
         "enhancementSets":[
          {"name":"Executioners_Contract","categories":["Sniper_Powers"],"minLevel":20,"maxLevel":50,"conversionGroups":["ECUncommon","ECSniper"],
           "members":[["Boosts.Crafted_Executioners_Contract_A.Crafted_Executioners_Contract_A","Boosts.Attuned_Executioners_Contract_A.Attuned_Executioners_Contract_A"]]},
          {"name":"Positrons_Blast","categories":["Ranged_AoE_Powers"],"minLevel":20,"maxLevel":50,"conversionGroups":["ECRare","ECTargetedAoE"],
           "members":[["Boosts.Crafted_Positrons_Blast_A.Crafted_Positrons_Blast_A"]]},
          {"name":"New_Set","categories":["Brand_New_Powers"],"minLevel":10,"maxLevel":30,"conversionGroups":["ECRare","ECBrandNew"],
           "members":[["Boosts.Crafted_New_Set_A.Crafted_New_Set_A"]]}],
         "powers":[
          {"fullName":"Boosts.Crafted_Executioners_Contract_A.Crafted_Executioners_Contract_A","displayName":"Executioners Contract: Accuracy/Damage","iconName":"E_ICON_Ex.tga","effectsJson":[{}]},
          {"fullName":"Boosts.Crafted_Positrons_Blast_A.Crafted_Positrons_Blast_A","displayName":"Positron's Blast: Accuracy/Damage","iconName":"E_ICON_Pos.tga"},
          {"fullName":"Boosts.Crafted_New_Set_A.Crafted_New_Set_A","displayName":"New Set: Accuracy/Damage","iconName":null}],
         "powerFx":{"a":{"b":1}}}
        """;

    private static HttpResponseMessage Zip(string json, string etag = "W/\"v1\"")
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("city-of-data.json").Open(), new UTF8Encoding(false)))
            w.Write(json);
        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ms.ToArray()) };
        resp.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        return resp;
    }

    private CityOfDataClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new HttpClient(new Fake(respond)), _folder.FullName);

    [Fact]
    public async Task ReadsSetsWithInGameNames()
    {
        Uri? asked = null;
        var data = await Client(r => { asked = r.RequestUri; return Zip(Good); }).LoadAsync();

        Assert.Equal("https://hcvault.cityofheroes.dev/cod/export.zip?branch=live", asked!.ToString());
        Assert.Equal("2026-12-08 (83fd859)", data.Revision);
        var pos = data.SetsByKey["Positrons_Blast"];
        Assert.Equal("Positron's Blast", pos.DisplayName);
        Assert.Equal("Ranged AoE Damage", pos.GroupName);
        Assert.Equal(new[] { "Rarity: Rare", "Category: Ranged AoE" }, pos.ConversionGroups);
        Assert.Equal((20, 50), (pos.MinLevel, pos.MaxLevel));
        Assert.Equal("E_ICON_Pos.tga", pos.Icon);
        Assert.Equal("Accuracy/Damage", pos.Pieces[0].ShortName);
        Assert.Equal("12 Positrons_Blast_A", pos.Pieces[0].RecipeBucket);
        Assert.Equal("Executioner's Contract", data.SetsByKey["Executioners_Contract"].DisplayName);

        var unknown = data.SetsByKey["New_Set"];
        Assert.Equal(new[] { "Rarity: Rare", "Category: Brand New" }, unknown.ConversionGroups);
        Assert.Equal("Brand New", unknown.GroupName);
        Assert.Empty(_folder.GetFiles("*.part"));
    }

    [Fact]
    public async Task AsksOnlyForChangesUnlessForced()
    {
        var sent = new List<string>();
        var client = Client(r =>
        {
            sent.Add(r.Headers.IfNoneMatch.ToString());
            return sent[^1] == "" ? Zip(Good) : new HttpResponseMessage(HttpStatusCode.NotModified);
        });
        await client.LoadAsync();
        Assert.Equal(3, (await client.LoadAsync()).Sets.Count);
        await client.LoadAsync(forceRefresh: true);
        Assert.Equal(new[] { "", "W/\"v1\"", "" }, sent);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("{\"formatVersion\":2}")]
    [InlineData("{\"formatVersion\":1,\"source\":{\"branch\":\"open_beta\"}}")]
    [InlineData("{\"formatVersion\":1,\"source\":{\"branch\":\"live\"},\"enhancementSets\":[],\"powers\":[]}")]
    public async Task KeepsTheSavedCopyWhenTheVaultFails(string body)
    {
        await Client(_ => Zip(Good)).LoadAsync();
        var bad = Client(_ => body == "offline" ? throw new HttpRequestException("offline") : Zip(body, "W/\"v2\""));
        Assert.Equal(3, (await bad.LoadAsync()).Sets.Count);
        Assert.Equal(3, (await bad.LoadAsync(forceRefresh: true)).Sets.Count);
        Assert.Empty(_folder.GetFiles("*.part"));

        File.Delete(Path.Combine(_folder.FullName, "cod_sets.json"));
        await Assert.ThrowsAnyAsync<Exception>(() => bad.LoadAsync());
    }

    [Fact]
    public async Task ReplacesACacheFromTheOldSite()
    {
        var old = """{"format":2,"revision":"old","sets":[{"key":"Old","name":"Old","group":"","conv":["Rarity: Rare"],"min":10,"max":20,"pieces":[]}]}""";
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "cod_sets.json"), old);
        Assert.Equal("old", (await Client(_ => throw new HttpRequestException("offline")).LoadAsync()).Revision);
        Assert.Equal(3, (await Client(r => { Assert.Empty(r.Headers.IfNoneMatch); return Zip(Good); }).LoadAsync()).Sets.Count);
    }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }
}
