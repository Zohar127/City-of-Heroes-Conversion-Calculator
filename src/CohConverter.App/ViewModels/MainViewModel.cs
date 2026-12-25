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

public partial class MainViewModel : ViewModelBase
{
    private readonly AppServices _svc = AppServices.Instance;
    private GameData? _data;
    private PriceBook? _lastPrices;
    private PlanRequest? _lastRequest;
    private CancellationTokenSource? _cts;

    public MainViewModel()
    {
        Settings = new SettingsViewModel(_svc.Settings) { Data = () => _data };
        Sim.OpenSettings = () => { ShowHelp = false; ShowSettings = true; };
        Sim.OnMarket = ShowCoverage;
        Settings.RulesChanged += () =>
        {
            MarketStatus = "";
            RefreshLevelTips();
        };
        IconService.Instance.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            ApplyFilter();
            OnPropertyChanged(nameof(SelectedSetIcon));
        });
        PriceWindowIndex = (int)_svc.Settings.Costs.PriceWindow;
        IsTreeView = _svc.Settings.TreeView;
        ThemeIndex = Math.Max(0, ThemeService.All.ToList().IndexOf(ThemeService.Find(_svc.Settings.Theme)));
        CostLines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasDetails));
        Steps.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSteps));
        Pieces.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
                foreach (PieceItem p in e.NewItems)
                    p.PropertyChanged += (_, a) => { if (a.PropertyName == nameof(PieceItem.IsSelected)) RefreshLevelTips(); };
            RefreshLevelTips();
        };
    }

    public SettingsViewModel Settings { get; }

    public ObservableCollection<SetItem> Sets { get; } = new();
    public ObservableCollection<TreeNode> Tree { get; } = new();

    [ObservableProperty] public partial TreeNode? SelectedNode { get; set; }
    private bool _syncingTree;

    [ObservableProperty] public partial bool IsTreeView { get; set; }
    public bool IsListView => !IsTreeView;

    partial void OnIsTreeViewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsListView));
        _svc.Settings.TreeView = value;
        try { _svc.SaveSettings(); } catch (Exception) { /* a preference isn't worth an error */ }
        if (value && SelectedSet is { } s) RevealInTree(s);
    }

    public IReadOnlyList<AppTheme> Themes => ThemeService.All;

    /// <summary>Selected colour theme, applied at once and remembered.</summary>
    [ObservableProperty] public partial int ThemeIndex { get; set; } = -1;

    partial void OnThemeIndexChanged(int value)
    {
        if (value < 0 || value >= ThemeService.All.Count) return;
        var t = ThemeService.All[value];
        ThemeService.Apply(t);
        if (_svc.Settings.Theme == t.Name) return;
        _svc.Settings.Theme = t.Name;
        try { _svc.SaveSettings(); } catch (Exception) { /* a preference isn't worth an error */ }
    }

    [RelayCommand] private void ShowList() => IsTreeView = false;
    [RelayCommand] private void ShowTree() => IsTreeView = true;
    public ObservableCollection<PieceItem> Pieces { get; } = new();
    public ObservableCollection<ResultRow> Results { get; } = new();
    public ObservableCollection<StepRow> Steps { get; } = new();
    public ObservableCollection<CostLine> CostLines { get; } = new();
    public ObservableCollection<GuideStep> GuideSteps { get; } = new();
    public IReadOnlyList<GlossaryEntry> Glossary => Guide.Glossary;

    [ObservableProperty] public partial string Status { get; set; } = "Loading set data…";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial SetItem? SelectedSet { get; set; }
    [ObservableProperty] public partial bool IsResell { get; set; }
    [ObservableProperty] public partial bool IsUse { get; set; } = true;
    [ObservableProperty] public partial bool Attune { get; set; }
    [ObservableProperty] public partial decimal Boosters { get; set; }
    [ObservableProperty] public partial decimal MinLevel { get; set; } = 10;
    [ObservableProperty] public partial decimal MaxLevel { get; set; } = 50;
    [ObservableProperty] public partial int PriceWindowIndex { get; set; }
    [ObservableProperty] public partial int MuleChoiceIndex { get; set; }
    [ObservableProperty] public partial bool IsFlip { get; set; }
    [ObservableProperty] public partial int FlipWhatIndex { get; set; }
    [ObservableProperty] public partial FlipRow? SelectedFlip { get; set; }
    [ObservableProperty] public partial string FlipSummary { get; set; } = "";
    [ObservableProperty] public partial string FlipAdvice { get; set; } = "";
    [ObservableProperty] public partial string FlipTitle { get; set; } = "";

    partial void OnAttuneChanged(bool value)
    {
        ClearPlans();
        if (value) Boosters = 0;
    }

    public ObservableCollection<FlipRow> FlipRows { get; } = new();
    public ObservableCollection<BreakpointRow> Breakpoints { get; } = new();
    public FlipAnalysis? SelectedFlipAnalysis => SelectedFlip?.Analysis;
    public bool IsPlanMode => !IsFlip && !IsSim;

    /// <summary>Simulator mode: convert by hand or run many automatic tries.</summary>
    [ObservableProperty] public partial bool IsSim { get; set; }
    public bool ShowCalculate => !IsSim;
    public SimulatorViewModel Sim { get; } = new();

    partial void OnIsSimChanged(bool value)
    {
        OnPropertyChanged(nameof(IsPlanMode));
        OnPropertyChanged(nameof(ShowCalculate));
        OnPropertyChanged(nameof(LevelTipsVisible));
        if (value && !_sendingRow)
        {
            if (!Sim.IsStarted)
            {
                Sim.Attune = false;
                Sim.Boosters = 0;
            }
            PrepareSim(fromRow: false);
        }
    }

    /// <summary>Hand the simulator the current target and a sensible start: the picked row, else the best craft level.</summary>
    private void PrepareSim(bool fromRow)
    {
        if (_data is null) return;
        var targets = Pieces.Where(p => p.IsSelected).Select(p => p.Piece).ToList();
        Piece? start = null;
        int? level = null;
        bool? craft = null;
        var rules = _svc.Settings.Costs;
        int lo = Math.Max((int)MinLevel, rules.MinCraftLevel), hi = Math.Min((int)MaxLevel, rules.MaxCraftLevel);
        if (SelectedResult is { } r && (fromRow || Sim.SelectedStart is null)
            && r.Option.Level >= lo && r.Option.Level <= hi && targets.Any(t => t.Set.CoversLevel(r.Option.Level))
            && _lastRequest is { } last && targets.ToHashSet().SetEquals(last.Targets))
        {
            start = r.Option.Start;
            level = r.Option.Level;
            craft = r.Option.Source == MuleSource.Recipe;
        }
        else if (LevelAdvisor.Suggest(_advice, lo, hi) is { } suggestion)
        {
            start = suggestion.Band.BestStarts.FirstOrDefault()?.Pieces.FirstOrDefault();
            level = suggestion.Level;
        }
        Sim.Prepare(_data, targets, start, level, craft, lo, hi, fromRow);
    }

    private bool _sendingRow;

    [RelayCommand]
    private void SimulateSelected()
    {
        if (SelectedResult == null || _lastRequest is not { } request) return;
        // Capture the selected row before the mode bindings clear the old ranking.
        _sendingRow = true;
        try
        {
            PrepareSim(fromRow: true);
            Sim.Attune = request.Mode == PlanMode.Use && request.Attune;
            Sim.Boosters = request.Mode == PlanMode.Use ? request.Boosters : 0;
            IsUse = false; IsResell = false; IsFlip = false;
            IsSim = true;
        }
        finally { _sendingRow = false; }
    }
    public bool HasFlipRows => FlipRows.Count > 0;
    [ObservableProperty] public partial ResultRow? SelectedResult { get; set; }
    [ObservableProperty] public partial string DirectBuyText { get; set; } = "";
    [ObservableProperty] public partial string SummaryText { get; set; } = "";
    [ObservableProperty] public partial string DetailTitle { get; set; } = "";
    [ObservableProperty] public partial string SimulationText { get; set; } = "";
    [ObservableProperty] public partial bool ShowSettings { get; set; }
    [ObservableProperty] public partial bool ShowHelp { get; set; }
    [ObservableProperty] public partial string DataRevision { get; set; } = "";

    public Avalonia.Media.Imaging.Bitmap? SelectedSetIcon => SelectedSet?.Icon;
    public string SelectedSetTitle => SelectedSet?.Name ?? "Pick a target set";
    public string SelectedSetRarity => SelectedSet?.Rarity ?? "";
    public string SelectedSetInfo => SelectedSet?.Info ?? "Search for the set you want, then tick the pieces that count.";
    public bool HasResults => Results.Count > 0;
    public bool HasOptions => _allRows.Count > 0;
    [ObservableProperty] public partial bool Calculated { get; set; }
    [ObservableProperty] public partial string MarketStatus { get; set; } = "";
    private void ShowCoverage(MarketSnapshot snapshot)
    {
        if (_data != null) MarketStatus = PlanService.Coverage(_data, snapshot, _svc.Settings.Costs.PriceWindow);
    }

    private void ClearPlans()
    {
        _cts?.Cancel();
        if (_directTip != null)
        {
            _directTip = null;
            if (!IsSim) ShowLevelTips();
        }
        if (Calculated || HasFlipRows) Status = "Inputs changed. Calculate again for updated prices.";
        SelectedResult = null;
        SelectedFlip = null;
        _lastRequest = null;
        _lastPrices = null;
        _allRows.Clear();
        Results.Clear();
        FlipRows.Clear();
        Calculated = false;
        FlipTitle = FlipSummary = FlipAdvice = "";
        DetailTitle = SummaryText = DirectBuyText = MarketText = FilterNote = SortLabel = "";
        OnPropertyChanged(nameof(HasOptions));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(HasFlipRows));
    }

    partial void OnPriceWindowIndexChanged(int value)
    {
        if (!Enum.IsDefined(typeof(PriceWindow), value)) return;
        _svc.Settings.Costs.PriceWindow = (PriceWindow)value;
        MarketStatus = "";
        ClearPlans();
        Sim.Invalidate();
    }

    partial void OnBoostersChanged(decimal value) => ClearPlans();
    partial void OnMuleChoiceIndexChanged(int value) => ClearPlans();
    partial void OnFlipWhatIndexChanged(int value) => ClearPlans();
    public bool HasDetails => CostLines.Count > 0;
    public bool HasSteps => Steps.Count > 0;

    // ---- Level advice: which craft levels give the smallest conversion pools ----

    public ObservableCollection<LevelTipRow> LevelTips { get; } = new();
    [ObservableProperty] public partial string LevelTipNote { get; set; } = "";
    public bool HasLevelTips => LevelTips.Count > 0;
    public bool LevelTipsVisible => HasLevelTips && !IsSim;
    private IReadOnlyList<LevelAdvice> _advice = Array.Empty<LevelAdvice>();
    private int _adviceVersion;

    /// <summary>Set after Calculate when crafting or buying the target itself is the cheapest way.</summary>
    private (PlanOption Direct, PlanOption? Best, bool Resell)? _directTip;

    private void RefreshLevelTips()
    {
        ClearPlans();
        Sim.Invalidate();
        _directTip = null; // the target changed, so the last prices no longer apply
        _advice = Array.Empty<LevelAdvice>();
        var version = ++_adviceVersion;
        var data = _data;
        var targets = Pieces.Where(p => p.IsSelected).Select(p => p.Piece).ToList();
        if (data is null || targets.Count == 0)
        {
            _advice = Array.Empty<LevelAdvice>();
            ShowLevelTips();
            return;
        }
        ShowLevelTips();
        var costs = _svc.Settings.Costs;
        var rules = new CostSettings
        {
            MinCraftLevel = costs.MinCraftLevel, MaxCraftLevel = costs.MaxCraftLevel, OutcomeModel = costs.OutcomeModel
        };
        _ = Task.Run(async () =>
        {
            await Task.Delay(250); // wait for a burst of ticks to settle
            if (version != _adviceVersion) return;
            IReadOnlyList<LevelAdvice> advice;
            try { advice = LevelAdvisor.Analyze(data, targets, rules); }
            catch (Exception) { advice = Array.Empty<LevelAdvice>(); }
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _adviceVersion) return;
                _advice = advice;
                ShowLevelTips();
            });
        });
    }

    private void ShowLevelTips()
    {
        if (IsSim && !_sendingRow) PrepareSim(fromRow: false);
        LevelTips.Clear();
        int lo = (int)MinLevel, hi = (int)MaxLevel;
        bool Overlaps(LevelAdvice a) => lo <= hi && a.FromLevel <= hi && a.ToLevel >= lo;
        var inRange = LevelAdvisor.Suggest(_advice, lo, hi)?.Band;
        var shown = _advice.Take(2).ToList();
        if (inRange is not null && !shown.Contains(inRange)) shown[1] = inRange;
        if (_directTip is { } dt) LevelTips.Add(new LevelTipRow(dt.Direct, dt.Best, dt.Resell));
        for (var i = 0; i < shown.Count; i++)
            LevelTips.Add(new LevelTipRow(shown[i], i == 0 && _directTip is null, Overlaps(shown[i]), 0));
        var best = _advice.FirstOrDefault();
        LevelTipNote = best is null ? ""
            : inRange is null ? $"Your level range {lo}–{hi} misses all of these."
            : _advice.Count == 1 ? $"Conversion advice applies at {best.Levels}."
            : inRange == best ? $"Your level range {lo}–{hi} overlaps the best band, {best.Levels}."
            : $"Your range {lo}–{hi} is best at {inRange.Levels} (about {Format.Num(inRange.BestConverters)} converters). {best.Levels} needs about {Format.Num(best.BestConverters)}.";
        OnPropertyChanged(nameof(HasLevelTips));
        OnPropertyChanged(nameof(LevelTipsVisible));
    }

    partial void OnMinLevelChanged(decimal value) => RangeChanged();
    partial void OnMaxLevelChanged(decimal value) => RangeChanged();

    private void RangeChanged()
    {
        ClearPlans();
        Sim.Invalidate();
        ShowLevelTips();
    }

    [RelayCommand]
    private void UseLevels(LevelTipRow? row)
    {
        if (row is null) return;
        MinLevel = row.FromLevel;
        MaxLevel = row.ToLevel;
        Status = $"Level range set to {row.FromLevel}–{row.ToLevel}. Press Calculate to price it.";
    }

    /// <summary>Set by the window: puts text on the clipboard.</summary>
    public Func<string, Task>? CopyText { get; set; }

    [ObservableProperty] public partial string MarketText { get; set; } = "";
    [ObservableProperty] public partial string CopyNote { get; set; } = "";
    public bool ProfitColumn => IsResell;

    public async Task InitializeAsync()
    {
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            _data = await Task.Run(() => _svc.CityOfData.LoadAsync(progress: progress));
            DataRevision = $"Set data {_data.Revision}";
            ApplyFilter();
            Status = $"{_data.Sets.Count} enhancement sets loaded. Pick a target. Prices are only fetched when you press Calculate.";
            RefreshLevelTips();
            if (string.IsNullOrEmpty(_svc.Settings.HomecomingFolder) && IconService.GuessInstallFolder() is { } guess)
            {
                Settings.HomecomingFolder = guess;
                Settings.Apply();
                _svc.SaveSettings();
            }
            await Settings.ReloadIconsAsync();
            RestoreLast();
        }
        catch (Exception ex)
        {
            Status = "Couldn't load set data from the Vault: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_data is null) return;
        var q = SearchText.Trim();
        var keep = SelectedSet;
        _updatingSets = true;
        try { RebuildSets(_data, q, keep); }
        finally { _updatingSets = false; }
        if (SelectedSet is null && Pieces.Count != 0) Pieces.Clear();
    }

    private bool _updatingSets;

    private void RebuildSets(GameData data, string q, SetItem? keep)
    {
        Sets.Clear();
        foreach (var s in data.Sets
                     .Where(s => !s.IsAttunedOnly && s.Pieces.Count > 0)
                     .Where(s => q.Length == 0
                                 || s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                                 || s.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                                 || s.GroupName.Contains(q, StringComparison.OrdinalIgnoreCase)
                                 || s.Pieces.Any(p => p.ShortName.Contains(q, StringComparison.OrdinalIgnoreCase))))
            Sets.Add(new SetItem(s));
        BuildTree(q);
        if (keep is not null) SelectedSet = Sets.FirstOrDefault(x => x.Set.Key == keep.Set.Key);
    }

    /// <summary>Category, then set, then each enhancement, like the auction house's browser.</summary>
    private void BuildTree(string query)
    {
        Tree.Clear();
        var searching = query.Length > 0;
        // The set type (Melee Damage, Defense, ...) is how the auction house groups sets.
        foreach (var g in Sets.GroupBy(s => string.IsNullOrEmpty(s.Set.GroupName) ? "Other" : s.Set.GroupName).OrderBy(g => g.Key))
        {
            var sets = g.OrderBy(s => s.Name).Select(s =>
            {
                // When the search matched pieces rather than the set or category, show just those pieces, opened.
                var byPiece = searching && !s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                              && !s.Set.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                              && !s.Set.GroupName.Contains(query, StringComparison.OrdinalIgnoreCase);
                var node = TreeNode.ForSet(s.Set, byPiece ? p => p.ShortName.Contains(query, StringComparison.OrdinalIgnoreCase) : null);
                node.IsExpanded = byPiece;
                return node;
            });
            var cat = TreeNode.Category(g.Key, sets);
            cat.IsExpanded = searching;
            Tree.Add(cat);
        }
    }

    partial void OnSelectedNodeChanged(TreeNode? value)
    {
        if (_syncingTree || value?.Set is null) return;
        var item = Sets.FirstOrDefault(s => s.Set == value.Set);
        if (item is null) return;
        _syncingTree = true;
        try
        {
            SelectedSet = item;
            // A piece targets just that piece; the set itself targets every piece.
            var piece = value.Piece;
            foreach (var p in Pieces) p.IsSelected = piece is null || p.Piece == piece;
        }
        finally { _syncingTree = false; }
    }

    /// <summary>Show the chosen set in the tree when it was picked some other way (for example restored on start).</summary>
    private void RevealInTree(SetItem item)
    {
        if (_syncingTree) return;
        foreach (var cat in Tree)
        {
            var node = cat.Children.FirstOrDefault(n => n.Set == item.Set);
            if (node is null) continue;
            cat.IsExpanded = true;
            _syncingTree = true;
            try { SelectedNode = node; }
            finally { _syncingTree = false; }
            return;
        }
    }

    partial void OnSelectedSetChanged(SetItem? value)
    {
        OnPropertyChanged(nameof(SelectedSetTitle));
        OnPropertyChanged(nameof(SelectedSetIcon));
        OnPropertyChanged(nameof(SelectedSetRarity));
        OnPropertyChanged(nameof(SelectedSetInfo));
        if (value is null)
        {
            if (!_updatingSets) Pieces.Clear();
            return;
        }
        RevealInTree(value);
        if (Pieces.Count > 0 && Pieces[0].Piece.Set == value.Set) return;
        Pieces.Clear();
        foreach (var p in value.Set.Pieces) Pieces.Add(new PieceItem(p) { IsSelected = true });
        MinLevel = value.Set.MinLevel;
        MaxLevel = value.Set.MaxLevel;
    }

    partial void OnIsResellChanged(bool value)
    {
        ClearPlans();
        OnPropertyChanged(nameof(ProfitColumn));
        OnPropertyChanged(nameof(ResultsHeader));
    }

    /// <summary>Title of the results card; it follows the goal.</summary>
    public string ResultsHeader => IsResell ? "MOST PROFITABLE WAYS TO MAKE IT" : "CHEAPEST WAYS TO GET IT";

    partial void OnIsFlipChanged(bool value)
    {
        ClearPlans();
        OnPropertyChanged(nameof(IsPlanMode));
    }

    partial void OnSelectedFlipChanged(FlipRow? value)
    {
        OnPropertyChanged(nameof(SelectedFlipAnalysis));
        Breakpoints.Clear();
        FlipAdvice = FlipTitle = "";
        if (value is null) return;
        var a = value.Analysis;
        FlipTitle = $"{a.Name}: sales {PriceBook.WindowLabel(_svc.Settings.Costs.PriceWindow)}";
        foreach (var b in a.Breakpoints()) Breakpoints.Add(new BreakpointRow(b));
        FlipAdvice = BuildFlipAdvice(a);
    }

    [RelayCommand]
    private void SelectAllPieces()
    {
        foreach (var p in Pieces) p.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNoPieces()
    {
        foreach (var p in Pieces) p.IsSelected = false;
    }
    /// <summary>A price error for the status bar. With no Vault token saved, the Settings drawer opens on the walkthrough.</summary>
    private string PriceError(string prefix, Exception ex)
    {
        if (ex is not (MissingVaultTokenException or VaultTokenException)) return prefix + ex.Message;
        ShowHelp = false;
        ShowSettings = true;
        return ex.Message;
    }


    [RelayCommand]
    private void ToggleSettings()
    {
        ShowSettings = !ShowSettings;
        if (ShowSettings) ShowHelp = false;
    }

    [RelayCommand]
    private void ToggleHelp()
    {
        ShowHelp = !ShowHelp;
        if (ShowHelp) ShowSettings = false;
    }

    [RelayCommand]
    private async Task RefreshSetData()
    {
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            _data = await Task.Run(() => _svc.CityOfData.LoadAsync(forceRefresh: true, progress: progress));
            MarketStatus = "";
            ClearPlans();
            DataRevision = $"Set data {_data.Revision}";
            ApplyFilter();
        }
        catch (Exception ex)
        {
            Status = "Refresh failed: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task Calculate()
    {
        if (_data is null || SelectedSet is null)
        {
            Status = "Pick a target set first.";
            return;
        }
        var targets = Pieces.Where(p => p.IsSelected).Select(p => p.Piece).ToList();
        if (targets.Count == 0)
        {
            Status = "Tick at least one piece you'd be happy to end up with.";
            return;
        }

        Settings.Apply();
        var costs = _svc.Settings.Costs;
        costs.PriceWindow = (PriceWindow)PriceWindowIndex;
        if (!IsFlip && (MinLevel > MaxLevel || costs.MinCraftLevel > costs.MaxCraftLevel))
        {
            Status = "The minimum level cannot exceed the maximum. Check the level range and Settings.";
            return;
        }
        if (IsFlip)
        {
            SaveLast(new PlanRequest { Targets = targets, MinLevel = (int)MinLevel, MaxLevel = (int)MaxLevel });
            await CalculateFlipsAsync(targets, costs);
            return;
        }

        var req = new PlanRequest
        {
            Targets = targets,
            MinLevel = (int)MinLevel,
            MaxLevel = (int)MaxLevel,
            Mode = IsResell ? PlanMode.Resell : PlanMode.Use,
            Attune = Attune,
            Boosters = (int)Boosters,
            Mules = (MuleChoice)MuleChoiceIndex,
        };

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true;
        Calculated = false;
        SelectedResult = null;
        Results.Clear();
        _allRows = new();
        OnPropertyChanged(nameof(HasOptions));
        FilterNote = "";
        SimulationText = DetailTitle = SummaryText = DirectBuyText = MarketText = "";
        SaveLast(req);
        OnPropertyChanged(nameof(HasResults));
        try
        {
            var progress = new Progress<string>(s => { if (IsBusy && !ct.IsCancellationRequested) Status = s; });
            var (result, prices) = await _svc.Plans.CalculateAsync(_data, costs, req, progress, ct);
            ct.ThrowIfCancellationRequested();
            ShowCoverage(prices.Snapshot!);
            _lastPrices = prices;
            _lastRequest = req;

            _sortKey = "";
            SortLabel = "";
            var rank = 1;
            var outright = IsUse ? result.BuyTargetDirectly : null;
            var rows = result.Options.Select(o => new ResultRow(rank++, o, prices, outright)).ToList();
            Status = "Grading the options…";
            var unlucky = await Task.Run(() => result.Options.ToDictionary(o => o,
                o => o.ExpectedConverters == 0 ? 0 : PlanDetails.Simulate(o.Solution, o.StartState, 2000).P90));
            ct.ThrowIfCancellationRequested();
            var awards = Medals.Assign(result.Options, req.Mode, outright, o => unlucky[o], v => Format.Inf(v));
            for (var i = 0; i < rows.Count; i++)
            {
                rows[i].Medal = awards[i].Medal;
                rows[i].MedalReason = awards[i].Reason;
            }
            _allRows = rows;
            Calculated = true;
            OnPropertyChanged(nameof(HasOptions));
            ApplyMedalFilter();

            // When the target's own recipe (or buying it) beats every conversion, say so first under Best craft levels.
            var direct = result.Options.Where(o => o.FirstAction is null).ToList();
            var convs = result.Options.Where(o => o.FirstAction is not null).ToList();
            var resell = req.Mode == PlanMode.Resell;
            PlanOption? bestDirect = resell ? direct.OrderByDescending(o => o.Profit ?? double.MinValue).FirstOrDefault() : direct.OrderBy(o => o.TotalCost).FirstOrDefault();
            PlanOption? bestConv = resell ? convs.OrderByDescending(o => o.Profit ?? double.MinValue).FirstOrDefault() : convs.OrderBy(o => o.TotalCost).FirstOrDefault();
            var wins = bestDirect is not null && (bestConv is null
                || (resell ? (bestDirect.Profit ?? double.MinValue) >= (bestConv.Profit ?? double.MinValue) : bestDirect.TotalCost <= bestConv.TotalCost));
            _directTip = wins ? (bestDirect!, bestConv, resell) : null;
            ShowLevelTips();
            MarketText = BuildMarketText(req, prices);
            if (req.Mules == MuleChoice.Both)
            {
                string Best(PlanOption? b, string what) => b is null ? $"no {what} found"
                    : $"{what}: {b.Start.Name} {(b.BuyAttuned ? "attuned" : $"L{b.Level}")}, {Format.Inf(b.TotalCost)}" + (b.Profit is { } pr ? $" (profit {Format.Inf(pr)})" : "");
                var bestLine = $"Best if you craft the starting IO {Best(result.BestCrafted, "from a recipe")}. Best if you buy it finished {Best(result.BestBought, "on the AH")}.";
                MarketText = bestLine + (MarketText.Length > 0 ? "\n" + MarketText : "");
            }
            OnPropertyChanged(nameof(HasResults));

            var directFinish = !IsUse ? "" : req.Attune ? " attuned (no catalyst needed)"
                : req.Boosters > 0 ? $" with {req.Boosters} booster(s)" : "";
            DirectBuyText = result.BuyTargetDirectly is { } d
                ? $"Buying {result.BuyTargetDirectlyPiece!.Name}{directFinish} outright costs about {Format.Inf(d)} ({prices.PriceSource(result.BuyTargetDirectlyPiece.EnhancementBucket)})."
                : result.LevelsChecked.Count == 0 ? "The target is unavailable in this level range."
                : "No target price available for this window.";
            if (result.CraftTargetDirectly is { } cd)
                DirectBuyText += $" Crafting {cd.Start.Name} from its own L{cd.Level} recipe costs about {Format.Inf(cd.TotalCost)}"
                                 + (cd.Profit is { } pr ? $" (profit {Format.Inf(pr)})." : ".");
            var conv = $"Converters {Format.Inf(prices.ConverterPrice)} each ({prices.PriceSource(PriceBook.ConverterBucket)})";
            SummaryText = req.Mode == PlanMode.Resell && result.LevelsChecked.Count > 0 &&
                targets.Any(t => prices.EnhancementPrice(t) is null)
                ? "Resale requires a sale price for each selected outcome. Try a longer price window or fewer targets."
                : result.Options.Count == 0
                ? $"No path found at levels {req.MinLevel}–{req.MaxLevel}. Check the level range, price window and minimum sales filter."
                : $"{result.Options.Count} ways found across levels {result.LevelsChecked.Min()}–{result.LevelsChecked.Max()}. {conv}.";
            Status = $"Ranked eligible IOs with sales {PriceBook.WindowLabel(costs.PriceWindow)}. Odds assumption: {(costs.OutcomeModel == OutcomeModel.EachSetEqual ? "equal sets" : "equal pieces")}.";
            SelectedResult = Results.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled.";
        }
        catch (Exception ex)
        {
            Status = PriceError("Calculation failed: ", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string TargetLabel(PlanRequest r)
    {
        var set = r.Targets[0].Set;
        return r.Targets.Count == set.Pieces.Count
            ? $"any {set.DisplayName} piece"
            : set.DisplayName + ": " + string.Join(" or ", r.Targets.Select(t => t.ShortName));
    }

    private List<ResultRow> _allRows = new();

    /// <summary>0 all, 1 any star, 2 gold and silver, 3 gold only.</summary>
    [ObservableProperty] public partial int MedalFilterIndex { get; set; }

    partial void OnMedalFilterIndexChanged(int value) => ApplyMedalFilter();

    private void ApplyMedalFilter()
    {
        var min = MedalFilterIndex switch { 1 => Medal.Bronze, 2 => Medal.Silver, 3 => Medal.Gold, _ => Medal.None };
        var keep = SelectedResult;
        Results.Clear();
        foreach (var r in _allRows.Where(r => r.Medal >= min)) Results.Add(r);
        if (_sortKey.Length > 0 && _sortKey != "rank") Sort(_sortKey, _sortDescending);
        OnPropertyChanged(nameof(HasResults));
        if (Results.Count == 0) DetailTitle = "";
        SelectedResult = keep is not null && Results.Contains(keep) ? keep : Results.FirstOrDefault();
        FilterNote = Results.Count == _allRows.Count ? "" : Results.Count == 0 ? "No matches. Try All options." : $"Showing {Results.Count} of {_allRows.Count}.";
    }

    [ObservableProperty] public partial string FilterNote { get; set; } = "";

    private string _sortKey = "";
    private bool _sortDescending;

    /// <summary>Click a column header to sort; click it again to reverse.</summary>
    [RelayCommand]
    private void SortBy(string key)
    {
        if (Results.Count == 0) return;
        _sortDescending = _sortKey == key ? !_sortDescending : key is "profit" or "liquidity" or "medal";
        _sortKey = key;
        Sort(key, _sortDescending);
        SortLabel = key == "rank" ? "" : $"Sorted by {key} ({(_sortDescending ? "high to low" : "low to high")}). Click # to restore the ranking.";
    }

    private void Sort(string key, bool descending)
    {
        Func<ResultRow, double> sel = key switch
        {
            "buy" => r => r.Option.BuyPrice,
            "craft" => r => r.Option.CraftFee + r.Option.SalvageCost,
            "conv" => r => r.Option.ExpectedConverters,
            "convcost" => r => r.Option.ConverterCost,
            "total" => r => r.Option.TotalCost,
            "profit" => r => r.Option.Profit ?? double.MinValue,
            "level" => r => r.Option.Level,
            "liquidity" => r => r.Option.BuySales7d,
            "medal" => r => (double)r.Medal,
            _ => r => r.Rank,
        };
        var sorted = (descending ? Results.OrderByDescending(sel) : Results.OrderBy(sel)).ThenBy(r => r.Rank).ToList();
        var keep = SelectedResult;
        Results.Clear();
        foreach (var r in sorted) Results.Add(r);
        SelectedResult = keep;
    }

    [ObservableProperty] public partial string SortLabel { get; set; } = "";

    partial void OnSelectedResultChanged(ResultRow? value) => _ = ShowDetailsAsync(value);

    private async Task ShowDetailsAsync(ResultRow? row)
    {
        Steps.Clear();
        CostLines.Clear();
        GuideSteps.Clear();
        SimulationText = "";
        if (row is null || _lastPrices is null) return;
        var o = row.Option;
        var prices = _lastPrices;

        DetailTitle = o.BuyAttuned ? $"Buy {o.Start.Name} attuned" : $"{o.Start.Name}  →  {TargetLabel(_lastRequest!)}, at level {o.Level}";

        var buyBucket = o.Source == MuleSource.Recipe ? o.Start.RecipeBucket : o.Start.EnhancementBucket;
        var craft = o.Source == MuleSource.Recipe ? prices.Craft(o.Start, o.Level) : null;
        CostLines.Add(new CostLine(o.Source == MuleSource.Recipe ? $"Recipe: {o.Start.Name} (L{o.Level})" : $"Enhancement: {o.Start.Name} ({(o.BuyAttuned ? "attuned" : $"L{o.Level}")})",
            Format.Inf(o.BuyPrice), prices.PriceSource(buyBucket)));
        if (craft is not null)
        {
            CostLines.Add(new CostLine("Crafting fee", Format.Inf(craft.Fee),
                craft.Exact ? $"the game's fee for this recipe at level {o.Level}" : "estimate from Settings (set your Homecoming folder for the exact fee)"));
            CostLines.Add(new CostLine(craft.Exact ? "Salvage this recipe needs:" : "Salvage (estimated by rarity):", ""));
            foreach (var sl in craft.Salvage)
                CostLines.Add(new CostLine($"{sl.Count} × {sl.Name}", Format.Inf(sl.Total),
                    $"{sl.Tier} salvage, {Format.Inf(sl.EachPrice)} each, {prices.PriceSource(sl.Bucket)}", sl.Tier.ToString()));
            CostLines.Add(new CostLine("Salvage total", Format.Inf(craft.SalvageTotal)));
        }
        if (o.ExpectedConverters > 0)
            CostLines.Add(new CostLine($"Converters (expected {Format.Num(o.ExpectedConverters)})", Format.Inf(o.ConverterCost),
                $"{Format.Inf(o.ConverterPrice)} each, {prices.PriceSource(PriceBook.ConverterBucket)}"));
        if (o.FinishingCost > 0)
            CostLines.Add(new CostLine("Catalyst / boosters", Format.Inf(o.FinishingCost),
                $"{(_lastRequest!.Attune ? "catalyst " + Format.Inf(prices.CatalystPrice) : "no catalyst")}, {_lastRequest.Boosters} × booster {Format.Inf(prices.BoosterPrice)}"));
        CostLines.Add(new CostLine("Total expected cost", Format.Inf(o.TotalCost)));
        if (o.ExpectedSale is { } sale)
        {
            CostLines.Add(new CostLine("Expected sale after AH fee", Format.Inf(sale), $"{prices.Settings.AuctionFeePercent:0.#}% fee"));
            CostLines.Add(new CostLine("Expected profit", Format.Inf(o.Profit)));
        }

        var start = o.StartState;
        var (steps, sim) = await Task.Run(() => (PlanDetails.Steps(o.Solution, start), PlanDetails.Simulate(o.Solution, start, 20_000)));
        if (SelectedResult != row) return;
        foreach (var s in steps) Steps.Add(new StepRow(s));
        SimulationText = o.ExpectedConverters == 0
            ? (o.Source == MuleSource.Recipe ? "This recipe is already the target: just craft it." : "This is the target itself: no converting needed.")
            : $"Over 20,000 simulated runs: half finish within {sim.Median} converters, 9 in 10 within {sim.P90}, 99 in 100 within {sim.P99}. Average {Format.Num(sim.MeanConverters)} converters over {Format.Num(sim.AverageConversions)} conversions.";
        foreach (var g in Guide.Build(o, craft, prices, _lastRequest!, sim)) GuideSteps.Add(g);
        AddRiskLines(o, sim, prices);
    }

    /// <summary>What bad luck costs, and for resellers the price they need to break even.</summary>
    private void AddRiskLines(PlanOption o, SimulationSummary sim, PriceBook prices)
    {
        if (o.ExpectedConverters > 0)
        {
            CostLines.Add(new CostLine("If you're unlucky:", ""));
            double At(int converters) => o.MuleCost + converters * o.ConverterPrice + o.FinishingCost;
            CostLines.Add(new CostLine($"1 in 10 runs ({sim.P90} converters)", Format.Inf(At(sim.P90)), "9 in 10 runs cost less than this"));
            CostLines.Add(new CostLine($"1 in 100 runs ({sim.P99} converters)", Format.Inf(At(sim.P99)), "a rare worst case"));
        }
        if (o.ExpectedSale is not null)
        {
            var keep = 1 - prices.Settings.AuctionFeePercent / 100.0;
            if (keep > 0)
                CostLines.Add(new CostLine("Break-even sale price", Format.Inf(o.TotalCost / keep),
                    "list above this to make a profit on an average run, after the AH fee"));
        }
    }

    /// <summary>One line on how the target trades: sales, listings and which way the price is moving.</summary>
    private static string BuildMarketText(PlanRequest req, PriceBook prices)
    {
        var quotes = req.Targets.Select(t => prices.Quote(t.EnhancementBucket)).Where(q => q is not null).Select(q => q!).ToList();
        var parts = new List<string>();
        if (quotes.Count > 0)
        {
            var sold = quotes.Sum(q => q.Sales7d);
            var listed = quotes.Sum(q => q.QtyForSale);
            var counted = quotes.Select(q => q.SupplyObservedUtc).Where(t => t is not null).DefaultIfEmpty(null).Min();
            parts.Add($"Target market: {sold} sold in the last 7 days, {listed} listed" + (counted is null ? "" : $" (counted {Format.Ago(counted)})"));
            var trend = quotes.Where(q => q.Median24h is > 0 && q.Median7d is > 0)
                .Select(q => (q.Median24h!.Value - q.Median7d!.Value) / q.Median7d!.Value).ToList();
            if (trend.Count > 0)
            {
                var t = trend.Average();
                parts.Add(Math.Abs(t) < 0.03 ? "price steady this week"
                    : t > 0 ? $"price up {Format.Pct(t)} today against the 7 day median" : $"price down {Format.Pct(-t)} today against the 7 day median");
            }
            if (listed == 0) parts.Add("none listed, so buying outright means waiting for a seller");
        }
        if (prices.Snapshot is { } snap)
        {
            var age = DateTime.UtcNow - snap.FetchedUtc;
            parts.Add(age.TotalMinutes < 1 ? "AH data just fetched" : $"AH data from {(int)age.TotalMinutes} min ago");
        }
        return parts.Count == 0 ? "" : string.Join(" · ", parts) + ".";
    }

    [RelayCommand]
    private async Task CopyShoppingList()
    {
        if (CopyText is null || CostLines.Count == 0) return;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(DetailTitle).AppendLine();
        foreach (var c in CostLines)
            sb.AppendLine(c.Value.Length == 0 ? c.Label : $"{(c.IsSalvage ? "  " : "")}{c.Label}: {c.Value}");
        sb.AppendLine();
        foreach (var g in GuideSteps)
        {
            sb.AppendLine($"{g.Number}. {g.Title}");
            sb.AppendLine("   " + g.Body.Replace("\n", "\n   "));
        }
        await CopyText(sb.ToString());
        CopyNote = "Copied. Paste it into a note to keep beside the game.";
    }

    partial void OnSelectedResultChanged(ResultRow? oldValue, ResultRow? newValue) => CopyNote = "";

    private void SaveLast(PlanRequest req)
    {
        _svc.Settings.Last = new LastPlan
        {
            SetKey = SelectedSet?.Set.Key,
            Pieces = req.Targets.Select(t => t.BoostKey).ToList(),
            Resell = IsResell,
            Flip = IsFlip,
            Attune = Attune,
            Boosters = (int)Boosters,
            Mules = MuleChoiceIndex,
            MinLevel = req.MinLevel,
            MaxLevel = req.MaxLevel,
        };
        try { _svc.SaveSettings(); } catch (Exception) { /* not worth failing a calculation over */ }
    }

    private void RestoreLast()
    {
        if (_svc.Settings.Last is not { SetKey: { } key } last) return;
        var item = Sets.FirstOrDefault(s => string.Equals(s.Set.Key, key, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        SelectedSet = item;
        if (last.Pieces.Count > 0)
            foreach (var p in Pieces) p.IsSelected = last.Pieces.Contains(p.Piece.BoostKey);
        IsResell = last.Resell && !last.Flip;
        IsFlip = last.Flip;
        IsUse = !last.Resell && !last.Flip;
        Attune = last.Attune;
        Boosters = Attune ? 0 : last.Boosters;
        MuleChoiceIndex = Math.Clamp(last.Mules, 0, 2);
        if (last.MinLevel > 0) MinLevel = Math.Max(last.MinLevel, item.Set.MinLevel);
        if (last.MaxLevel > 0) MaxLevel = Math.Min(last.MaxLevel, item.Set.MaxLevel);
        Status = $"Restored your last target, {item.Name}. Press Calculate for fresh prices.";
    }

    /// <summary>Flip mode: sales history for each ticked piece, and the prices where buying and relisting pays.</summary>
    private async Task CalculateFlipsAsync(List<Piece> targets, CostSettings costs)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true;
        FlipRows.Clear();
        Breakpoints.Clear();
        FlipSummary = FlipAdvice = FlipTitle = "";
        OnPropertyChanged(nameof(HasFlipRows));
        var recipe = FlipWhatIndex == 1;
        try
        {
            var progress = new Progress<string>(s => { if (IsBusy && !ct.IsCancellationRequested) Status = s; });
            var snap = await _svc.Auction.LoadAsync(progress, ct);
            ct.ThrowIfCancellationRequested();
            ShowCoverage(snap);
            var now = DateTime.UtcNow;
            var days = PlanService.WindowDays(costs.PriceWindow);
            Status = $"Reading sales history for {targets.Count} item{(targets.Count == 1 ? "" : "s")}…";
            var rows = new List<FlipRow>();
            foreach (var p in targets)
            {
                var bucket = recipe ? p.RecipeBucket : p.EnhancementBucket;
                var quote = snap.Get(bucket);
                var bars = snap.Market!.Bars(bucket, days, now);
                var a = FlipAnalysis.Analyze(p.Name + (recipe ? " (recipe)" : ""), bucket, bars, quote, costs.AuctionFeePercent, days,
                    snap.Market.Transactions(bucket, days, now));
                rows.Add(new FlipRow(a, p));
            }
            foreach (var r in rows.OrderByDescending(r => r.Analysis.ProfitEach ?? double.MinValue)) FlipRows.Add(r);
            OnPropertyChanged(nameof(HasFlipRows));
            var good = rows.Count(r => r.Analysis.Profitable && r.Analysis.Sold >= 5);
            FlipSummary = $"Prices {PriceBook.WindowLabel(costs.PriceWindow)}, after the {costs.AuctionFeePercent:0.#}% AH fee. "
                          + (good == 0 ? "None of these has a swing big enough to beat the fee right now." : $"{good} of {rows.Count} look worth flipping.")
                          + " On Homecoming every level and attuned or not trade together, so these are the prices for any version.";
            SelectedFlip = FlipRows.FirstOrDefault();
            Status = "Done.";
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled.";
        }
        catch (Exception ex)
        {
            Status = PriceError("Couldn't read sales history: ", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string BuildFlipAdvice(FlipAnalysis a)
    {
        if (!a.HasData) return "No sales in this window. Try a longer one under \"Prices from\".";
        var lines = new List<string>();
        lines.Add($"{a.Sold} sold in this window, about {Format.Num(a.SalesPerDay, a.SalesPerDay < 10 ? "0.0" : "0")} a day. Prices ranged {Format.Inf(a.Low)} to {Format.Inf(a.High)}; half of sales were between {Format.Inf(a.P25)} and {Format.Inf(a.P75)}.");
        if (a.ProfitEach is { } p)
            lines.Add(p > 0
                ? $"The plan: bid {Format.Inf(a.BidAt)} and wait for a seller, then list at {Format.Inf(a.ListAt)}. After the fee you keep {Format.Inf(a.ListAt * a.Keep)}, so about {Format.Inf(p)} profit each ({Format.Pct(a.Margin ?? 0)})."
                : $"Bidding at {Format.Inf(a.BidAt)} and listing at {Format.Inf(a.ListAt)} loses {Format.Inf(-p)} each after the fee. The usual price swing is too small to flip.");
        if (a.MaxBid is { } mb) lines.Add($"Never bid more than {Format.Inf(mb)} if you plan to list at {Format.Inf(a.ListAt)}: above that the fee wipes out the profit.");
        if (a.Trend is { } t && Math.Abs(t) >= 0.05)
            lines.Add(t > 0 ? $"The price has risen about {Format.Pct(t)} over this window. Rising prices help flips but can reverse."
                            : $"The price has fallen about {Format.Pct(-t)} over this window. Falling prices can leave you holding it below what you paid.");
        if (a.Sold < 5) lines.Add("Very few sales, so these numbers are rough and selling may take a long time.");
        else if (a.DaysToClear is { } d && d > 7) lines.Add($"About {a.ListedNow} are listed, roughly {d:0} days of sales. Expect to wait, or list a little lower.");
        lines.Add(a.ListedObservedUtc is { } seen
            ? $"The listing count ({a.ListedNow}) is the tracker's last count, taken {Format.Ago(seen)}. It only counts listings now and then, so the number in game will differ as items sell and new ones go up. Trust the in-game number for what's listed right now."
            : "The listing count comes from the tracker and can lag behind what you see in game.");
        lines.Add("Remember you pay what you bid, so start low and raise your bid slowly.");
        return string.Join("\n\n", lines);
    }
}
