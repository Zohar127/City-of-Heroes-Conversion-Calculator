using System;
using System.Collections.Generic;
using System.Linq;
using CohConverter.App.Services;
using CohConverter.Core.Engine;

namespace CohConverter.App.ViewModels;

/// <summary>One numbered instruction in the step-by-step guide.</summary>
public sealed record GuideStep(int Number, string Title, string Body, string? Tip = null)
{
    public bool HasTip => !string.IsNullOrEmpty(Tip);
}

public sealed record GlossaryEntry(string Term, string Meaning);

/// <summary>Plain-language instructions for a chosen plan, written for someone who hasn't done this before.</summary>
public static class Guide
{
    public static IReadOnlyList<GuideStep> Build(PlanOption o, CraftBreakdown? craft, PriceBook prices, PlanRequest req, SimulationSummary sim)
    {
        var steps = new List<GuideStep>();
        var n = 1;
        var targets = req.Targets.ToHashSet();
        var isRecipe = o.Source == MuleSource.Recipe;
        var alreadyTarget = targets.Contains(o.Start);

        // 1. Buy the starting item.
        var liquidity = o.BuySales7d >= 10
            ? $"It sells often ({o.BuySales7d} in the last 7 days), so a bid near that price should fill quickly."
            : $"It trades slowly ({o.BuySales7d} sold in the last 7 days, {o.BuyQtyForSale} listed). Your bid may take a while to fill; if you're in a hurry, pick a row with more sales.";
        if (isRecipe)
        {
            steps.Add(new GuideStep(n++, $"Buy the recipe: {o.Start.Name}",
                $"At the Auction House, search for the {o.Start.Name} recipe and bid on the level {o.Level} version. Recent price: about {Format.Inf(o.BuyPrice)}. {liquidity}",
                "On the auction house you pay what you bid, even if someone listed it for less. Start near the recent price instead of bidding high."));

            if (craft is not null)
            {
                var list = string.Join("\n", craft.Salvage.Select(s => $"•  {s.Count} × {s.Name}  ({s.Tier}, about {Format.Inf(s.EachPrice)} each)"));
                steps.Add(new GuideStep(n++, "Buy the salvage",
                    (craft.Exact
                        ? $"The level {o.Level} recipe needs:\n{list}\n\nSearch each one by name and bid on it. All salvage of one rarity shares one market, so every Common piece costs about the same, and so on. Total about {Format.Inf(craft.SalvageTotal)}."
                        : $"This is an estimate by rarity:\n{list}\n\nSet your Homecoming folder in Settings to see the exact pieces this recipe needs. The recipe itself also lists them in game."),
                    "Check your salvage storage first: you may already have some of these."));

                steps.Add(new GuideStep(n++, "Craft it",
                    $"Take the recipe and salvage to an Invention Worktable and craft it. The table charges {Format.Inf(craft.Fee)}{(craft.Exact ? "" : " (estimate)")}. You'll get {o.Start.Name} at level {o.Level}.",
                    alreadyTarget ? null : "Don't slot it or attune it yet. Converting keeps its level, and that level decides which sets can come out."));
            }
        }
        else if (o.BuyAttuned)
        {
            steps.Add(new GuideStep(n++, $"Buy {o.Start.Name} attuned",
                $"Select the attuned version at the Auction House and bid about {Format.Inf(o.BuyPrice)}. {liquidity}",
                "Homecoming pools attuned and leveled versions. No converters or catalyst are needed."));
        }
        else
        {
            steps.Add(new GuideStep(n++, $"Buy the enhancement: {o.Start.Name}",
                $"At the Auction House, search for {o.Start.Name} and bid on level {o.Level}, not attuned. Recent price: about {Format.Inf(o.BuyPrice)}. {liquidity}",
                "Unattuned matters: converting an attuned enhancement gives attuned results from different pools, and this plan assumes level " + o.Level + "."));
        }

        if (!alreadyTarget && o.FirstAction is { } first)
        {
            // 2. Converters.
            var need = (int)Math.Ceiling(o.ExpectedConverters);
            steps.Add(new GuideStep(n++, $"Get about {need} Enhancement Converters",
                $"On average this takes {Format.Num(o.ExpectedConverters)} converters ({Format.Inf(o.ConverterCost)} at {Format.Inf(o.ConverterPrice)} each). Luck varies: half of runs need {sim.Median} or fewer, but 1 in 10 needs more than {sim.P90}.",
                "Besides the auction house, Reward Merit vendors sell converters (3 per merit), which can be cheaper if you have merits spare."));

            // 3. First conversion, with the odds.
            var hit = first.Outcomes.Where(x => o.Solution.Model.States[x.State].Piece is { } p && targets.Contains(p)).Sum(x => x.P);
            var poolSets = first.Pool.Count;
            var odds = hit > 0
                ? $"At level {o.Level} this can turn into {poolSets} different set{(poolSets == 1 ? "" : "s")}, so each try has about a {Format.Pct(hit)} chance of giving you what you want straight away."
                : $"At level {o.Level} this can turn into {poolSets} set{(poolSets == 1 ? "" : "s")}. It can't reach your target in one go, but it moves you closer.";
            steps.Add(new GuideStep(n++, $"Convert: {ConversionCosts.Label(first.Kind)}",
                $"Open your Enhancement tray, choose Convert on {o.Start.Name}, and pick \"{ConversionCosts.Label(first.Kind)[..ConversionCosts.Label(first.Kind).IndexOf(" (", StringComparison.Ordinal)]}\". It uses {first.Cost} converter{(first.Cost == 1 ? "" : "s")} and gives a random result. {odds}",
                WhyThisLevel(o)));

            // 4. Keep going.
            steps.Add(new GuideStep(n++, "Repeat until you have your target",
                "After each conversion, find what you're now holding in the \"Conversion table\" tab and do what it says. Stop as soon as you get a piece you ticked as a target.",
                "If you run out of converters partway, the enhancement keeps its level, so you can buy more and carry on later."));
        }

        // 5. Finish.
        if (req.Mode == PlanMode.Resell)
        {
            var sale = o.ExpectedSale is { } s ? Format.Inf(s) : "unknown";
            steps.Add(new GuideStep(n++, "Sell it",
                $"List it on the Auction House. After the {prices.Settings.AuctionFeePercent:0.#}% fee you should get about {sale}, for an expected profit of {Format.Inf(o.Profit)}. Homecoming pools every level and attuned and unattuned together, so your level {o.Level} piece sells like any other.",
                o.Profit is < 0
                    ? "This plan loses money on average. It's only worth it if you want the enhancement anyway."
                    : "A listing a little under recent sales tends to sell faster. Profit is an average: a run of bad luck can wipe it out."));
        }
        else
        {
            var finish = new List<string> { "Slot it." };
            if (req.Attune && !o.BuyAttuned) finish.Add($"Use an Enhancement Catalyst on it first to make it attuned (about {Format.Inf(prices.CatalystPrice)}). Attuned enhancements scale with your level, so they keep working when you exemplar down.");
            if (req.Boosters > 0) finish.Add($"Apply {req.Boosters} Enhancement Booster{(req.Boosters == 1 ? "" : "s")} (about {Format.Inf(prices.BoosterPrice)} each). Each one raises its strength like a higher level, up to +5.");
            steps.Add(new GuideStep(n++, "Finish and slot it", string.Join(" ", finish)));
        }

        return steps;
    }

    private static string WhyThisLevel(PlanOption o)
    {
        return $"Why level {o.Level}? An enhancement keeps its level when you convert it, and only sets that exist at that level can come out. "
               + "The calculator tried every level and this one gave the best mix of price and odds.";
    }

    public static IReadOnlyList<GlossaryEntry> Glossary { get; } = new List<GlossaryEntry>
    {
        new("The idea in one line",
            "Valuable enhancements are expensive, but cheap enhancements from similar sets can be turned into them with Enhancement Converters. This tool finds the cheapest thing to buy and the cheapest way to convert it."),
        new("Starting IO",
            "The cheap recipe or enhancement you buy only to convert into the one you want. You never slot it. Some players call it a mule."),
        new("Enhancement Converter",
            "A salvage item used up when you convert a set enhancement. Sold on the auction house and by Reward Merit vendors."),
        new("Convert within Rarity (1 converter)",
            "Turns it into a random piece from another set of the same rarity (for example any Rare set) that exists at its level."),
        new("Convert within Category (2 converters)",
            "Turns it into a random piece from another set of the same type, such as Defense or Healing, at its level. The option requires another eligible set in that conversion group."),
        new("Convert within Set (3 converters)",
            "Turns it into a random different piece of the same set. Useful once you have the right set but the wrong piece."),
        new("Why the level matters",
            "Converting keeps the level, and each set only exists across a level range. At some levels far fewer sets qualify, so your target is more likely to come up. The calculator checks every level for you."),
        new("Crafting",
            "A recipe plus its salvage plus a fee at an Invention Worktable makes the enhancement. The fee and salvage depend on the recipe's level."),
        new("Salvage",
            "Crafting materials. The auction house groups them by rarity (Common, Uncommon, Rare), so every piece of one rarity costs about the same. You still bid on the specific piece you need."),
        new("Attuned",
            "An attuned enhancement scales with your level instead of having a fixed level. An Enhancement Catalyst attunes a set enhancement. Buy the target attuned directly, or convert a leveled IO and attune it afterward."),
        new("Enhancement Booster",
            "Raises an enhancement's strength like extra levels, up to +5. Attuned enhancements cannot be boosted."),
        new("Bidding",
            "On the auction house you bid what you're willing to pay and you pay your bid, even if a seller listed lower. Bid near the recent price and be patient."),
        new("Sold / 7d and listed",
            "How many sold in the last week and how many are for sale now. Low numbers mean you may wait a long time for a bid to fill, and the price is less reliable."),
        new("Expected converters",
            "The average over many tries. Conversions are random, so a single run can need more. The detail panel shows how bad an unlucky run can get."),
        new("Stars",
            "Gold marks the best option once bad luck and how easy the starting IO is to buy are counted, not just the cheapest average. Silver options are within about 10% of it; bronze ones work but cost up to about 30% more or depend on a slow market. Hover over a star for the reason, and use Show to hide the rest."),
        new("Flipping",
            "Buying something on the auction house and relisting it for more. It only pays when the usual gap between cheap and dear sales is bigger than the auction fee, which comes out of your sale. Pick \"I'll flip it\" to see the numbers."),
        new("Prices from",
            "Which stretch of sales history the prices are averaged over. Today reacts to the market fastest; This month or This year smooths out spikes."),
    };
}
