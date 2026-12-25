# Enhancement Converter Calculator for City of Heroes: Homecoming

Choose the Invention Origin (IO) enhancement you want. The calculator compares buying it outright, crafting it directly, and converting a cheaper starting IO. It shows which level to buy or craft, what to do after each roll, and how much influence you can expect to spend.

## Get started

On Windows, run the self-contained `EnhancementConverterCalc.exe`. It includes the .NET runtime. To build it yourself, see [Build it yourself (beginner guide)](#build-it-yourself-beginner-guide).

1. Open **Settings** and save your Vault API token. Live prices need one; see [Get your Vault API token](#get-your-vault-api-token).
2. In Settings, check the Homecoming folder. If the app finds your game files, it can show set icons and use exact recipe ingredients and crafting fees. You can also run it with estimates.
3. Search for a set or piece. **Any checked piece counts as success.** To get a specific proc or unique, check only that piece.
4. Choose a goal. For **Use it** or **Resell it**, set the level range and choose whether to craft the starting IO, buy it finished, or compare both.
5. Pick a price window and press **Calculate**. Select a row to see its cost breakdown and conversion instructions.

With **Use it → Attune**, buy the target **attuned** if you purchase it directly. Homecoming pools attuned and leveled versions at the same price, so this route needs no catalyst. For a conversion route, buy the **unattuned starting IO at the recommended level**. The calculator includes one catalyst after crafting or converting. Sets available exclusively as attuned enhancements are outside the planner's scope.

## Get your Vault API token

The app reads auction prices from Homecoming's CityVault website, using a free API token that you make for yourself. A token is like a password that only allows reading auction data. It takes about two minutes, and you only do it once.

1. Open [Vault Settings](https://hcvault.cityofheroes.dev/settings) in your browser and sign in with your Homecoming forum account. This is the same account you use for the Homecoming forums, not your in-game character.
2. Scroll down to **Developer** and press **API Tokens**.
3. Under **Name**, type something you'll recognize, such as `Converter Calculator`.
4. Under **Scopes**, tick only **Read auction data** (`auction.read`). Untick everything else, because the app needs nothing more.
5. Leave **Rate limit** at 60 per minute. **Expires** is optional. If you set a date, you'll need to make a new token after it.
6. Press **Create token**. **Copy the token straight away**, because the Vault shows it only once. If you lose it, delete it and make a new one.
7. In the app, open **Settings**. Under **Vault API token**, paste the token into the box and press **Save token**. The app checks the token with the Vault before saving it.
8. Press **Test token**. It should say how many IO recipes and enhancements the Vault has prices for.

The same steps, with links, are shown at the top of the app's Settings drawer.

**If something goes wrong**
- *"The Vault didn't accept this token"*: you probably copied only part of it, or it expired or was deleted. Make a new one.
- *"Missing the Read auction data permission"*: make a new token with that box ticked.
- *"Rate limit was hit"*: wait a minute and try again.

**Keeping it safe.** On Windows the app encrypts your token for your Windows account. Other platforms keep it in memory until you close the app. Older unencrypted tokens are discarded on startup. Enter a new token if needed. The app sends it only to the Vault. Don't share it or post it in screenshots. To stop using it, press **Remove token** and revoke it on the Vault's API Tokens page.

## Choose a goal

| Goal | What the calculator does |
| --- | --- |
| **Use it** | Ranks plans by expected total cost. You can add a catalyst or up to five boosters. Selecting **Attune** clears and disables boosters. |
| **Resell it** | Chooses conversions to maximize expected proceeds after auction fees and converter costs. The profit shown also deducts the starting IO cost. The default auction fee is 10%. |
| **Flip it** | Compares buying and relisting the same recipe or finished enhancement. Shows sales history, suggested bids, and break-even prices after fees. |
| **Simulate** | Lets you try conversions manually or run many attempts from the same starting IO. Press **Start** to load prices. |

## Why one level can change the recommendation

Suppose you want **any Glimpse of the Abyss** piece and start with **Nightmare**. A category conversion costs two converters. Under the default equal-set assumption, the first roll looks like this.

| Starting level | Eligible results in the Fear category | Chance of Glimpse of the Abyss |
| --- | --- | ---: |
| 30 | Horror, Unspeakable Terror, Glimpse of the Abyss | 1 in 3 |
| 31–50 | Glimpse of the Abyss | 100% |

Horror and Unspeakable Terror end at level 30. At level 31 the roll guarantees the **set**. If you want one particular piece out of six, the first roll still has only a **1 in 6** chance of finishing the job.

**Best craft levels** compares expected converter use from other sets before looking up prices. A level button changes your requested range. Press **Calculate** to include recipe prices, salvage, crafting fees, and finished IO prices. A route that uses more converters can still cost less overall.

## Conversion rules and odds

An unattuned IO keeps its level through every roll. The solver builds a separate pool at each level, including both endpoints of each set's range. Every intermediate result must exist at that level and belong to the relevant conversion group.

| Conversion | Converters | Eligible result |
| --- | ---: | --- |
| Within Rarity | 1 | Another set in the same rarity group |
| Within Category | 2 | Another set in the same category group, which may change rarity |
| Within Set | 3 | A different piece of the current set |

A conversion is unavailable when there are no eligible results. The solver uses policy iteration to choose the next move for each possible outcome. Conversion stops at the first checked piece.

### Which odds are active?

Open **Settings → Assumed odds**. New settings default to **Every eligible set equally likely** (`EachSetEqual`). **Upgrading preserves your saved choice.** To switch an existing installation, select that option, press **Save**, and recalculate.

- **Every eligible set equally likely** gives each eligible set the same chance, then selects a piece uniformly within that set.
- **Every eligible enhancement equally likely** gives each piece the same chance. A six-piece set is then twice as likely as a three-piece set.

The exact server weighting remains unconfirmed. A [player study of rarity conversions](https://forums.homecomingservers.com/topic/23630-a-case-study-in-probability-conversion-by-rarity/) informed the default. The simulator uses the same assumption as the planner, so agreement between them cannot establish the server's actual odds.

## Read the results

- **Starting cost** is the finished IO price or the recipe price plus crafting fee and salvage. A row labeled **Target** needs zero conversions.
- **Expected converters** is a long-run average. Multiply it by the converter price to get the expected conversion cost. The one-in-ten estimate shows how expensive an unlucky run can get.
- **Stars** factor in the cost of an unlucky run and how often the starting item sells. Gold can therefore go to a different row than the cheapest or most profitable one. Select **All options** to see unstarred results.

## Follow a conversion in game

Choose **Simulate this** on a result to carry over the starting IO, level, and any requested finishing costs. You can also enter **Simulate** directly, choose the level and starting IO, then select **Already owned**. Enter what you paid or leave it at zero to count only new spending. **Craft recipe** and **Buy finished** require a sale in the selected price window.

- **Record roll** lets you type the resulting IO and choose the conversion you actually used. Only outcomes allowed for the current IO and level appear. The log updates your spending and the star moves to the recommended next action. The calculator never interacts with the game.
- **Converter budget** shows the probability of finishing with up to 500 more converters under the selected odds model. It assumes you follow the starred moves that minimize average converter use. Change the budget to see how much the chance improves.
- When prices are available, the simulator compares continuing with selling the intermediate IO after fees and restarting once. It uses the original starting cost, or the current replacement price for an owned IO. This assumes you can buy and sell at the estimated prices.

The conversion buttons simulate random outcomes. **Reset** returns to the starting IO. Automatic runs follow the lowest expected converter strategy and stop at 5,000 converters. You can copy or save the paths. The direct purchase comparison uses the cheapest priced acceptable IO. Resale uses the IO each run actually finished with. If a completed outcome lacks a price, the overall profit share is unavailable. Ties count as break-even.

## Prices and missing results

**Prices need your own [Vault token](#get-your-vault-api-token).** Calculate, Flip, and Simulate open Settings if it's missing. Best craft levels work offline once you have the set data. The app has no shared key.

Auction prices, listing counts, and sales history come from [CityVault](https://hcvault.cityofheroes.dev/api/v1/docs). The app checks the hourly market export (`GET /auction/export`) on demand and reuses a validated copy for an hour. It uses the server's Last-Modified timestamp when available. A failed download or invalid export leaves the previous valid copy available. Authentication failures require attention in Settings.

The status bar shows the export time in UTC and marks exports older than two hours **STALE**. Each priced/matched pair shows how many IOs have sales in the chosen window and how many have a matching market. A matched market can have no recent sales.

The planner prices all eligible offers before limiting displayed results to the top 100 by default. It uses quantity-weighted sales averages over the last 24 hours, 7 days, 30 days, or 365 days. Converter, salvage, catalyst, and booster prices can use overrides or fallback estimates. **Flip it** uses individual sales weighted by quantity for bid and listing percentiles. The chart still groups sales by hour or day.

If a plan is missing, check these in order.

1. **Levels.** The requested range, the limits in Settings, and the target's range must overlap. The starting IO must exist at the same level.
2. **Sales.** Starting items need a sale in the selected window and must meet the minimum seven-day sales filter. Try a longer window or lower the filter. Resale also needs a price for every possible selected target.
3. **Recipes.** With a loaded recipe library, a missing recipe at that level excludes the crafting option. Try buying a finished IO instead.

## Game data and settings

[City of Data](https://hcvault.cityofheroes.dev/cod) on the Homecoming Vault supplies level ranges, pieces, and conversion groups from the live server. No token is needed for this part. The first start downloads the Vault's export (about 18 MB) and keeps only the set definitions. Later starts ask whether it changed and download it again only if it did. If the Vault can't be reached, the app uses the saved copy. Settings and caches are stored under `%LOCALAPPDATA%\CohConverterCalc` on Windows.

The app ships with no game art or game data. In Settings, point it at your Homecoming install (for example `C:\Games\Homecoming`).
It indexes the `.pigg` archives under `assets` (newest first: `live`, then others, then `issue24`; `beta` is skipped),
decodes the enhancement icons on demand, and keeps them in memory only. Nothing is extracted to disk.

From the same folder it reads `bin/baserecipes.bin` and `bin/salvage.bin` inside `assets/live/bin.pigg`, in memory only,
to get each set recipe's exact named salvage and crafting fee per level. Each salvage piece is priced at its rarity's AH
price (the AH pools salvage by rarity). Without a recipe library, the craft cost table in Settings supplies estimates.

Choose Classic, Hero, Villain, or Praetorian in the header to save a color theme.

## Build it yourself (beginner guide)

These steps assume you have never used Visual Studio or Git. They take about 30 minutes, mostly waiting for downloads. Everything here is free.

### 1. Install Visual Studio Community

1. Go to [visualstudio.microsoft.com](https://visualstudio.microsoft.com/) and download **Visual Studio Community 2026**. Older versions such as 2022 can't build .NET 10 projects.
2. Run the installer. When it asks which **workloads** to install, tick **.NET desktop development**. That one box installs everything this project needs, including the .NET 10 SDK.
3. Press **Install** and wait. Restart Windows if the installer asks you to.
4. Open Visual Studio. Sign in with a Microsoft account if prompted, or choose **Skip this for now**.

### 2. Get the code (clone)

"Cloning" means downloading a copy of the project from GitHub. Visual Studio can do it for you.

1. On the Visual Studio start window, choose **Clone a repository**.
2. In **Repository location**, paste `https://github.com/Zohar127/City-of-Heroes-Conversion-Calculator`.
3. In **Path**, pick a folder, such as `C:\Source\City-of-Heroes-Conversion-Calculator`, then press **Clone**.
4. If Visual Studio says Git isn't installed, accept its offer to install it, then try again.
5. The repository is public, so you don't need a GitHub account or an invitation to clone it. If Visual Studio offers a GitHub sign-in, you can skip it.

Visual Studio then opens the project. If it shows a folder view instead, double-click `CohConverter.slnx` in **Solution Explorer**. Solution Explorer is the panel on the right; if it's hidden, open it from **View → Solution Explorer**.

### 3. Run it

1. In Solution Explorer, right-click **CohConverter.App** and choose **Set as Startup Project**.
2. Press the green **▶ CohConverter.App** button in the toolbar, or press **F5**.

The first build downloads some packages, so it can take a few minutes. After that, the app window opens. Before your first calculation, save a Vault token in Settings ([how](#get-your-vault-api-token)). Close the window to stop the app.

If you see an error such as "The current .NET SDK does not support targeting .NET 10.0", reopen the **Visual Studio Installer**, press **Update**, and check that **.NET desktop development** is ticked.

### 4. Make your own .exe

The ▶ button runs a debug build from inside Visual Studio. To get a single `.exe` you can copy anywhere or give to a friend:

1. In Visual Studio, open **View → Terminal**. A command window appears at the bottom.
2. Paste this command and press Enter:

   ```powershell
   dotnet publish src/CohConverter.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
   ```

3. When it finishes, open the new `publish` folder inside the project folder. `EnhancementConverterCalc.exe` is the whole app. It includes the .NET runtime, so the person running it doesn't need to install anything.

Share the `.exe` from the `publish` folder, not one from a `Debug` folder. Release builds leave out debug symbols, so they don't contain the path of the folder you built them in, which often includes your Windows account name. Debug builds do contain it.

### 5. Get the latest changes later

Open the project in Visual Studio, then choose **Git → Pull**. Run it or publish again to use the new version.

### Optional: run the tests

Open **Test → Test Explorer** and press **Run All Tests**. Every test should show a green tick.

## Development

If you prefer the command line, install the .NET 10 SDK and run these commands from the repository root.

```sh
dotnet run --project src/CohConverter.App
dotnet test tests/CohConverter.Tests
```

- `src/CohConverter.Core` contains the data clients, game archive readers, solver, and simulator.
- `src/CohConverter.App` contains the Avalonia desktop UI.
- `tests/CohConverter.Tests` contains the test fixture and regression tests. Set `COH_INSTALL` to your Homecoming installation directory to exercise the icon and recipe archive tests. Those two tests return early when the directory is unavailable.
