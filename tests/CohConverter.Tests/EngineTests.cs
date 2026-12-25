using CohConverter.Core.Data;
using CohConverter.Core.Engine;

namespace CohConverter.Tests;

public class EngineTests
{
    private static readonly GameData Data = CityOfDataClient.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sets.json"));

    private static EnhSet Set(string name) => Data.Sets.Single(s => s.DisplayName == name);

    private static TargetSolution SolveFor(int level, IReadOnlyList<Piece> targets, CostSettings? rules = null)
    {
        rules ??= new CostSettings();
        var sets = targets.Select(t => t.Set).ToHashSet();
        var m = LevelModel.Build(Data, level, rules, s => sets.Contains(s));
        var isTarget = m.States.Select(st => st.Piece is not null && targets.Contains(st.Piece)).ToArray();
        return TargetSolver.Solve(m, isTarget);
    }

    [Fact]
    public void Level45_RedFortune_ByCategory_OnlyHitsReactiveDefensesOrLotG()
    {
        var m = LevelModel.Build(Data, 45, new CostSettings(), _ => false);
        var rf = m.StateOf(Set("Red Fortune").Pieces[0])!.Value;
        var cat = m.Actions[rf].Single(a => a.Kind == ConversionKind.Category);
        Assert.Equal(new[] { "Luck of the Gambler", "Reactive Defenses" }, cat.Pool.Select(p => p.Set.DisplayName).OrderBy(x => x));
    }

    [Fact]
    public void Level45_AnyLotG_FromRedFortune_TakesFourConverters()
    {
        // Each category roll is 50/50 between Reactive Defenses and LotG, and RD rolls back into {RF, LotG}.
        var sol = SolveFor(45, Set("Luck of the Gambler").Pieces);
        var rf = sol.Model.StateOf(Set("Red Fortune").Pieces[0])!.Value;
        Assert.Equal(4.0, sol.ExpectedConverters[rf], 6);
        Assert.Equal(ConversionKind.Category, sol.BestAction(rf)!.Kind);
    }

    [Fact]
    public void LowerLevelHasBiggerPoolsAndCostsMore()
    {
        var lotg = Set("Luck of the Gambler").Pieces;
        var at45 = SolveFor(45, lotg);
        var at35 = SolveFor(35, lotg);
        var rf = Set("Red Fortune").Pieces[0];
        Assert.True(at35.ExpectedConverters[at35.Model.StateOf(rf)!.Value] > at45.ExpectedConverters[at45.Model.StateOf(rf)!.Value]);
    }

    [Fact]
    public void FearExample_Nightmare_AtLevel35_CategoryIsGuaranteedGlimpse()
    {
        var m = LevelModel.Build(Data, 35, new CostSettings(), _ => false);
        var nm = m.StateOf(Set("Nightmare").Pieces[0])!.Value;
        var cat = m.Actions[nm].Single(a => a.Kind == ConversionKind.Category);
        Assert.Single(cat.Pool);
        Assert.Equal("Glimpse of the Abyss", cat.Pool[0].Set.DisplayName);
    }

    [Fact]
    public void SpecificPiece_MatchesSimulation()
    {
        var target = Set("Luck of the Gambler").Pieces[5];
        var sol = SolveFor(50, new[] { target });
        var start = sol.Model.StateOf(Set("Horror").Pieces.Count > 0 ? Set("Red Fortune").Pieces[0] : target)!.Value;
        var exact = sol.ExpectedConverters[start];
        var sim = PlanDetails.Simulate(sol, start, runs: 40_000);
        Assert.InRange(sim.MeanConverters, exact * 0.95, exact * 1.05);
        // Starting in the target set (not the target piece), in-set (3) is never worse than leaving.
        var other = sol.Model.StateOf(Set("Luck of the Gambler").Pieces[0])!.Value;
        Assert.True(sol.ExpectedConverters[other] <= 15.0 + 1e-9);
    }

    [Fact]
    public void UnreachableTargetIsInfinite()
    {
        // An uncommon can never become a purple.
        var sol = SolveFor(50, Set("Hecatomb").Pieces);
        var rf = sol.Model.StateOf(Set("Red Fortune").Pieces[0])!.Value;
        Assert.True(double.IsPositiveInfinity(sol.ExpectedConverters[rf]));
    }

    [Fact]
    public void ExpectedVisitsAreConsistent()
    {
        var sol = SolveFor(45, Set("Luck of the Gambler").Pieces);
        var rf = sol.Model.StateOf(Set("Red Fortune").Pieces[0])!.Value;
        var steps = PlanDetails.Steps(sol, rf);
        var expectedCost = steps.Sum(s => s.ExpectedVisits * s.Action!.Cost);
        Assert.Equal(sol.ExpectedConverters[rf], expectedCost, 6);
    }

    [Fact]
    public void PlannerPicksCheapRecipeAndCountsCraftCost()
    {
        var snap = new MarketSnapshot { FetchedUtc = DateTime.UtcNow };
        void P(string bucket, double price) => snap.Quotes[bucket] = new MarketQuote { BucketKey = bucket, Median7d = price, Sales7d = 10 };
        foreach (var p in Data.AllPieces)
        {
            P(p.RecipeBucket, 500_000);
            P(p.EnhancementBucket, 5_000_000);
        }
        foreach (var p in Set("Red Fortune").Pieces) P(p.RecipeBucket, 1_000);
        P(PriceBook.ConverterBucket, 50_000);

        var settings = new CostSettings();
        var prices = new PriceBook(snap, settings);
        var result = Planner.FindPaths(Data, prices, new PlanRequest { Targets = Set("Luck of the Gambler").Pieces });
        var best = result.Options[0];
        Assert.Equal("Red Fortune", best.Start.Set.DisplayName);
        Assert.Equal(MuleSource.Recipe, best.Source);
        Assert.True(best.Level >= 41, $"level {best.Level}"); // only 41+ narrows the Defense pool to RD + LotG
        Assert.Equal(4.0, best.ExpectedConverters, 6);
        Assert.True(best.CraftFee > 0 && best.SalvageCost > 0);
        Assert.Equal(best.MuleCost + 4 * 50_000, best.TotalCost, 3);
    }

    [Fact]
    public void MuleChoiceControlsSourcesAndBothKeepsFinishedEnhancements()
    {
        var snap = new MarketSnapshot { FetchedUtc = DateTime.UtcNow };
        void P(string bucket, double price) => snap.Quotes[bucket] = new MarketQuote { BucketKey = bucket, Median7d = price, Sales7d = 10 };
        foreach (var p in Data.AllPieces)
        {
            P(p.RecipeBucket, 1_000);           // recipes far cheaper, so they'd fill the list on cost alone
            P(p.EnhancementBucket, 5_000_000);
        }
        P(PriceBook.ConverterBucket, 50_000);
        var prices = new PriceBook(snap, new CostSettings());
        var targets = Set("Luck of the Gambler").Pieces;

        var buy = Planner.FindPaths(Data, prices, new PlanRequest { Targets = targets, Mules = MuleChoice.BuyOnly });
        Assert.NotEmpty(buy.Options);
        Assert.All(buy.Options, o => Assert.Equal(MuleSource.Enhancement, o.Source));

        var craft = Planner.FindPaths(Data, prices, new PlanRequest { Targets = targets, Mules = MuleChoice.CraftOnly });
        Assert.All(craft.Options, o => Assert.Equal(MuleSource.Recipe, o.Source));

        var both = Planner.FindPaths(Data, prices, new PlanRequest { Targets = targets, Mules = MuleChoice.Both, MaxResults = 40 });
        Assert.True(both.Options.Count <= 40);
        Assert.Contains(both.Options, o => o.Source == MuleSource.Enhancement);
        Assert.NotNull(both.BestBought);
        Assert.NotNull(both.BestCrafted);
        Assert.Contains(both.Options, o => targets.Contains(o.Start) && o.ExpectedConverters == 0); // the target's own recipe is listed
        var costs = both.Options.Select(o => o.TotalCost).ToList();
        Assert.Equal(costs.OrderBy(c => c), costs);
    }

    [Fact]
    public void SimulatorDrawsFromTheRightPoolAndMatchesTheExpectedConverters()
    {
        var target = Set("Glimpse of the Abyss").Pieces;
        var sim = new ConversionSimulator(Data, 35, target, new CostSettings(), new Random(7));
        var start = Set("Nightmare").Pieces[0];
        var choices = sim.ChoicesFor(start);
        var cat = Assert.Single(choices, c => c.Kind == ConversionKind.Category);
        Assert.True(cat.IsBest);
        Assert.Equal(1.0, cat.HitChance, 3);
        Assert.Contains(choices, c => c.Kind == ConversionKind.InSet && c.HitChance == 0);

        // Within Set always stays in the set and never returns the same piece.
        for (var i = 0; i < 50; i++)
        {
            var p = sim.Convert(start, ConversionKind.InSet);
            Assert.Equal(start.Set, p.Set);
            Assert.NotEqual(start, p);
        }

        // Automatic runs average out to the solver's expectation.
        var lotg = Set("Luck of the Gambler").Pieces;
        var sim2 = new ConversionSimulator(Data, 45, lotg, new CostSettings(), new Random(11));
        var from = Set("Red Fortune").Pieces[0];
        var runs = Enumerable.Range(1, 3000).Select(i => sim2.Run(i, from)).ToList();
        Assert.All(runs, r => Assert.True(r.ReachedTarget));
        Assert.All(runs, r => Assert.Contains(r.End, lotg));
        Assert.InRange(runs.Average(r => r.Converters), sim2.ExpectedFrom(from) * 0.9, sim2.ExpectedFrom(from) * 1.1);

        var costs = new SimCosts(100_000, 50_000, 400_000, 300_000);
        Assert.Equal(6, costs.UseBreakEven);
        Assert.Equal(4, costs.ResellBreakEven);
        var report = SimulatorReport.Text(runs.Take(5).ToList(), costs, "Luck of the Gambler", 45, "Red Fortune recipe", v => v.ToString("0"));
        Assert.Contains("Run 1:", report);
        Assert.Contains(from.Name, report);
    }

    [Fact]
    public void ReadsTheVaultMarketExport()
    {
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        string T(double hoursAgo) => now.AddHours(-hoursAgo).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var json = $$"""
        {
          "schema_version": 2, "generated_at": "{{T(0.5)}}", "refresh_interval_seconds": 3600, "history_bucketed": false,
          "items": [
            { "identifier": "11 S_EnhancementConverter 0", "bucket_key": "11 S_EnhancementConverter 0", "translated_name": "Enhancement Converter",
              "summary": { "raw_identifier": "11 S_EnhancementConverter 0", "sale_listing_count": 10, "bid_listing_count": 5,
                           "quantity_for_sale": "108460", "quantity_bid_for": "174348", "latest_seen_at": "{{T(1)}}" } },
            { "identifier": "12 Crafted_Luck_of_the_Gambler_F 25", "bucket_key": "12 Crafted_Luck_of_the_Gambler_F", "translated_name": "LotG recipe",
              "summary": { "raw_identifier": "12 Crafted_Luck_of_the_Gambler_F 25", "quantity_for_sale": 3, "quantity_bid_for": 1, "latest_seen_at": null } },
            { "identifier": "12 Crafted_Luck_of_the_Gambler_F 50", "bucket_key": "12 Crafted_Luck_of_the_Gambler_F", "translated_name": "LotG recipe",
              "summary": { "raw_identifier": "12 Crafted_Luck_of_the_Gambler_F 50", "quantity_for_sale": 4, "quantity_bid_for": 2, "latest_seen_at": null } }
          ],
          "history": [
            { "raw_identifier": "11 S_EnhancementConverter 0", "item_level": 0, "sale_time": "{{T(2)}}", "price": "50000", "quantity": 1 },
            { "raw_identifier": "11 S_EnhancementConverter 0", "item_level": 0, "sale_time": "{{T(3)}}", "price": 60000, "quantity": 2 },
            { "raw_identifier": "11 S_EnhancementConverter 0", "item_level": 0, "sale_time": "{{T(100)}}", "price": 40000, "quantity": 1 },
            { "raw_identifier": "12 Crafted_Luck_of_the_Gambler_F 50", "item_level": 50, "sale_time": "{{T(5)}}", "price": 2000000, "quantity": 1 }
          ],
          "counts": { "items": 3, "history": 4 }
        }
        """;
        using var ms = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            gz.Write(System.Text.Encoding.UTF8.GetBytes(json));
        var market = VaultMarket.Read(ms.ToArray(), now);
        var snap = market.Snapshot;

        var conv = snap.Get(PriceBook.ConverterBucket); // the app spells it "Enhancementconverter"
        Assert.NotNull(conv);
        Assert.Equal(108460, conv!.QtyForSale);
        Assert.Equal(174348, conv.QtyBidFor);
        Assert.Equal(3, conv.Sales24h);
        Assert.Equal(4, conv.Sales7d);
        Assert.Equal(60000, conv.Median24h);
        Assert.Equal(50000, conv.LatestSalePrice);

        var lotg = snap.Get("12 Crafted_Luck_of_the_Gambler_F");
        Assert.NotNull(lotg);
        Assert.Equal(7, lotg!.QtyForSale);                     // both levels share one bucket
        Assert.Equal(1, lotg.Sales7d);
        Assert.Equal("recipe", lotg.ItemClass);
        var piece = Set("Luck of the Gambler").Pieces[5];
        Assert.Same(lotg, snap.Get(piece.RecipeBucket));
        Assert.Equal(2_000_000, Assert.Single(market.Bars(piece.RecipeBucket, 7, now)).Mean);
        Assert.Same(lotg, snap.Get("12 crafted_luck_of_the_gambler_f 50"));

        var bars = market.Bars(PriceBook.ConverterBucket, 1, now);
        Assert.Equal(2, bars.Count);
        Assert.Equal(3, bars.Sum(b => b.Quantity));
        Assert.Equal(4, market.Bars(PriceBook.ConverterBucket, 7, now).Sum(b => b.Quantity));
    }

    [Fact]
    public void LevelAdvisorFindsTheNarrowCategoryPool()
    {
        var advice = LevelAdvisor.Analyze(Data, Set("Glimpse of the Abyss").Pieces, new CostSettings());
        var best = advice[0];
        Assert.Equal(31, best.FromLevel);                       // from 31 up only Nightmare shares the Fear rare pool
        Assert.Contains(best.BestStarts, s => s.DisplayName == "Nightmare");
        Assert.Equal(1.0, best.HitChance, 3);
        Assert.Equal(2.0, best.BestConverters, 3);
        Assert.All(advice.Skip(1), a => Assert.True(a.BestConverters >= best.BestConverters));
    }

    [Fact]
    public void MedalsPreferReliablePlansAndGradeTheRest()
    {
        var snap = new MarketSnapshot { FetchedUtc = DateTime.UtcNow };
        void P(string bucket, double price) => snap.Quotes[bucket] = new MarketQuote { BucketKey = bucket, Median7d = price, Sales7d = 10 };
        foreach (var p in Data.AllPieces)
        {
            P(p.RecipeBucket, 500_000);
            P(p.EnhancementBucket, 5_000_000);
        }
        P(PriceBook.ConverterBucket, 50_000);
        var prices = new PriceBook(snap, new CostSettings());
        var result = Planner.FindPaths(Data, prices, new PlanRequest { Targets = Set("Luck of the Gambler").Pieces, Mules = MuleChoice.CraftOnly });
        var opts = result.Options;
        var awards = Medals.Assign(opts, PlanMode.Use, 100_000_000, o => (int)Math.Ceiling(o.ExpectedConverters * 2), v => v.ToString("0"));
        Assert.Single(awards, a => a.Medal == Medal.Gold);
        Assert.Equal(Medal.Gold, awards[0].Medal); // all equally easy to buy, so the cheapest wins
        Assert.All(awards.Where(a => a.Medal != Medal.None), a => Assert.False(string.IsNullOrEmpty(a.Reason)));

        // Nothing earns a star when buying the target outright is cheaper.
        var none = Medals.Assign(opts, PlanMode.Use, 1, o => 1, v => "");
        Assert.All(none, a => Assert.Equal(Medal.None, a.Medal));
    }

    [Fact]
    public void FlipBreakpointsAccountForTheFee()
    {
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        // 100 sales: 25 at 1M, 50 at 1.5M, 25 at 2M.
        var bars = new List<PriceBar>
        {
            new(t, 1_000_000, null, null, 25),
            new(t.AddDays(1), 1_500_000, null, null, 50),
            new(t.AddDays(2), 2_000_000, null, null, 25),
        };
        var a = FlipAnalysis.Analyze("X", "5 X", bars, new MarketQuote { QtyForSale = 10 }, 10, 7);
        Assert.Equal(1_000_000, a.P25);
        Assert.Equal(1_500_000, a.Median);
        Assert.Equal(1_500_000, a.P75);
        Assert.Equal(1_500_000 * 0.9 - 1_000_000, a.ProfitEach!.Value, 3);
        Assert.Equal(1_350_000, a.MaxBid!.Value, 3);
        var patient = a.Breakpoints().Single(b => b.Label.StartsWith("Patient"));
        Assert.Equal(1_000_000 / 0.9, patient.BreakEven, 3);
        Assert.Equal(1_100_000 / 0.9, patient.Plus10, 3);
        Assert.True(a.Profitable);
        Assert.Equal(100, a.Sold);

        var flat = FlipAnalysis.Analyze("Y", "5 Y", new List<PriceBar> { new(t, 1_000_000, null, null, 40) }, null, 10, 7);
        Assert.False(flat.Profitable); // no swing: the fee makes it a loss
    }

    [Fact]
    public void FlipValueIsAtLeastSellNow()
    {
        var snap = new MarketSnapshot { FetchedUtc = DateTime.UtcNow };
        foreach (var p in Data.AllPieces)
            snap.Quotes[p.EnhancementBucket] = new MarketQuote { BucketKey = p.EnhancementBucket, Median7d = 1_000_000, Sales7d = 5 };
        var lotgF = Set("Luck of the Gambler").Pieces[5];
        snap.Quotes[lotgF.EnhancementBucket].Median7d = 50_000_000;
        snap.Quotes[PriceBook.ConverterBucket] = new MarketQuote { BucketKey = PriceBook.ConverterBucket, Median7d = 50_000, Sales7d = 100 };

        var prices = new PriceBook(snap, new CostSettings());
        var sol = FlipFinder.Solve(Data, prices, 50);
        for (var i = 0; i < sol.Value.Length; i++) Assert.True(sol.Value[i] >= sol.SellNow[i] - 1e-6);
        // Something sitting in LotG should roll in-set for the jackpot piece.
        var lotgA = sol.Model.StateOf(Set("Luck of the Gambler").Pieces[0])!.Value;
        Assert.Equal(ConversionKind.InSet, sol.BestAction(lotgA)!.Kind);
        Assert.Equal(-1, sol.Policy[sol.Model.StateOf(lotgF)!.Value]);
    }

    [Fact]
    public void DirectAttunedPurchaseBeatsConversionWhenCatalystErasesSavings()
    {
        var snap = new MarketSnapshot();
        var targets = Set("Glimpse of the Abyss").Pieces;
        var start = Set("Nightmare").Pieces[0];
        void Quote(string key, double price) => snap.Quotes[key] = new MarketQuote
            { BucketKey = key, Median7d = price, Sales7d = 10 };
        Quote(start.EnhancementBucket, 100_000);
        Quote(targets[0].EnhancementBucket, 500_000);
        Quote(targets[1].EnhancementBucket, 600_000);
        Quote(targets[0].RecipeBucket, 10_000);
        var prices = new PriceBook(snap, new CostSettings
            { ConverterPriceOverride = 50_000, CatalystPriceOverride = 700_000 });
        PlanResult Plan(bool attune) => Planner.FindPaths(Data, prices,
            new PlanRequest { Targets = targets, Attune = attune, MinLevel = 31, MaxLevel = 31 });

        var plan = Plan(true);
        var best = plan.Options.First();
        Assert.True(best.BuyAttuned);
        Assert.Same(targets[0], best.Start);
        Assert.Equal(0, best.FinishingCost);
        Assert.Equal(500_000, best.TotalCost);
        Assert.Equal(best.TotalCost, plan.BuyTargetDirectly);
        Assert.Equal(700_000, plan.CraftTargetDirectly!.FinishingCost);
        var conversion = plan.Options.Single(o => o.Start == start);
        Assert.False(conversion.BuyAttuned);
        Assert.Equal(900_000, conversion.TotalCost, 4);
        var awards = Medals.Assign(plan.Options, PlanMode.Use, plan.BuyTargetDirectly, _ => 2, v => v.ToString());
        Assert.All(awards, a => Assert.Equal(Medal.None, a.Medal));

        var plain = Plan(false);
        Assert.Same(start, plain.BestBought!.Start);
        Assert.Equal(200_000, plain.BestBought.TotalCost, 4);
        Assert.DoesNotContain(plain.Options, o => o.BuyAttuned);
    }

    [Fact]
    public void ResellAndUseModesAddTheRightAmounts()
    {
        var snap = new MarketSnapshot { FetchedUtc = DateTime.UtcNow };
        void P(string bucket, double price) => snap.Quotes[bucket] = new MarketQuote { BucketKey = bucket, Median7d = price, Median24h = price, Sales7d = 10 };
        foreach (var p in Data.AllPieces) { P(p.RecipeBucket, 500_000); P(p.EnhancementBucket, 5_000_000); }
        foreach (var p in Set("Red Fortune").Pieces) P(p.RecipeBucket, 1_000);
        P(PriceBook.ConverterBucket, 50_000);
        P(PriceBook.CatalystBucket, 700_000);
        P(PriceBook.BoosterBucket, 1_000_000);
        var target = Set("Luck of the Gambler").Pieces;

        var prices = new PriceBook(snap, new CostSettings { AuctionFeePercent = 10 });
        Assert.Throws<ArgumentException>(() => Planner.FindPaths(Data, prices,
            new PlanRequest { Targets = target, Attune = true, Boosters = 2 }));
        var attuned = Planner.FindPaths(Data, prices, new PlanRequest { Targets = target, Attune = true });
        var boosted = Planner.FindPaths(Data, prices, new PlanRequest { Targets = target, Boosters = 2 });
        Assert.Equal(700_000, attuned.Options[0].FinishingCost, 3);
        Assert.Equal(2_000_000, boosted.Options[0].FinishingCost, 3);
        Assert.Equal(7_000_000, boosted.BuyTargetDirectly!.Value);
        Assert.False(boosted.BestBought!.BuyAttuned);

        var resell = Planner.FindPaths(Data, prices, new PlanRequest { Targets = target, Mode = PlanMode.Resell }).Options[0];
        Assert.Equal(0, resell.FinishingCost);
        Assert.Equal(4_500_000, resell.ExpectedSale!.Value, 3);
        Assert.Equal(4_500_000 - resell.TotalCost, resell.Profit!.Value, 3);

        // A fetched window average wins over the summary median.
        prices.SetWindowPrice(PriceBook.ConverterBucket, new WindowPrice(80_000, 12));
        Assert.Equal(80_000, prices.ConverterPrice);
    }

    [Theory]
    [InlineData(OutcomeModel.EachSetEqual)]
    [InlineData(OutcomeModel.EachEnhancementEqual)]
    public void EveryRollPreservesLevelAndGroup(OutcomeModel odds)
    {
        for (int level = 1; level <= 50; level++)
        {
            var m = LevelModel.Build(Data, level, new CostSettings { OutcomeModel = odds }, _ => true);
            Assert.Equal(Data.Sets.Where(s => s.MaxLevel > 1 && level >= s.MinLevel && level <= s.MaxLevel), m.Sets);
            foreach (var st in m.States)
            foreach (var a in m.Actions[st.Id])
            {
                Assert.Equal(1, a.Outcomes.Sum(o => o.P), 9);
                foreach (var o in a.Outcomes)
                {
                    var to = m.States[o.State];
                    Assert.InRange(level, to.Set.MinLevel, to.Set.MaxLevel);
                    if (a.Kind == ConversionKind.InSet)
                    {
                        Assert.Same(st.Set, to.Set);
                        Assert.NotEqual(st.Id, to.Id);
                    }
                    else
                    {
                        Assert.NotSame(st.Set, to.Set);
                        Assert.Contains(a.Group, to.Set.ConversionGroups);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("Nightmare", "Glimpse of the Abyss", 30, 3)]
    [InlineData("Nightmare", "Glimpse of the Abyss", 31, 1)]
    [InlineData("Red Fortune", "Luck of the Gambler", 40, 4)]
    [InlineData("Red Fortune", "Luck of the Gambler", 41, 2)]
    public void CategoryPoolsChangeAtInclusiveBoundaries(string start, string target, int level, int size)
    {
        var sim = new ConversionSimulator(Data, level, Set(target).Pieces, new CostSettings());
        var roll = sim.ChoicesFor(Set(start).Pieces[0]).Single(c => c.Kind == ConversionKind.Category);
        Assert.Equal(size, roll.Pool.Count);
        Assert.Equal(1.0 / size, roll.HitChance, 9);
    }

    [Theory]
    [InlineData("Hecatomb", "Very Rare")]
    [InlineData("Panacea", "PvP")]
    public void SpecialPoolsRemainIsolated(string name, string rarity)
    {
        var m = LevelModel.Build(Data, 50, new CostSettings(), _ => true);
        var actions = m.Actions[m.StateOf(Set(name).Pieces[0])!.Value];
        Assert.DoesNotContain(actions, a => a.Kind == ConversionKind.Category);
        Assert.All(actions.Single(a => a.Kind == ConversionKind.Rarity).Pool, entry => Assert.Equal(rarity, entry.Set.Rarity));
    }

    [Fact]
    public void UnequalSetSizesRespectTheSelectedAssumption()
    {
        var rules = new CostSettings();
        double Chance() => new ConversionSimulator(Data, 30, Set("Freebird").Pieces, rules)
            .ChoicesFor(Set("Soaring").Pieces[0]).Single(c => c.Kind == ConversionKind.Category).HitChance;
        Assert.Equal(0.5, Chance(), 9);
        rules.OutcomeModel = OutcomeModel.EachEnhancementEqual;
        Assert.Equal(3.0 / 7, Chance(), 9);
    }

    [Fact]
    public void NoCategoryRollWhenOnlyOneSetExists()
    {
        var sniper = Set("Exploit Weakness").Pieces;
        var sim = new ConversionSimulator(Data, 15, sniper, new CostSettings());
        Assert.DoesNotContain(sim.ChoicesFor(sniper[0]), a => a.Kind == ConversionKind.Category);
    }

    [Theory]
    [InlineData("Luck of the Gambler", 20, 24)]
    [InlineData("Hecatomb", 10, 49)]
    [InlineData("Achilles' Heel", 21, 50)]
    [InlineData("Freebird", 35, 20)]
    public void InvalidRangeAlsoExcludesDirectPurchase(string name, int lo, int hi)
    {
        var p = Set(name).Pieces[0];
        var snap = new MarketSnapshot();
        snap.Quotes[p.EnhancementBucket] = new MarketQuote { Median7d = 100, Sales7d = 10 };
        var result = Planner.FindPaths(Data, new PriceBook(snap, new CostSettings()),
            new PlanRequest { Targets = new[] { p }, MinLevel = lo, MaxLevel = hi });
        Assert.Empty(result.Options);
        Assert.Null(result.BuyTargetDirectly);
        Assert.Null(result.BuyTargetDirectlyPiece);
    }

    [Fact]
    public void SimulatorAndAdviceRespectBoundaries()
    {
        var rules = new CostSettings();
        var target = Set("Glimpse of the Abyss").Pieces;
        var advice = LevelAdvisor.Analyze(Data, target, rules);
        Assert.InRange(LevelAdvisor.Suggest(advice, 20, 30)!.Value.Level, 20, 30);
        Assert.Equal(31, LevelAdvisor.Suggest(advice, 30, 31)!.Value.Level);
        Assert.Null(LevelAdvisor.Suggest(advice, 1, 19));
        var old = Set("Horror").Pieces[0];
        var sim = new ConversionSimulator(Data, 31, target.Append(old).ToList(), rules);
        Assert.False(sim.IsTarget(old));
        Assert.True(double.IsPositiveInfinity(sim.ExpectedFrom(old)));
        Assert.Throws<InvalidOperationException>(() => sim.Convert(old, ConversionKind.InSet));
        Assert.Throws<InvalidOperationException>(() => sim.Run(1, old));
        Assert.Throws<ArgumentException>(() => new ConversionSimulator(Data, 31, new[] { old }, rules));
        Assert.Null(new PriceBook(null, rules).Craft(old, 31));
    }

    [Fact]
    public void ResalePolicyCanSpendMoreConvertersToEarnMore()
    {
        EnhSet Make(string name, string group) => GameData.CreateSet(name, name, "", new[] { group },
            10, 50, new[] { (name, name) });
        var start = GameData.CreateSet("start", "start", "", new[] { "Rarity: Rare", "Category: Flight" },
            10, 50, new[] { ("start", "start") });
        var cheap = Make("cheap", "Rarity: Rare");
        var valuable = Make("valuable", "Category: Flight");
        var data = new GameData("test", new[] { start, cheap, valuable });
        var snap = new MarketSnapshot();
        foreach (var set in data.Sets)
            snap.Quotes[set.Pieces[0].EnhancementBucket] = new MarketQuote { Median7d = set == valuable ? 1000 : 100, Sales7d = 5 };
        var prices = new PriceBook(snap, new CostSettings { ConverterPriceOverride = 50 });
        PlanOption Plan(PlanMode mode) => Planner.FindPaths(data, prices, new PlanRequest
        {
            Mode = mode, Targets = new[] { cheap.Pieces[0], valuable.Pieces[0] }, MinLevel = 30, MaxLevel = 30
        }).Options.Single(o => o.Start.Set == start);
        Assert.Equal(ConversionKind.Rarity, Plan(PlanMode.Use).FirstAction!.Kind);
        var resale = Plan(PlanMode.Resell);
        Assert.Equal(ConversionKind.Category, resale.FirstAction!.Kind);
        Assert.Equal(2, resale.ExpectedConverters);
        Assert.Equal(700, resale.Profit!.Value, 6);
    }

    [Fact]
    public async Task FinalRankingNeverPromotesAnUnverifiedSummaryPrice()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var starts = Data.AllPieces.Where(p => p.Set.CoversLevel(30) && p.Set.Rarity == "Rare").Take(26).ToArray();
            var at = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
            // Every start is listed, but the last one has no sales in the window.
            var export = new
            {
                schema_version = 2,
                generated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                items = starts.Select(p => new { identifier = p.EnhancementBucket, bucket_key = p.EnhancementBucket, translated_name = p.Name,
                    summary = new { raw_identifier = p.EnhancementBucket, quantity_for_sale = 3, quantity_bid_for = 1 } }),
                history = starts[..^1].Select(p => new { raw_identifier = p.EnhancementBucket, item_level = 30, sale_time = at, price = 500_000, quantity = 5 }),
            };
            File.WriteAllText(Path.Combine(folder.FullName, "vault_auction_market.json.gz"), System.Text.Json.JsonSerializer.Serialize(export));
            using var client = new HttpClient(new Offline());
            var auction = new AuctionClient { Vault = new VaultMarketClient(client, folder.FullName, "test-token") };
            var service = new PlanService(auction);
            var (result, _) = await service.CalculateAsync(Data, new CostSettings(), new PlanRequest
            {
                Targets = Set("Freebird").Pieces, MinLevel = 30, MaxLevel = 30, Mules = MuleChoice.BuyOnly
            });
            Assert.Equal(25, result.Options.Count);
            Assert.All(result.Options, o => Assert.Equal(500_000, o.BuyPrice));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task PricesNeedAVaultToken()
    {
        var service = new PlanService(new AuctionClient());
        await Assert.ThrowsAsync<MissingVaultTokenException>(() => service.CalculateAsync(Data, new CostSettings(), new PlanRequest
        {
            Targets = Set("Freebird").Pieces, MinLevel = 30, MaxLevel = 30
        }));
    }

    [Fact]
    public async Task RanksEveryEligibleStartBeforeLimitingResults()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var targets = Set("Freebird").Pieces;
            var starts = Data.AllPieces.Where(p => p.Set.CoversLevel(30) && p.Set.Rarity == "Rare" && p.Set != targets[0].Set)
                .Take(101).ToArray();
            var now = DateTime.UtcNow;
            var export = new
            {
                schema_version = 2, generated_at = now,
                items = starts.Select(p => new { identifier = p.EnhancementBucket }),
                history = starts.Select((p, i) => new { raw_identifier = p.EnhancementBucket,
                    sale_time = i == 100 ? now.AddHours(-1) : now.AddDays(-2), price = i == 100 ? 900000 : 1000, quantity = 5 })
            };
            File.WriteAllText(Path.Combine(folder.FullName, "vault_auction_market.json.gz"), System.Text.Json.JsonSerializer.Serialize(export));
            using var http = new HttpClient(new Offline());
            var service = new PlanService(new AuctionClient { Vault = new VaultMarketClient(http, folder.FullName, "test") });
            var settings = new CostSettings { ConverterPriceOverride = 1, PriceWindow = PriceWindow.Today };
            var (result, _) = await service.CalculateAsync(Data, settings, new PlanRequest
            {
                Targets = targets, MinLevel = 30, MaxLevel = 30, Mules = MuleChoice.BuyOnly, MaxResults = 100
            });
            Assert.Equal(starts[100], Assert.Single(result.Options).Start);
            var prices = await service.PricesAsync(settings, starts.Select(p => p.EnhancementBucket));
            Assert.Null(prices.EnhancementPrice(starts[0]));
            Assert.Equal(900000, prices.EnhancementPrice(starts[100]));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void FlipUsesIndividualSalesWithinOneBar()
    {
        var now = DateTime.UtcNow;
        var market = VaultMarket.From(new VaultMarket.ExportDto
        {
            History = new[] { 100000, 1000000 }.Select(price => new VaultMarket.HistoryDto
                { RawIdentifier = "12 Example", SaleTime = now.AddMinutes(-5), Price = price, Quantity = 2 }).ToList()
        }, now);
        var bars = market.Bars("12 Crafted_Example", 1, now);
        Assert.Equal(550000, Assert.Single(bars).Mean);
        var flip = FlipAnalysis.Analyze("Example", "12 Example", bars, null, 10, 1, market.Transactions("12 Example", 1, now));
        Assert.Equal(100000, flip.BidAt);
        Assert.Equal(1000000, flip.ListAt);
    }

    [Fact]
    public void SimulatedOutcomesRespectTheBudgetAndLevelPool()
    {
        var targets = Set("Glimpse of the Abyss").Pieces;
        var start = Set("Nightmare").Pieces[0];
        var sim = new ConversionSimulator(Data, 35, targets, new CostSettings());
        Assert.Equal(1, sim.ChanceWithin(targets[0], 0));
        Assert.Equal(0, sim.ChanceWithin(start, 1));
        Assert.Equal(1, sim.ChanceWithin(start, 2), 8);
        Assert.Empty(sim.Run(1, start, maxConverters: 1).Steps);
        Assert.DoesNotContain(start, sim.PossibleResults(start, ConversionKind.InSet));
        Assert.Equal(targets.ToArray(), sim.PossibleResults(start, ConversionKind.Category).ToArray());
        var single = new ConversionSimulator(Data, 35, new[] { targets[0] }, new CostSettings());
        Assert.Equal(1.0 / (targets.Count - 1), single.ChanceWithin(targets[1], 3), 8);
    }

    [Fact]
    public void PriceSourcesDistinguishOverridesAndFallbacks()
    {
        var book = new PriceBook(null, new CostSettings { ConverterPriceOverride = 0 });
        Assert.Equal("Settings override", book.PriceSource(PriceBook.ConverterBucket));
        Assert.Equal("fallback estimate", book.PriceSource(PriceBook.CatalystBucket));
        Assert.Equal(0, book.ConverterPrice);
    }

    [Fact]
    public void ProfitUsesEachActualTargetAndExcludesTies()
    {
        var targets = Set("Freebird").Pieces;
        var runs = targets.Take(2).Select((p, i) => new SimRun(i, p, Array.Empty<SimStep>(), true)).ToArray();
        var proceeds = new Dictionary<Piece, double?> { [targets[0]] = 200000, [targets[1]] = 300000 };
        var costs = new SimCosts(100000, 0, 200000, null, proceeds, 100000);
        var stats = SimulatorReport.Stats(runs, costs);
        Assert.Equal(0, stats.BeatOutrightShare);
        Assert.Equal(0.5, stats.ProfitableShare);
        Assert.Null(costs.UseBreakEven);
        Assert.Equal(50000, costs.RestartSavings(150000, 100000, 1, 2));
        proceeds[targets[1]] = null;
        Assert.True(double.IsNaN(SimulatorReport.Stats(runs, costs).ProfitableShare));
    }

    private sealed class FakeVault(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public async Task ValidatesBeforeReplacingAndReusesServerValidator()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(folder.FullName, "vault_auction_market.json.gz");
            File.WriteAllText(file, "broken");
            var now = DateTime.UtcNow;
            var stamp = DateTimeOffset.FromUnixTimeSeconds(1700000000);
            var valid = System.Text.Json.JsonSerializer.Serialize(new
            {
                schema_version = 2, generated_at = now, items = new[] { new { identifier = "item" } },
                history = new[] { new { raw_identifier = "item", price = 10, sale_time = now } }
            });
            int requests = 0;
            using var client = new HttpClient(new FakeVault(request =>
            {
                requests++;
                if (requests == 1)
                {
                    Assert.Null(request.Headers.IfModifiedSince);
                    var response = new HttpResponseMessage { Content = new StringContent(valid) };
                    response.Content.Headers.LastModified = stamp;
                    return response;
                }
                Assert.Equal(stamp, request.Headers.IfModifiedSince);
                return requests switch
                {
                    2 => new HttpResponseMessage(System.Net.HttpStatusCode.NotModified),
                    3 => new HttpResponseMessage { Content = new StringContent("{}") },
                    4 => throw new TaskCanceledException("timeout"),
                    _ => new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
                };
            }));
            var vault = new VaultMarketClient(client, folder.FullName, "test");
            await Task.WhenAll(vault.LoadAsync(), new VaultMarketClient(client, folder.FullName, "test").LoadAsync());
            Assert.Equal(1, requests);
            for (int i = 2; i <= 4; i++)
            {
                File.SetLastWriteTimeUtc(file, now.AddHours(-i));
                Assert.Equal(10, (await vault.LoadAsync()).Get("item")!.LatestSalePrice);
                Assert.Equal(valid, File.ReadAllText(file));
                Assert.Empty(folder.GetFiles("*.part"));
            }
            await Assert.ThrowsAsync<VaultTokenException>(() => vault.LoadAsync());
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vault.LoadAsync(ct: cts.Token));
        }
        finally { folder.Delete(true); }
    }

    /// <summary>The cached export is fresh, so nothing should go out on the network.</summary>
    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("No network in tests: " + request.RequestUri);
    }

    [Fact]
    public void FeeInterpolation()
    {
        var pts = new List<FeePoint> { new() { Level = 10, Fee = 100 }, new() { Level = 20, Fee = 200 } };
        Assert.Equal(100, CostSettings.InterpolateFee(pts, 5));
        Assert.Equal(150, CostSettings.InterpolateFee(pts, 15));
        Assert.Equal(200, CostSettings.InterpolateFee(pts, 50));
    }
}

public class HttpBodyTests
{
    [Fact]
    public void GzipBodyIsUnpacked()
    {
        var json = System.Text.Encoding.UTF8.GetBytes("{\"revision\":\"x\"}");
        using var ms = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true)) gz.Write(json);
        Assert.Equal(json, CohConverter.Core.Data.HttpBody.Decode(ms.ToArray()));
        Assert.Equal(json, CohConverter.Core.Data.HttpBody.Decode(json));
    }
}

public class IconTests
{
    /// <summary>Runs only when COH_INSTALL points at a Homecoming install (game files are never part of the repo).</summary>
    [Fact]
    public void ReadsIconsFromInstallWhenAvailable()
    {
        var root = Environment.GetEnvironmentVariable("COH_INSTALL");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        var lib = CohConverter.Core.Icons.IconLibrary.Load(root);
        Assert.True(lib.IconCount > 0);
        var img = lib.Get("e_icon_artillery.png");
        Assert.NotNull(img);
        Assert.Equal(46, img!.Width);
        Assert.Equal(46 * 46 * 4, img.Pixels.Length);
        Assert.Contains(img.Pixels.Where((_, i) => i % 4 == 3), a => a > 200);
    }

    /// <summary>Exact recipe data, also only when COH_INSTALL is set.</summary>
    [Fact]
    public void ReadsRecipesFromInstallWhenAvailable()
    {
        var root = Environment.GetEnvironmentVariable("COH_INSTALL");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        var lib = CohConverter.Core.GameFiles.RecipeLibrary.Load(root);
        Assert.NotNull(lib);
        var lotg = lib!.Get("Boosts.Crafted_Luck_of_the_Gambler_A.Crafted_Luck_of_the_Gambler_A", 50)!;
        Assert.Equal(490_400, lotg.CraftFee);
        Assert.Equal(new[] { "Demonic Threat Report", "Temporal Analyzer", "Destiny", "Prophecy" }, lotg.Salvage.Select(x => x.DisplayName));
        Assert.Equal(new[] { 1, 1, 2, 3 }, lotg.Salvage.Select(x => (int)x.Tier));
        var l25 = lib.Get("Boosts.Crafted_Luck_of_the_Gambler_A.Crafted_Luck_of_the_Gambler_A", 25)!;
        Assert.Equal(37_400, l25.CraftFee);
        Assert.Contains(l25.Salvage, x => x.DisplayName == "Alchemical Silver" && x.Tier == CohConverter.Core.GameFiles.SalvageTier.Common);
        Assert.NotNull(lib.Get("Boosts.Crafted_Hecatomb_A.Crafted_Hecatomb_A", 50));
    }
}
