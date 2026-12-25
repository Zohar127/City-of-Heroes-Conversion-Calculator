using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CohConverter.App.Services;
using CohConverter.Core.Data;
using CohConverter.Core.Engine;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CohConverter.App.ViewModels;

/// <summary>A piece offered in the start picker.</summary>
public sealed class StartPick
{
    public StartPick(Piece p) => Piece = p;
    public Piece Piece { get; }
    public override string ToString() => Piece.Name;
}

public sealed record ObservedRoll(ConversionKind Kind, Piece Piece)
{
    public override string ToString() => $"{Kind} · {Piece.Name}";
}

/// <summary>One conversion button: what it costs, how often it hits, and whether it's the best move.</summary>
public sealed class SimChoiceRow
{
    public SimChoiceRow(SimChoice c, bool enabled)
    {
        Choice = c;
        Title = ConversionCosts.Label(c.Kind).Replace("Convert within ", "Within ");
        Odds = c.HitChance >= 0.995 ? "Always hits a target"
            : c.HitChance > 0 ? $"Hits a target {Format.Pct(c.HitChance)}"
            : "No direct hit";
        Finish = double.IsInfinity(c.ExpectedToFinish) ? "Never reaches a target from here"
            : $"~{Format.Num(c.ExpectedToFinish)} converters to finish";
        IsBest = c.IsBest;
        IsEnabled = enabled;
        var pool = c.Pool.OrderByDescending(p => p.Weight).ToList();
        PoolTip = c.Kind == ConversionKind.InSet
            ? "Gives another piece of the same set, never the one you hold."
            : $"Can give {pool.Count} sets:\n" + string.Join("\n", pool.Take(25).Select(p => $"{p.Set.DisplayName}  {Format.Pct(p.Weight)}"))
              + (pool.Count > 25 ? $"\n… and {pool.Count - 25} more" : "");
    }

    public SimChoice Choice { get; }
    public string Title { get; }
    public string Odds { get; }
    public string Finish { get; }
    public bool IsBest { get; }
    public bool IsEnabled { get; }
    public string PoolTip { get; }
}

/// <summary>One line of the manual conversion log.</summary>
public sealed class SimLogRow
{
    public SimLogRow(SimStep s, string total, string? flag)
    {
        Number = s.Number.ToString();
        Action = ConversionCosts.Label(s.Kind).Replace("Convert within ", "Within ");
        From = s.From.Name;
        To = s.To.Name;
        ToRarity = s.To.Set.Rarity;
        Hit = s.Hit;
        Used = $"{s.ConvertersSoFar}";
        Total = total;
        Flag = flag ?? "";
        HasFlag = flag is not null;
    }

    public string Number { get; }
    public string Action { get; }
    public string From { get; }
    public string To { get; }
    public string ToRarity { get; }
    public bool Hit { get; }
    public string Used { get; }
    public string Total { get; }
    public string Flag { get; }
    public bool HasFlag { get; }
}

/// <summary>One automatic run in the run list.</summary>
public sealed class SimRunRow
{
    public SimRunRow(SimRun run, SimCosts costs)
    {
        Header = SimulatorReport.RunHeader(run, costs, v => Format.Inf(v));
        Path = string.Join("  →  ", new[] { run.Start.Name }.Concat(run.Steps.Select(s => s.To.Name)));
        PastBreakEven = costs.UseBreakEven is { } u && run.Converters > u;
    }

    public string Header { get; }
    public string Path { get; }
    public bool PastBreakEven { get; }
}

/// <summary>
/// Simulator mode: convert by hand with the real odds and watch the costs add up, or let it run many times
/// with the best moves and read the full report.
/// </summary>
public partial class SimulatorViewModel : ObservableObject
{
    private readonly AppServices _svc = AppServices.Instance;
    private GameData? _data;
    private IReadOnlyList<Piece> _targets = Array.Empty<Piece>();
    private ConversionSimulator? _sim;
    private PriceBook? _prices;
    private SimCosts? _costs;
    private Piece? _start;
    private readonly List<SimStep> _steps = new();
    private List<SimRun> _runs = new();
    private CancellationTokenSource? _cts;

    public Action<MarketSnapshot>? OnMarket { get; set; }
    public Action? OpenSettings { get; set; }
    public bool Owned => SourceIndex == 2;
    public bool Attune { get; set; }
    public int Boosters { get; set; }
    [ObservableProperty] public partial decimal OwnedCost { get; set; }
    [ObservableProperty] public partial decimal Budget { get; set; } = 20;
    [ObservableProperty] public partial string BudgetText { get; set; } = "";
    [ObservableProperty] public partial string RestartText { get; set; } = "";
    [ObservableProperty] public partial ObservedRoll? Observed { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ObservedRoll> Outcomes { get; set; } = Array.Empty<ObservedRoll>();
    partial void OnOwnedCostChanged(decimal value) => Invalidate();
    partial void OnBudgetChanged(decimal value) => RefreshBudget();

    private void RefreshBudget()
    {
        if (_sim is null || _held is null) return;
        int budget = Math.Clamp((int)Budget, 0, 500);
        BudgetText = $"{Format.Pct(_sim.ChanceWithin(_held, budget))} chance to finish from here with {budget} more converters following the starred moves.";
    }

    public Func<string, Task>? CopyText { get; set; }
    public Func<string, string, Task<bool>>? SaveText { get; set; }

    public ObservableCollection<StartPick> StartOptions { get; } = new();
    public ObservableCollection<SimChoiceRow> Choices { get; } = new();
    public ObservableCollection<SimLogRow> Log { get; } = new();
    public ObservableCollection<SimRunRow> RunRows { get; } = new();

    [ObservableProperty] public partial StartPick? SelectedStart { get; set; }
    [ObservableProperty] public partial decimal Level { get; set; } = 30;
    [ObservableProperty] public partial int SourceIndex { get; set; }
    [ObservableProperty] public partial decimal RunCount { get; set; } = 100;
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool IsStarted { get; set; }
    [ObservableProperty] public partial string TargetText { get; set; } = "";
    [ObservableProperty] public partial string Note { get; set; } = "Pick a starting IO and a level, then press Start.";
    [ObservableProperty] public partial string HeldName { get; set; } = "";
    [ObservableProperty] public partial string HeldRarity { get; set; } = "";
    [ObservableProperty] public partial Avalonia.Media.Imaging.Bitmap? HeldIcon { get; set; }
    [ObservableProperty] public partial bool HeldIsTarget { get; set; }
    [ObservableProperty] public partial string HeldNote { get; set; } = "";
    [ObservableProperty] public partial string UsedText { get; set; } = "";
    [ObservableProperty] public partial string StartCostText { get; set; } = "";
    [ObservableProperty] public partial string ConvCostText { get; set; } = "";
    [ObservableProperty] public partial string TotalText { get; set; } = "";
    [ObservableProperty] public partial string UseBreakEvenText { get; set; } = "";
    [ObservableProperty] public partial string ResellBreakEvenText { get; set; } = "";
    [ObservableProperty] public partial bool PastUse { get; set; }
    [ObservableProperty] public partial bool PastResell { get; set; }
    [ObservableProperty] public partial string Banner { get; set; } = "";
    [ObservableProperty] public partial bool HasBanner { get; set; }
    [ObservableProperty] public partial bool BannerGood { get; set; }
    [ObservableProperty] public partial string StatsText { get; set; } = "";
    [ObservableProperty] public partial bool HasBreakEven { get; set; }
    [ObservableProperty] public partial double BreakEvenMax { get; set; } = 1;
    [ObservableProperty] public partial double UsedCount { get; set; }
    [ObservableProperty] public partial string BarText { get; set; } = "";
    [ObservableProperty] public partial Avalonia.Media.IBrush? BarBrush { get; set; }
    [ObservableProperty] public partial string ReportNote { get; set; } = "";

    public bool HasLog => Log.Count > 0;
    public bool HasRuns => RunRows.Count > 0;
    public bool CanConvert => IsStarted && !HeldIsTarget && !IsBusy;

    public SimulatorViewModel()
    {
        Log.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasLog));
        RunRows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRuns));
    }

    partial void OnIsStartedChanged(bool value) => OnPropertyChanged(nameof(CanConvert));
    partial void OnHeldIsTargetChanged(bool value) => OnPropertyChanged(nameof(CanConvert));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanConvert));

    partial void OnLevelChanged(decimal value)
    {
        FillStartOptions();
        Invalidate();
    }

    partial void OnSelectedStartChanged(StartPick? value)
    {
        OwnedCost = 0;
        Invalidate();
    }
    partial void OnSourceIndexChanged(int value)
    {
        OnPropertyChanged(nameof(Owned));
        Invalidate();
    }

    /// <summary>A changed setup makes the running session stale; the next Start rebuilds it.</summary>
    private int _minLevel = 1, _maxLevel = 50;
    private int _version;

    internal void Invalidate()
    {
        _version++;
        _cts?.Cancel();
        RunRows.Clear();
        _runs.Clear();
        StatsText = ReportNote = "";
        Log.Clear();
        if (!IsStarted && !IsBusy) return;
        _held = null;
        _sim = null;
        _prices = null;
        _costs = null;
        IsStarted = false;
        Note = "Setup changed. Press Start to begin again with it.";
        Choices.Clear();
    }

    /// <summary>Called when the target or the suggested setup changes on the main screen.</summary>
    public void Prepare(GameData data, IReadOnlyList<Piece> targets, Piece? suggestedStart, int? suggestedLevel, bool? craft,
        int minLevel, int maxLevel, bool force)
    {
        var sameTargets = _targets.Count == targets.Count && _targets.All(targets.Contains);
        _data = data;
        _targets = targets.ToList();
        TargetText = targets.Count == 0 ? "Tick at least one target piece above."
            : targets.Count == targets[0].Set.Pieces.Count ? $"Target: any {targets[0].Set.DisplayName} piece"
            : $"Target: {string.Join(", ", targets.Select(t => t.ShortName))} ({targets[0].Set.DisplayName})";
        if (!sameTargets) { OwnedCost = 0; Attune = false; Boosters = 0; }
        if (sameTargets && !force && minLevel == _minLevel && maxLevel == _maxLevel && (IsStarted || IsBusy || SelectedStart != null))
            return;
        if (!sameTargets || force || minLevel != _minLevel || maxLevel != _maxLevel)
        {
            Invalidate();
            _minLevel = minLevel;
            _maxLevel = maxLevel;
        }
        if (!sameTargets || force)
        {
            IsStarted = false;
            Choices.Clear();
            _steps.Clear();
            Log.Clear();
            RunRows.Clear();
            StatsText = "";
            _runs.Clear();
        }
        if (minLevel > maxLevel || !targets.Any(t => t.Set.MinLevel <= maxLevel && t.Set.MaxLevel >= minLevel))
        {
            StartOptions.Clear();
            SelectedStart = null;
            Note = "Select a target and an overlapping level range.";
            return;
        }
        if (suggestedLevel is null && (Level < minLevel || Level > maxLevel || !targets.Any(t => t.Set.CoversLevel((int)Level))))
            Level = targets.Where(t => t.Set.MinLevel <= maxLevel && t.Set.MaxLevel >= minLevel)
                .Min(t => Math.Max(minLevel, t.Set.MinLevel));
        if (suggestedLevel is { } l && (!sameTargets || !IsStarted)) Level = l;
        FillStartOptions();
        if (suggestedStart is not null && (!sameTargets || !IsStarted || SelectedStart is null))
            SelectedStart = StartOptions.FirstOrDefault(s => s.Piece == suggestedStart) ?? SelectedStart;
        if (craft is { } c && !IsStarted) SourceIndex = c ? 0 : 1;
    }

    private void FillStartOptions()
    {
        if (_data is null) return;
        if (Level < _minLevel || Level > _maxLevel || !_targets.Any(t => t.Set.CoversLevel((int)Level)))
        {
            StartOptions.Clear();
            SelectedStart = null;
            Note = $"Choose a level in L{_minLevel}–{_maxLevel} where the target exists.";
            return;
        }
        var keep = SelectedStart?.Piece;
        var level = (int)Level;
        var pieces = LevelModel.SetsAtLevel(_data, level)
            .Where(s => s.CategoryGroup is not null || s.RarityGroup is not null)
            .SelectMany(s => s.Pieces)
            .OrderBy(p => p.Name)
            .ToList();
        StartOptions.Clear();
        foreach (var p in pieces) StartOptions.Add(new StartPick(p));
        SelectedStart = StartOptions.FirstOrDefault(s => s.Piece == keep);
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (_data is null || _targets.Count == 0) { Note = "Tick at least one target piece first."; return; }
        var level = (int)Level;
        if (level < _minLevel || level > _maxLevel)
        {
            Note = $"Choose a level within the requested range L{_minLevel}–{_maxLevel}.";
            return;
        }
        if (!_targets.Any(t => t.Set.CoversLevel(level)))
        {
            Note = $"{_targets[0].Set.DisplayName} doesn't exist at level {level}. It covers L{_targets[0].Set.MinLevel}–{_targets[0].Set.MaxLevel}.";
            return;
        }

        if (SelectedStart is null) { Note = "Pick the starting IO: type part of its name in the box."; return; }
        Invalidate();
        var version = _version;
        var targets = _targets;
        IsBusy = true;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        try
        {
            Note = "Fetching prices…";
            var start = SelectedStart.Piece;
            var craft = SourceIndex == 0;
            var buckets = _data.AllPieces.Select(p => p.EnhancementBucket).Append(start.RecipeBucket).ToList();
            var progress = new Progress<string>(s => { if (version == _version && IsBusy && !IsStarted) Note = s; });
            _prices = await _svc.Plans.PricesAsync(_svc.Settings.Costs, buckets, progress, _cts.Token);
            if (version != _version) return;
            OnMarket?.Invoke(_prices.Snapshot!);
            var sim = await Task.Run(() => new ConversionSimulator(_data, level, targets, _svc.Settings.Costs));
            if (version != _version) return;

            var p = _prices;
            if (!double.IsFinite(sim.ExpectedFrom(start)))
            {
                Note = "This starting IO cannot reach the target at this level. Choose another start.";
                return;
            }
            var purchase = craft ? p.RecipePrice(start) : p.EnhancementPrice(start);
            if (!Owned && !purchase.HasValue)
            {
                Note = "No sale for this start in the selected window. Widen the window or use Already owned and enter your cost.";
                return;
            }
            double startCost;
            string how;
            if (craft)
            {
                var c = p.Craft(start, level);
                if (c is null)
                {
                    Invalidate();
                    Note = $"No recipe found for {start.Name} at L{level}. Choose a different level or buy it finished.";
                    return;
                }
                startCost = purchase!.Value + c.Fee + c.SalvageTotal;
                how = $"craft the L{level} {start.Name} recipe";
            }
            else if (Owned)
            {
                startCost = (double)OwnedCost;
                how = $"already own L{level} {start.Name}";
            }
            else
            {
                startCost = purchase!.Value;
                how = Attune && sim.IsTarget(start) ? $"buy {start.Name} attuned" : $"buy a finished L{level} {start.Name}";
            }
            var outright = _targets.Select(t => p.EnhancementPrice(t)).Where(x => x is not null).Min();
            var keep = 1 - _svc.Settings.Costs.AuctionFeePercent / 100.0;
            var finishing = Attune ? (!craft && !Owned && sim.IsTarget(start) ? 0 : p.CatalystPrice)
                : Boosters * p.BoosterPrice;
            if (!Attune) outright += finishing;
            var proceeds = targets.ToDictionary(t => t, t => p.EnhancementPrice(t) * keep);
            _costs = new SimCosts(startCost, p.ConverterPrice, outright, targets.Count == 1 ? proceeds[targets[0]] : null, proceeds, finishing);
            _sim = sim;
            _start = start;
            _startHow = how;
            ResetSession();
            IsStarted = true;
            Note = $"Started: {how} for {Format.Inf(startCost)}. Converters {Format.Inf(p.ConverterPrice)} each ({p.PriceSource(PriceBook.ConverterBucket)}). "
                + (finishing > 0 ? $"Totals include {Format.Inf(finishing)} for finishing. " : "")
                + (outright is null ? "No recent direct purchase price." : "");
        }
        catch (OperationCanceledException)
        {
            if (version == _version) Note = "Cancelled.";
        }
        catch (Exception ex)
        {
            if (version != _version) return;
            Note = "Unable to start. " + ex.Message;
            if (ex is MissingVaultTokenException or VaultTokenException) OpenSettings?.Invoke();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string _startHow = "";
    private Piece? _held;

    [RelayCommand]
    private void Reset()
    {
        if (_sim is null) return;
        ResetSession();
        Note = "Reset to the starting IO. Totals are back to the start cost.";
    }

    private void ResetSession()
    {
        _steps.Clear();
        Log.Clear();
        _held = _start;
        Banner = "";
        HasBanner = false;
        Refresh();
    }

    [RelayCommand]
    private void Convert(SimChoiceRow? row)
    {
        if (row is null || _sim is null || _held is null || !CanConvert) return;
        Step(row.Choice.Kind);
        Refresh();
    }

    [RelayCommand]
    private void RecordRoll()
    {
        if (!CanConvert || Observed is not { } roll || _held is null || _sim is null
            || !_sim.PossibleResults(_held, roll.Kind).Contains(roll.Piece)) return;
        Step(roll.Kind, roll.Piece);
        Refresh();
    }

    private void Step(ConversionKind kind, Piece? observed = null)
    {
        var from = _held!;
        var to = observed ?? _sim!.Convert(from, kind);
        var used = (_steps.Count == 0 ? 0 : _steps[^1].ConvertersSoFar) + ConversionCosts.Of(kind);
        var step = new SimStep(_steps.Count + 1, from, kind, ConversionCosts.Of(kind), to, _sim!.IsTarget(to), used);
        _steps.Add(step);
        _held = to;

        string? flag = null;
        if (_costs!.UseBreakEven is { } u && used > u && used - step.Cost <= u) flag = "passed break-even vs buying";
        var resale = step.Hit ? _costs.Net(to) : _costs.ResaleAfterFee;
        if (_costs.Ceiling(resale) is { } r && used > r && used - step.Cost <= r)
            flag = flag is null ? "passed resale break-even" : flag + "; passed resale break-even";
        if (step.Hit) flag = flag is null ? "TARGET" : "TARGET · " + flag;
        if (observed != null) flag = flag == null ? "Recorded" : "Recorded · " + flag;
        Log.Add(new SimLogRow(step, Format.Inf(_costs.Total(used)), flag));
    }

    [RelayCommand]
    private void AutoFinish()
    {
        if (_sim is null || _held is null || !CanConvert) return;
        var limit = (_steps.Count == 0 ? 0 : _steps[^1].ConvertersSoFar) + 5000;
        while (!_sim.IsTarget(_held))
        {
            if (_sim.BestMove(_held) is not { } k) { Note = "No conversion from here can reach a target."; break; }
            if ((_steps.Count == 0 ? 0 : _steps[^1].ConvertersSoFar) + ConversionCosts.Of(k) > limit)
            {
                Note = "Stopped at the 5,000-converter safety limit.";
                break;
            }
            Step(k);
        }
        Refresh();
    }

    private void Refresh()
    {
        if (_sim is null || _costs is null || _held is null) return;
        var held = _held;
        HeldName = held.Name;
        HeldRarity = held.Set.Rarity;
        HeldIcon = IconService.Instance.Get(held.Set.Icon);
        HeldIsTarget = _sim.IsTarget(held);
        var left = _sim.ExpectedFrom(held);
        HeldNote = HeldIsTarget ? "That's a target. You're done."
            : double.IsInfinity(left) ? "No conversion from here can reach a target at this level."
            : $"From here, the best moves need about {Format.Num(left)} more converters on average.";

        var used = _steps.Count == 0 ? 0 : _steps[^1].ConvertersSoFar;
        UsedText = $"{used} ({_steps.Count} conversion{(_steps.Count == 1 ? "" : "s")})";
        StartCostText = Format.Inf(_costs.StartCost);
        ConvCostText = Format.Inf(used * _costs.ConverterPrice);
        TotalText = Format.Inf(_costs.Total(used));

        PastUse = _costs.BuyOutright is { } buy && _costs.Total(used) > buy;
        HasBreakEven = _costs.UseBreakEven is > 0;
        if (_costs.UseBreakEven is { } ub && ub > 0)
        {
            BreakEvenMax = ub;
            UsedCount = Math.Min(used, ub);
            BarText = PastUse ? $"{used} / {ub}: past break-even" : $"{used} / {ub} converters before break-even";
            BarBrush = Avalonia.Media.SolidColorBrush.Parse(PastUse ? "#FF6B6B" : used > ub * 0.75 ? "#FFB347" : "#5BD67A");
        }
        var net = HeldIsTarget ? _costs.Net(held) : _costs.ResaleAfterFee;
        PastResell = net is { } proceeds && _costs.Total(used) > proceeds;
        UseBreakEvenText = _costs.BuyOutright is { } b
            ? $"Buying it outright costs {Format.Inf(b)}: {SimulatorReport.Describe(_costs.UseBreakEven)}."
              + (PastUse ? $" You passed it, and buying would have saved {Format.Inf(_costs.Total(used) - b)}." : "")
            : "Buying outright: no recent price.";
        ResellBreakEvenText = net is { } s
            ? $"Selling it brings about {Format.Inf(s)} after the fee: {SimulatorReport.Describe(_costs.Ceiling(s))}."
              + (PastResell ? " You passed it: reselling now loses money." : "")
            : !HeldIsTarget && _targets.Count > 1 ? "Resale depends on which target you get." : "Resale: no recent price.";

        if (HeldIsTarget)
        {
            Banner = PastUse
                ? $"Got {held.Name}, but it cost {Format.Inf(_costs.Total(used))}. Buying it would have been cheaper."
                : $"Got {held.Name} for {Format.Inf(_costs.Total(used))}" + (_costs.BuyOutright is { } bo
                    ? bo == _costs.Total(used) ? ", tied with buying outright." : $", {Format.Inf(bo - _costs.Total(used))} less than buying outright." : ".");
            BannerGood = !PastUse;
            HasBanner = true;
        }
        else if (PastUse)
        {
            Banner = "You're past break-even: from here, buying the target outright is cheaper than what you've spent.";
            BannerGood = false;
            HasBanner = true;
        }
        else
        {
            HasBanner = false;
        }

        Choices.Clear();
        RefreshBudget();
        RestartText = "";
        Observed = null;
        Outcomes = Array.Empty<ObservedRoll>();
        if (HeldIsTarget) return;
        foreach (var c in _sim.ChoicesFor(held)) Choices.Add(new SimChoiceRow(c, true));
        Outcomes = Choices.SelectMany(c => _sim.PossibleResults(held, c.Choice.Kind)
            .OrderBy(p => p.Name).Select(p => new ObservedRoll(c.Choice.Kind, p))).ToList();

        var replacement = Owned ? _prices!.EnhancementPrice(_start!) : _costs.StartCost;
        if (held != _start && _prices!.EnhancementPrice(held) is { } sale && replacement is { } cost)
        {
            var afterFee = sale * (1 - _prices.Settings.AuctionFeePercent / 100);
            if (_costs.RestartSavings(afterFee, cost, left, _sim.ExpectedFrom(_start!)) is { } delta)
                RestartText = $"Selling this IO nets about {Format.Inf(afterFee)}. "
                    + (delta > 0 ? "Selling and restarting once" : "Continuing")
                    + $" saves about {Format.Inf(Math.Abs(delta))} on average versus the other option (replacement {Format.Inf(cost)}).";
        }
    }

    [RelayCommand]
    private async Task RunManyAsync()
    {
        if (!IsStarted || _sim is null || _start is null || _costs is null)
        {
            Note = "Press Start first, so the runs use your starting IO, level and prices.";
            return;
        }
        var n = Math.Clamp((int)RunCount, 1, 100_000);
        var sim = _sim;
        var version = _version;
        var targets = _targets;
        var start = _start;
        IsBusy = true;
        try
        {
            ReportNote = $"Running {n:N0} simulations…";
            // Each batch gets its own random source; the simulator isn't shared across threads.
            var ct = _cts!.Token;
            var runs = await Task.Run(() =>
            {
                var list = new List<SimRun>(n);
                var local = new ConversionSimulator(_data!, sim.Level, targets, _svc.Settings.Costs);
                for (var i = 1; i <= n; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    list.Add(local.Run(i, start));
                }
                return list;
            });
            if (version != _version) return;
            _runs = runs;
            var st = SimulatorReport.Stats(runs, _costs);
            var lines = new List<string>
            {
                $"{st.Runs:N0} runs, best moves every time. Converters: average {Format.Num(st.MeanConverters)}, median {st.MedianConverters}, best {st.MinConverters}, worst {st.MaxConverters}; 9 in 10 finish within {st.P90Converters}.",
                $"Average total cost {Format.Inf(st.MeanCost)}.",
            };
            if (_costs.BuyOutright is not null)
                lines.Add($"{Format.Pct(st.BeatOutrightShare)} of runs came in under buying it outright ({SimulatorReport.Describe(_costs.UseBreakEven)}).");
            lines.Add(double.IsNaN(st.ProfitableShare) ? "Profit share unavailable because a finished IO has no price."
                : $"{Format.Pct(st.ProfitableShare)} would sell at a profit after the fee, using the actual IO rolled.");
            if (st.Reached < st.Runs) lines.Add($"{st.Runs - st.Reached} runs hit the 5,000 converter cap without a target.");
            StatsText = string.Join("\n", lines);

            RunRows.Clear();
            foreach (var r in runs.Take(500)) RunRows.Add(new SimRunRow(r, _costs));
            ReportNote = runs.Count > 500
                ? $"Showing the first 500 runs. Copy or save the report for all {runs.Count:N0}."
                : "Every run is listed. Copy or save the report for each step with costs.";
        }
        catch (OperationCanceledException) { ReportNote = "Batch cancelled."; }
        finally
        {
            IsBusy = false;
        }
    }

    private string BuildReport() => _costs is null || _runs.Count == 0
        ? ""
        : SimulatorReport.Text(_runs, _costs, TargetText.Replace("Target: ", ""), _sim!.Level, _startHow, v => Format.Inf(v));

    [RelayCommand]
    private async Task CopyReport()
    {
        var text = BuildReport();
        if (text.Length == 0 || CopyText is null) return;
        await CopyText(text);
        ReportNote = "Report copied.";
    }

    [RelayCommand]
    private async Task SaveReport()
    {
        var text = BuildReport();
        if (text.Length == 0 || SaveText is null) return;
        var name = $"conversion-sim-{DateTime.Now:yyyyMMdd-HHmm}.txt";
        if (await SaveText(name, text)) ReportNote = "Report saved.";
    }
}
