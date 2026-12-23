using System.Windows;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Diagnostics;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Reporting;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Desktop.Infrastructure;

namespace Sims4ModSieve.Desktop.ViewModels;

internal sealed record ConflictViewportCapture(Action<IReadOnlyList<ConflictResultRow>> Restore,
    Func<IReadOnlySet<string>, (ConflictResultRow Row, double Top)?>? VisibleAnchor = null);

public sealed partial class MainWindowViewModel
{
    private ConflictResultSession conflictSession = new();
    private readonly IPackageConflictScanner packageConflictScanner;
    private readonly IResourceContentComparer? resourceContentComparer;
    private readonly IScriptModuleScanner scriptModuleScanner;
    private CancellationTokenSource? conflictCancellation;
    private int conflictGeneration;
    private long conflictRowsRequest;
    private CancellationTokenSource? conflictRowsCancellation;
    private IReadOnlyList<ConflictResultRow> conflictRows = [];
    private int visibleConflictParentCount;
    public Task ConflictRowsRefreshTask { get; private set; } = Task.CompletedTask;
    internal event Func<bool, ConflictViewportCapture?>? ConflictViewportCaptureRequested;
    internal event Func<Action, CancellationToken, Task>? ConflictSearchTransitionRequested;
    internal event Action? ConflictSearchTransitionCanceled;
    internal event Func<IReadOnlyList<ConflictResultRow>, Action, ConflictViewportCapture?, CancellationToken, Task>? ConflictRemovalTransitionRequested;
    private PathSearch pendingConflictSearch = PathSearch.Empty;
    private string conflictSection = "overview";
    private string conflictView = "all";
    private string conflictFilter = "all";
    private string conflictPathQuery = "";
    private readonly HashSet<string> conflictTypes = new(ConflictResultSession.AllConflictTypes, StringComparer.Ordinal);
    private bool showIgnoredConflicts;
    private bool showSelectedConflicts;
    public bool ShowIgnoredConflicts { get => showIgnoredConflicts; set { showIgnoredConflicts = value; OnPropertyChanged(); RefreshConflictFilterChoices(); if (IsConflictComplete) QueueConflictRowsRefresh(); } }
    public bool ShowSelectedConflicts
    {
        get => showSelectedConflicts;
        set
        {
            if (!SetProperty(ref showSelectedConflicts, value)) return;
            RefreshConflictFilterChoices();
            if (IsConflictComplete) QueueConflictRowsRefresh();
        }
    }
    public bool IncludeConflictOverrides { get => conflictTypes.Contains("override"); set => SetConflictType("override", value); }
    public bool IncludeConflictCollections { get => conflictTypes.Contains("collection"); set => SetConflictType("collection", value); }
    public bool IncludeConflictSuspected { get => conflictTypes.Contains("suspected"); set => SetConflictType("suspected", value); }
    public bool IncludeConflictDuplicates { get => conflictTypes.Contains("duplicates"); set => SetConflictType("duplicates", value); }
    private void SetConflictType(string type, bool value)
    {
        if (value) conflictTypes.Add(type); else conflictTypes.Remove(type);
        if (value && conflictView == "none") conflictView = "all";
        if (conflictTypes.Count == 0) conflictView = "none";
        OnPropertyChanged(nameof(ConflictView));
        RefreshConflictFilterChoices();
        if (IsConflictComplete) QueueConflictRowsRefresh();
    }
    private string conflictStatus = UiText.Conflict_NotScanned;
    private string conflictPhase = string.Empty;
    private string conflictRunState = "initial";
    private int conflictCompleted;
    // 进度条上限：总数未知或为零时固定为 1，不代表真实总数。
    private int conflictProgressMaximum = 1;
    private int? conflictProgressTotal;
    private bool conflictIndeterminate = true;

    public RelayCommand OpenConflictSectionCommand { get; private set; } = null!;
    public RelayCommand ConflictBackCommand { get; private set; } = null!;
    public RelayCommand SelectConflictViewCommand { get; private set; } = null!;
    public RelayCommand SelectConflictFilterCommand { get; private set; } = null!;
    public AsyncRelayCommand StartConflictScanCommand { get; private set; } = null!;
    public RelayCommand ToggleConflictExpandedCommand { get; private set; } = null!;
    public RelayCommand ToggleAllConflictGroupsCommand { get; private set; } = null!;
    public RelayCommand CancelConflictScanCommand { get; private set; } = null!;

    public string ConflictSection => conflictSection;
    public bool IsConflictOverview => IsConflictVisible && conflictSection == "overview";
    public bool IsConflictBasic => IsConflictVisible && conflictSection == "basic";
    public bool IsConflictUnavailable => IsConflictVisible && conflictSection is "logs" or "bisect";
    public string ConflictUnavailableTitle => conflictSection switch
    {
        "logs" => UiText.Conflict_LogAnalysis,
        _ => UiText.Conflict_BinarySearch,
    };
    public string ConflictView => conflictView;
    public string ConflictFilter => conflictFilter;
    public bool IncludeAllConflictStates { get => conflictFilter == "all"; set => SelectConflictFilter(value ? "all" : string.Empty); }
    public bool IncludeAllConflictTypes { get => conflictView == "all" && conflictTypes.Count == ConflictResultSession.AllConflictTypes.Length; set { conflictTypes.Clear(); if (value) conflictTypes.UnionWith(ConflictResultSession.AllConflictTypes); SelectConflictView(value ? "all" : "none"); } }
    public bool IncludeConflictResources
    {
        get => (conflictView is "all" or "resources") && conflictTypes.Any(type => type is "override" or "collection" or "suspected" or "duplicates");
        set
        {
            foreach (var type in new[] { "override", "collection", "suspected", "duplicates" })
                if (value) conflictTypes.Add(type); else conflictTypes.Remove(type);
            SelectConflictView(conflictTypes.Count == 0 ? "none" : "all");
        }
    }
    public bool IncludeConflictScriptConflicts { get => conflictTypes.Contains("script-conflict"); set => SetConflictType("script-conflict", value); }
    public bool IncludeConflictScriptDuplicates { get => conflictTypes.Contains("script-duplicate"); set => SetConflictType("script-duplicate", value); }
    public bool IncludeConflictScripts
    {
        get => (conflictView is "all" or "scripts") && (IncludeConflictScriptConflicts || IncludeConflictScriptDuplicates);
        set { SetConflictType("script-conflict", value); SetConflictType("script-duplicate", value); }
    }
    public bool IncludeConflictNeedsReview { get => HasConflictFilter("different"); set => SetConflictFilterChoice("different", value); }
    public bool IncludeConflictCanOrganize { get => HasConflictFilter("same"); set => SetConflictFilterChoice("same", value); }
    public bool IncludeConflictIncomplete { get => HasConflictFilter("incomplete"); set => SetConflictFilterChoice("incomplete", value); }
    public bool HasActiveConflictFilter => conflictView != "all" || conflictFilter != "all" || conflictTypes.Count != ConflictResultSession.AllConflictTypes.Length || showIgnoredConflicts || showSelectedConflicts;
    public bool IsAllFilterSelected => conflictFilter == "all";
    public bool IsDifferentFilterSelected => conflictFilter == "different";
    public bool IsSameFilterSelected => conflictFilter == "same";
    public bool IsIncompleteFilterSelected => conflictFilter == "incomplete";
    public string ConflictStatus => conflictProgressTotal is > 0 ? conflictStatus.TrimEnd('…') : conflictStatus;
    public string ConflictPhase => conflictPhase;
    public string ConflictProgressText => conflictProgressTotal is { } total && total > 0 ? string.Format(UiText.Conflict_ProgressCount, conflictCompleted, total) : string.Empty;
    public string ConflictRunState => conflictRunState;
    public bool IsConflictScanning => conflictRunState == "scanning";
    public bool IsConflictNotScanning => !IsConflictScanning;
    public bool IsConflictComplete => conflictRunState == "complete";
    public bool ShowConflictPlaceholder => IsConflictBasic && !IsConflictComplete;
    public bool HasConflictProblems => conflictSession.Problems.Count > 0 || conflictSession.RangeProblems.Count > 0;
    public bool ShowConflictWarning => IsConflictComplete && !HasConflictMatches && !HasConflictProblems;
    public bool HasConflictMatches => conflictSession.Cards.Count > 0;
    internal IReadOnlyList<ConflictCard> ConflictCards => conflictSession.Cards;
    public IReadOnlyList<PackageConflictPairSummary> ConflictResources => conflictSession.Resources;
    public IReadOnlyList<ScriptConflictPairSummary> ConflictScripts => conflictSession.Scripts;
    public IReadOnlyList<ConflictProblemRow> ConflictProblems => conflictSession.Problems;
    public IReadOnlyList<ConflictRangeProblem> ConflictRangeProblems => conflictSession.RangeProblems;
    public IReadOnlyList<ConflictResultRow> ConflictRows => conflictRows;
    public int VisibleConflictParentCount => visibleConflictParentCount;
    public string ConflictPathQuery
    {
        get => conflictPathQuery;
        set => SetConflictPathQuery(value, submitted: false);
    }

    internal void SubmitConflictSearch(string query) => SetConflictPathQuery(query, submitted: true);

    private void SetConflictPathQuery(string query, bool submitted)
    {
        var changed = SetProperty(ref conflictPathQuery, query, nameof(ConflictPathQuery));
        if (!changed && !submitted) return;
        if (changed) pendingConflictSearch = new(query);
        if (!IsConflictComplete) { ApplyConflictSearch(pendingConflictSearch); return; }

        if (!changed && ReferenceEquals(ConflictSearch, pendingConflictSearch) && ConflictRowsRefreshTask.IsCompleted)
        {
            if (ConflictSearchTransitionRequested is { } transition) ConflictRowsRefreshTask = transition(() => { }, default);
            return;
        }
        QueueConflictRowsRefresh(animateSearch: submitted);
    }
    public PathSearch ConflictSearch { get; private set; } = PathSearch.Empty;
    private void ApplyConflictSearch(PathSearch search)
    {
        if (ReferenceEquals(ConflictSearch, search)) return;
        ConflictSearch = search;
        OnPropertyChanged(nameof(ConflictSearch));
    }
    public string ConflictSearchStatus => ConflictSearch.IsActive ? string.Format(UiText.Conflict_FoundGroups, visibleConflictParentCount) : "";
    public bool ShowCollapseAllConflictIcon => conflictRows.Any(row => row.IsCardStart && row.IsExpandable)
        && conflictRows.Where(row => row.IsCardStart && row.IsExpandable).All(row => row.IsExpanded);
    public bool ShowExpandAllConflictIcon => !ShowCollapseAllConflictIcon;
    public string ConflictExpandCollapseToolTip => ShowCollapseAllConflictIcon ? UiText.Conflict_CollapseAll : UiText.Conflict_ExpandAll;
    public bool ShowEmptyConflictRows => IsConflictBasic && IsConflictComplete && visibleConflictParentCount == 0;
    private bool NoConflictModFiles => IsConflictComplete && !HasConflictMatches && !HasConflictProblems
        && conflictSession.PackageReport?.DiscoveredPackageCount == 0 && conflictSession.ScriptReport?.DiscoveredArchiveCount == 0;
    public string EmptyConflictText => ConflictSearch.IsActive ? UiText.Conflict_SearchNoMatch
        : HasActiveConflictFilter ? UiText.Conflict_FilterNoMatch
        : NoConflictModFiles ? UiText.Conflict_NoModFiles : UiText.Conflict_NoConflictFound;
    public int ConflictCompleted => conflictCompleted;
    public int ConflictProgressMaximum => conflictProgressMaximum;
    public bool ConflictIndeterminate => conflictIndeterminate;

    private void InitializeConflict()
    {
        InitializeHealth();
        InitializeConflictActions();
        InitializeConflictSelection();
        OpenConflictSectionCommand = new RelayCommand(section => SelectConflictSection(section as string), _ => !IsBusy);
        ConflictBackCommand = new RelayCommand(_ => SelectConflictSection("overview"), _ => !IsBusy);
        SelectConflictViewCommand = new RelayCommand(view => SelectConflictView(view as string));
        SelectConflictFilterCommand = new RelayCommand(filter => SelectConflictFilter(filter as string));
        ToggleConflictExpandedCommand = new RelayCommand(value =>
        {
            if (value is ConflictResultRow row) ToggleConflictExpanded(row);
        });
        ToggleAllConflictGroupsCommand = new RelayCommand(_ =>
        {
            var restoreViewport = ConflictViewportCaptureRequested?.Invoke(true);
            conflictSession.ToggleAllGroups(conflictRows);
            ConflictRowsRefreshTask = RefreshConflictRowsAsync(restoreViewport?.Restore);
        }, _ => !IsBusy && IsConflictComplete && conflictRows.Any(row => row.IsCardStart && row.IsExpandable));
        StartConflictScanCommand = new AsyncRelayCommand(StartConflictScanAsync,
            exception => ReportConflictFailure(exception), () => !IsBusy && ConflictSources.Any(source => source.IsEnabled));
        CancelConflictScanCommand = new RelayCommand(_ => conflictCancellation?.Cancel(), _ => IsConflictScanning);
    }

    private void ShowConflict()
    {
        IsSettingsVisible = false;
        RefreshAvailability();
        IsHomeVisible = false;
        IsScannerVisible = false;
        IsConflictVisible = true;
    }

    private void SelectConflictSection(string? section)
    {
        if (section is not ("overview" or "basic" or "logs" or "health" or "bisect")) return;
        conflictSection = section;
        OnPropertyChanged(nameof(ConflictSection));
        RefreshConflictVisibility();
    }

    private void RefreshConflictVisibility()
    {
        RefreshHealthResults();
        OnPropertiesChanged(nameof(IsConflictOverview), nameof(IsConflictBasic), nameof(IsConflictUnavailable),
            nameof(ConflictUnavailableTitle), nameof(ShowEmptyConflictRows), nameof(EmptyConflictText),
            nameof(ShowConflictPlaceholder));
    }

    private void SelectConflictView(string? view)
    {
        if (view is not ("all" or "resources" or "scripts" or "problems" or "none")) return;
        conflictView = view;
        if (IsConflictComplete) QueueConflictRowsRefresh();
        OnPropertyChanged(nameof(ConflictView));
        RefreshConflictFilterChoices();
        RefreshConflictVisibility();
    }

    private void SelectConflictFilter(string? filter)
    {
        if (filter is null) return;
        conflictFilter = filter;
        NotifyConflictFilterChanged();
        RefreshConflictFilterChoices();
        if (IsConflictComplete) QueueConflictRowsRefresh();
    }

    private void NotifyConflictFilterChanged() => OnPropertiesChanged(nameof(ConflictFilter),
        nameof(IsAllFilterSelected), nameof(IsDifferentFilterSelected),
        nameof(IsSameFilterSelected), nameof(IsIncompleteFilterSelected));

    private bool HasConflictFilter(string choice) => conflictFilter == "all" || conflictFilter.Split(',').Contains(choice, StringComparer.Ordinal);

    private void SetConflictFilterChoice(string choice, bool included)
    {
        var choices = new[] { "different", "same", "incomplete" }.Where(item => item == choice ? included : HasConflictFilter(item)).ToArray();
        SelectConflictFilter(choices.Length == 3 ? "all" : string.Join(',', choices));
    }

    private void RefreshConflictFilterChoices()
    {
        OnPropertiesChanged(nameof(IncludeConflictResources), nameof(IncludeConflictScripts),
            nameof(IncludeConflictNeedsReview), nameof(IncludeConflictCanOrganize), nameof(IncludeConflictIncomplete),
            nameof(IncludeAllConflictStates), nameof(IncludeAllConflictTypes),
            nameof(IncludeConflictOverrides), nameof(IncludeConflictCollections), nameof(IncludeConflictSuspected),
            nameof(IncludeConflictDuplicates), nameof(IncludeConflictScriptConflicts), nameof(IncludeConflictScriptDuplicates),
            nameof(ShowIgnoredConflicts), nameof(ShowSelectedConflicts), nameof(HasActiveConflictFilter),
            nameof(EmptyConflictText));
    }

    internal void ToggleConflictExpanded(ConflictResultRow row, Action<IReadOnlyList<ConflictResultRow>>? afterPublish = null)
    {
        if (!row.IsExpandable || !IsConflictComplete) return;
        conflictSession.ToggleExpanded(row.Key);
        ConflictRowsRefreshTask = RefreshConflictRowsAsync(afterPublish: afterPublish);
    }

    private void QueueConflictRowsRefresh(bool animateSearch = false, bool animateRemoval = false)
    {
        if (!animateSearch) ConflictSearchTransitionCanceled?.Invoke();
        ConflictRowsRefreshTask = RefreshConflictRowsAsync(animateSearch: animateSearch, animateRemoval: animateRemoval);
    }

    private async Task RefreshConflictRowsAsync(Action<IReadOnlyList<ConflictResultRow>>? restoreViewport = null,
        bool animateSearch = false, bool animateRemoval = false, ConflictViewportCapture? removalViewport = null,
        Action<IReadOnlyList<ConflictResultRow>>? afterPublish = null)
    {
        var session = conflictSession;
        var request = ++conflictRowsRequest;
        conflictRowsCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        conflictRowsCancellation = cancellation;
        var view = conflictView;
        var filter = conflictFilter;
        var search = pendingConflictSearch;
        var expanded = session.GetExpandedKeysSnapshot();
        var snapshot = session.ProjectionSnapshot();
        var types = new HashSet<string>(conflictTypes, StringComparer.Ordinal);
        var showIgnored = showIgnoredConflicts;
        var selectedPaths = showSelectedConflicts ? new HashSet<string>(conflictSelectedPaths, StringComparer.OrdinalIgnoreCase) : null;
        try
        {
            var projection = await Task.Run(() =>
            {
                var rows = snapshot.BuildVisibleRows(view, filter, expanded, cancellation.Token, showIgnored, types, selectedPaths, search);
                return (Rows: rows, ParentCount: rows.Count(row => row.Depth == 0));
            }, cancellation.Token);
            if (!ReferenceEquals(session, conflictSession) || request != conflictRowsRequest || !IsConflictComplete) return;
            void Apply()
            {
                if (cancellation.IsCancellationRequested || !ReferenceEquals(session, conflictSession) || request != conflictRowsRequest || !IsConflictComplete) return;
                ApplyConflictSearch(search);
                var publishedRows = PublishConflictRows(projection.Rows, projection.ParentCount, restoreViewport);
                afterPublish?.Invoke(publishedRows);
            }
            if (animateRemoval && ConflictRemovalTransitionRequested is { } remove)
                await remove(projection.Rows, Apply, removalViewport, cancellation.Token);
            else if (animateSearch && ConflictSearchTransitionRequested is { } searchTransition)
                await searchTransition(Apply, cancellation.Token);
            else Apply();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!ReferenceEquals(session, conflictSession) || request != conflictRowsRequest) return;
            conflictPhase = UiText.Conflict_ResultsNotShown;
            OnPropertyChanged(nameof(ConflictPhase));
        }
        finally
        {
            if (ReferenceEquals(conflictRowsCancellation, cancellation)) conflictRowsCancellation = null;
        }
    }

    private IReadOnlyList<ConflictResultRow> PublishConflictRows(IReadOnlyList<ConflictResultRow> rows, int parentCount,
        Action<IReadOnlyList<ConflictResultRow>>? restoreViewport = null)
    {
        var disabledByPath = SieveDisabledRecords.ToDictionary(record => record.OriginalPath, StringComparer.OrdinalIgnoreCase);
        bool IsDisabled(ConflictFile? file) => file?.Stamp is { } stamp
            && disabledByPath.TryGetValue(file.Path, out var record)
            && MatchesDisabledStamp(record, stamp.Length, stamp.LastWriteTimeUtc, stamp.Identity);
        var countsByKey = conflictSession.Cards.Select(card => (Card: card, Disabled: card.Files.Count(IsDisabled)))
            .Where(item => item.Disabled > 0).ToDictionary(item => item.Card.Key, item =>
            {
                var ignored = item.Card.Files.Count(file => conflictSession.IsFileIgnored(file.Path));
                return string.Format(UiText.Conflict_FileAndDisabledCount, item.Card.Files.Count, item.Disabled) + (ignored > 0 ? string.Format(UiText.Conflict_IgnoredCountSuffix, ignored) : "");
            });
        var publishedRows = rows.Select(row => row with
        {
            ShowScanLinkTarget = row.LinkTarget is { } target && CanAddLinkTarget(target, ConflictSources),
            IsDisabled = IsDisabled(row.File),
            FileCountText = row.IsCardStart && countsByKey.TryGetValue(row.Key, out var counts) ? counts : row.FileCountText,
            Selection = new ConflictSelectionCell
            {
                IsSelected = row.Kind == ConflictRowKind.File && row.File is { Stamp: not null } file
                    ? conflictSelectedPaths.Contains(file.Path)
                    : row.IsCardStart && row.Kind != ConflictRowKind.Problem ? ConflictGroupSelection(row) : row.Selection.IsSelected,
            },
        }).ToArray();
        restoreViewport?.Invoke(publishedRows);
        conflictRows = publishedRows;
        visibleConflictParentCount = parentCount;
        OnPropertiesChanged(nameof(ConflictRows), nameof(VisibleConflictParentCount), nameof(ConflictSearchStatus),
            nameof(ShowEmptyConflictRows), nameof(EmptyConflictText), nameof(ShowCollapseAllConflictIcon),
            nameof(ShowExpandAllConflictIcon), nameof(ConflictExpandCollapseToolTip));
        ToggleAllConflictGroupsCommand?.RaiseCanExecuteChanged();
        return publishedRows;
    }

    private void ResetConflictSession()
    {
        ResetHealthSession();
        ClearConflictFileActionHistory();
        ConflictRelationships = null;
        conflictTypes.Clear();
        conflictTypes.UnionWith(ConflictResultSession.AllConflictTypes);
        showIgnoredConflicts = false;
        showSelectedConflicts = false;
        conflictGeneration++;
        conflictCancellation?.Cancel();
        conflictRowsRequest++;
        conflictRowsCancellation?.Cancel();
        // 正在投影的旧会话保持只读，清空来源或重扫直接替换身份。
        conflictSession = new();
        conflictSession.SetIgnoredFiles(ignoredRecords.Select(record => record.Path));
        IsConflictMultiSelect = false;
        conflictPathQuery = "";
        ConflictSearch = pendingConflictSearch = PathSearch.Empty;
        OnPropertiesChanged(nameof(ConflictPathQuery), nameof(ConflictSearch));
        PublishConflictRows([], 0);
        conflictView = "all";
        conflictFilter = "all";
        conflictRunState = "initial";
        conflictStatus = UiText.Conflict_NotScanned;
        conflictPhase = string.Empty;
        ResetConflictProgress();
        OnPropertyChanged(nameof(ConflictView));
        NotifyConflictFilterChanged();
        RefreshConflictFilterChoices();
        RefreshConflictVisibility();
        RefreshConflictResults();
    }

    private void RefreshConflictResults()
    {
        RefreshHealthResults();
        OnPropertiesChanged(nameof(ConflictRunState), nameof(ConflictStatus), nameof(ConflictPhase),
            nameof(IsConflictScanning), nameof(IsConflictComplete), nameof(HasConflictProblems),
            nameof(ShowConflictWarning), nameof(IsConflictNotScanning),
            nameof(HasConflictMatches), nameof(ConflictResources), nameof(ConflictScripts),
            nameof(ConflictProblems), nameof(ConflictRangeProblems), nameof(ConflictRows),
            nameof(VisibleConflictParentCount), nameof(ConflictCompleted), nameof(ConflictProgressMaximum),
            nameof(ConflictProgressText), nameof(ConflictIndeterminate),
            nameof(ShowEmptyConflictRows), nameof(EmptyConflictText), nameof(ShowConflictPlaceholder));
        RaiseCanExecuteChanged(StartConflictScanCommand);
        RaiseCanExecuteChanged(CancelConflictScanCommand);
    }

    private void ResetConflictProgress(bool notify = false)
    {
        conflictCompleted = 0;
        conflictProgressMaximum = 1;
        conflictProgressTotal = null;
        conflictIndeterminate = true;
        if (notify) OnPropertiesChanged(nameof(ConflictCompleted), nameof(ConflictProgressMaximum),
            nameof(ConflictProgressText), nameof(ConflictIndeterminate),
            nameof(ConflictWorkProgressText), nameof(ConflictWorkIndeterminate));
    }

    private async Task StartConflictScanAsync()
    {
        var sources = ConflictSources.Where(source => source.IsEnabled)
            .Select((source, index) => new ScanSource(source.Path, source.Path, true, index, source.Name)).ToArray();
        using var performance = ScanPerformance.Start("冲突检测");
        var timingOutcome = "未完成";
        ScanPerformance.Stage? renderingTiming = null;
        ResetConflictSession();
        var healthForScan = healthSession;
        healthForScan.CaptureSources(sources.Select(source => source.Path));
        healthForScan.State = HealthRunState.Scanning;
        healthForScan.Status = UiText.Conflict_HealthCheckingWithBasic;
        var generation = conflictGeneration;
        var scanningSession = conflictSession;
        var initialRequest = ++conflictRowsRequest;
        using var cancellation = new CancellationTokenSource();
        conflictCancellation = cancellation;
        conflictRunState = "scanning";
        conflictStatus = UiText.Conflict_FindingPackages;
        IsBusy = true;
        RefreshConflictResults();
        var activeStage = 0;
        var reportedStage = -1;

        void Report(int stage, string phase, int completed, int? total)
        {
            void Apply()
            {
                if (generation != conflictGeneration || conflictRunState != "scanning"
                    || stage != Volatile.Read(ref activeStage)) return;
                ApplyConflictProgress(stage, phase, completed, total, ref reportedStage);
            }
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(Apply);
            else Apply();
        }

        var packageProgress = new Progress<PackageConflictScanProgress>(p => Report(0,
            p.Phase == PackageConflictScanPhase.Discovering ? UiText.Conflict_FindingResources : UiText.Conflict_ReadingResourceIndex, p.CompletedItems, p.TotalItems));
        var contentProgress = new Progress<ResourceContentComparisonProgress>(p => Report(1, UiText.Conflict_ComparingResources, p.CompletedResources,
            p.Phase == ResourceContentComparisonPhase.ReadingContents ? p.TotalResources : null));
        var scriptProgress = new Progress<ScriptModuleScanProgress>(p => Report(2,
            p.Phase == ScriptModuleScanPhase.Discovering ? UiText.Conflict_FindingScripts : UiText.Conflict_ComparingScripts, p.CompletedItems, p.TotalItems));

        var storage = new WindowsStorageProfile();
        var scanOptions = new ConflictScanOptions(DuplicateHashConcurrency, storage);
        var modsRoot = ModsRoot;
        var externalDisabledPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicateInput = new DuplicateRunInput(sources.Select(source => new DuplicateRunSource(source.Path, source.Label ?? source.Path)).ToArray(), modsRoot)
        {
            HashConcurrency = scanOptions.Concurrency,
            StorageProfile = storage,
            ObserveFile = modsRoot is null ? null : path => ObserveExternalDisabled(path, externalDisabledPaths),
        };
        var duplicateProgress = new Progress<DuplicateScanProgress>(p => Report(3, UiText.Conflict_VerifyingFileContents, p.CompletedItems, p.TotalItems));
        var initialView = conflictView;
        var initialFilter = conflictFilter;
        var initialTypes = new HashSet<string>(conflictTypes, StringComparer.Ordinal);
        var initialShowIgnored = showIgnoredConflicts;
        try
        {
            await RefreshAvailabilityAsync(cancellation.Token);
            using var cache = await OpenScanCacheAsync();
            var results = await Task.Run(async () =>
            {
                using var discovery = new ScanDiscovery();
                var packages = await packageConflictScanner.ScanAsync(new(sources) { Options = scanOptions, CollectHealthData = true, Discovery = discovery }, packageProgress, cancellation.Token);
                Task<(ResourceContentComparisonReport, ScriptModuleScanReport, DuplicateReport)> ReadEvidenceAsync(
                    IStableFileHasher? fileHasher, IResourceContentHasher contentHasher) =>
                    ScanConflictEvidenceAsync(packages, sources, scanOptions, duplicateInput with { Discovery = discovery }, cache, fileHasher, contentHasher,
                        contentProgress, scriptProgress, duplicateProgress, stage => Volatile.Write(ref activeStage, stage), cancellation);

                var contentHasher = Sims4ModSieve.Packages.DbpfResourceContentHasher.CreateDefault();
                var (contents, scripts, duplicates) = cache is null
                    ? await ReadEvidenceAsync(null, contentHasher) : await cache.RunAsync(contentHasher, ReadEvidenceAsync, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                Volatile.Write(ref activeStage, 4);
                Report(4, UiText.Conflict_OrganizingGroups, 0, null);
                return BuildConflictScanResults(packages, contents, scripts, duplicates, sources, modsRoot, performance,
                    initialView, initialFilter, initialShowIgnored, initialTypes, cancellation.Token);
            }, cancellation.Token);
            if (generation != conflictGeneration) return;
            cancellation.Token.ThrowIfCancellationRequested();
            // 扫描期间发生的视图请求也在发布前完成，统一发布完整会话。
            var finalView = results.View == "problems" ? "problems" : conflictView;
            var finalFilter = conflictFilter;
            var initialRows = results.Rows;
            var parentCount = results.ParentCount;
            while (finalView != results.View || finalFilter != initialFilter || !conflictTypes.SetEquals(initialTypes) || showIgnoredConflicts != initialShowIgnored)
            {
                using var projectionTiming = ScanPerformance.Measure("界面 · 同步扫描期间的筛选");
                var viewSnapshot = finalView;
                var filterSnapshot = finalFilter;
                var typesSnapshot = new HashSet<string>(conflictTypes, StringComparer.Ordinal);
                var ignoredSnapshot = showIgnoredConflicts;
                var expandedSnapshot = results.Session.GetExpandedKeysSnapshot();
                var projection = await ProjectConflictScanRowsAsync(results.Session, viewSnapshot, filterSnapshot,
                    expandedSnapshot, ignoredSnapshot, typesSnapshot, cancellation.Token);
                initialRows = projection.Rows;
                if (projectionTiming is not null) projectionTiming.ResultItems = initialRows.Count;
                parentCount = projection.ParentCount;
                if (generation != conflictGeneration) return;
                if ((results.View == "problems" || finalView == conflictView) && finalFilter == conflictFilter
                    && conflictTypes.SetEquals(typesSnapshot) && showIgnoredConflicts == ignoredSnapshot) break;
                finalView = conflictView;
                finalFilter = conflictFilter;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (generation != conflictGeneration || initialRequest != conflictRowsRequest
                || !ReferenceEquals(scanningSession, conflictSession)) return;
            renderingTiming = BeginResultRenderingTiming();
            PublishConflictScanResults(results.Session, finalView, initialRows, parentCount, healthForScan, results.Health,
                renderingTiming, performance);
            timingOutcome = "完成";
            await RegisterExternalDisabledAsync(modsRoot, sources.Select(source => source.Path), externalDisabledPaths, cancellation.Token);
            await CommitScanCacheAsync(cache, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            timingOutcome = "已取消";
            if (generation != conflictGeneration) return;
            conflictRunState = "cancelled";
            conflictStatus = UiText.Conflict_ScanCancelled;
            ResetConflictProgress(notify: true);
            conflictPhase = UiText.Conflict_AnalysisIncomplete;
        }
        catch (ConflictGroupingTooLargeException exception)
        {
            timingOutcome = "未完成";
            if (generation != conflictGeneration) return;
            ReportConflictFailure(exception);
            if (fileActionDialogs.ShowConflictGroupingWarning(exception.Size)
                && exception.Size.Reason == "duplicate-copies")
                ShowScanner();
        }
        catch (Exception exception)
        {
            timingOutcome = "失败";
            if (generation != conflictGeneration) return;
            ReportConflictFailure(exception);
        }
        finally
        {
            if (ReferenceEquals(conflictCancellation, cancellation))
            {
                if (ReferenceEquals(healthForScan, healthSession) && healthForScan.State == HealthRunState.Scanning)
                {
                    healthForScan.State = cancellation.IsCancellationRequested ? HealthRunState.Cancelled : HealthRunState.Failed;
                    healthForScan.Status = cancellation.IsCancellationRequested ? UiText.Conflict_HealthCheckCancelled : UiText.Conflict_HealthCheckFailed;
                    RefreshHealthResults();
                }
                conflictCancellation = null;
                IsBusy = false;
                RefreshConflictResults();
            }
            await FinishScanTimingAsync(performance, timingOutcome, renderingTiming, storage);
        }
    }

    private void ApplyConflictProgress(int stage, string phase, int completed, int? total, ref int reportedStage)
    {
        // 进入新阶段先清掉上一阶段的数字，总数未知时只留阶段名称。
        if (stage != reportedStage)
        {
            reportedStage = stage;
            ResetConflictProgress(notify: true);
        }
        conflictStatus = phase;
        var safeTotal = total is > 0 ? total.Value : 0;
        conflictProgressTotal = total is > 0 ? total : null;
        conflictProgressMaximum = Math.Max(1, safeTotal);
        conflictCompleted = Math.Min(completed, safeTotal);
        conflictIndeterminate = total is null or <= 0;
        OnPropertiesChanged(nameof(ConflictStatus), nameof(ConflictWorkStatus), nameof(ConflictCompleted),
            nameof(ConflictProgressMaximum), nameof(ConflictProgressText), nameof(ConflictIndeterminate),
            nameof(ConflictWorkProgressText), nameof(ConflictWorkIndeterminate));
    }

    private async Task<(ResourceContentComparisonReport, ScriptModuleScanReport, DuplicateReport)> ScanConflictEvidenceAsync(
        PackageConflictScanReport packages, IReadOnlyList<ScanSource> sources, ConflictScanOptions scanOptions,
        DuplicateRunInput duplicateInput, CachingStableFileHasher? cache, IStableFileHasher? fileHasher, IResourceContentHasher contentHasher,
        IProgress<ResourceContentComparisonProgress> contentProgress, IProgress<ScriptModuleScanProgress> scriptProgress,
        IProgress<DuplicateScanProgress> duplicateProgress, Action<int> setStage, CancellationTokenSource cancellation)
    {
        cancellation.Token.ThrowIfCancellationRequested();
        setStage(1);
        var comparer = resourceContentComparer ?? new ResourceContentComparer(contentHasher);
        var contents = await comparer.CompareAsync(new(packages.Candidates) { Options = scanOptions }, contentProgress, cancellation.Token);
        cancellation.Token.ThrowIfCancellationRequested();
        setStage(2);
        var scripts = await scriptModuleScanner.ScanAsync(new(sources) { Discovery = duplicateInput.Discovery }, scriptProgress, cancellation.Token);
        cancellation.Token.ThrowIfCancellationRequested();
        setStage(3);
        var duplicates = await duplicateRunService.RunAsync(
            duplicateInput with { FileHasher = fileHasher, Coverage = cache?.Coverage }, duplicateProgress, cancellation.Token);
        return (contents, scripts, duplicates);
    }

    private (ConflictResultSession Session, IReadOnlyList<ConflictResultRow> Rows, int ParentCount, string View, HealthCheckReport Health)
        BuildConflictScanResults(PackageConflictScanReport packages, ResourceContentComparisonReport contents,
            ScriptModuleScanReport scripts, DuplicateReport duplicates, IReadOnlyList<ScanSource> sources, string? modsRoot,
            ScanPerformance performance, string view, string initialFilter, bool initialShowIgnored, IReadOnlySet<string> initialTypes,
            CancellationToken token)
    {
        using var sessionTiming = ScanPerformance.Measure("界面 · 生成冲突会话和结果行");
        var mapped = new ConflictResultSession();
        mapped.Replace(packages, contents, scripts, token, duplicates, conflictGroupingMemoryBudgetBytes);
        mapped.SetIgnoredFiles(ignoredRecords.Select(record => record.Path));
        token.ThrowIfCancellationRequested();
        var rows = mapped.BuildVisibleRows(view, initialFilter, mapped.GetExpandedKeysSnapshot(), token, initialShowIgnored, initialTypes);
        if (sessionTiming is not null)
        {
            sessionTiming.Files = duplicates.DiscoveredFileCount;
            sessionTiming.Bytes = performance.Stages.LastOrDefault(stage => stage.Name == "整文件核对 · 枚举目录和文件信息")?.Bytes ?? 0;
            sessionTiming.Entries = packages.ResourceInventories.Sum(inventory => (long)inventory.ResourceCount);
            sessionTiming.ResultItems = rows.Count;
        }
        var health = CreateHealthReport(packages, scripts, sources, modsRoot, token);
        return (Session: mapped, Rows: rows, ParentCount: rows.Count(row => row.Depth == 0), View: view, Health: health);
    }

    private static Task<(IReadOnlyList<ConflictResultRow> Rows, int ParentCount)> ProjectConflictScanRowsAsync(
        ConflictResultSession session, string view, string filter, IReadOnlySet<string> expanded,
        bool showIgnored, IReadOnlySet<string> types, CancellationToken token) =>
        Task.Run(() =>
        {
            var rows = session.BuildVisibleRows(view, filter, expanded, token, showIgnored, types);
            return (Rows: rows, ParentCount: rows.Count(row => row.Depth == 0));
        }, token);

    private void PublishConflictScanResults(ConflictResultSession session, string finalView,
        IReadOnlyList<ConflictResultRow> initialRows, int parentCount, HealthResultSession healthForScan,
        HealthCheckReport health, ScanPerformance.Stage? renderingTiming, ScanPerformance performance)
    {
        if (renderingTiming is not null)
        {
            var sessionTiming = performance.Stages.LastOrDefault(stage => stage.Name == "界面 · 生成冲突会话和结果行");
            renderingTiming.Files = sessionTiming?.Files ?? 0;
            renderingTiming.Bytes = sessionTiming?.Bytes ?? 0;
            renderingTiming.Entries = sessionTiming?.Entries ?? 0;
            renderingTiming.ResultItems = initialRows.Count;
        }
        conflictSession = session;
        conflictView = finalView;
        OnPropertyChanged(nameof(ConflictView));
        PublishConflictRows(initialRows, parentCount);
        conflictRunState = "complete";
        PublishHealthReport(healthForScan, health);
        conflictStatus = NoConflictModFiles ? UiText.Conflict_NoModFiles
            : HasConflictMatches ? UiText.Conflict_ScanComplete : HasConflictProblems ? UiText.Conflict_ScanCompleteWithProblems : UiText.Conflict_NoConflictFound;
        ResetConflictProgress(notify: true);
        conflictPhase = HasConflictProblems
            ? string.Format(UiText.Conflict_ProblemCounts, conflictSession.Problems.Count, conflictSession.RangeProblems.Count)
            : string.Empty;
        RefreshConflictVisibility();
    }

    private void ReportConflictFailure(Exception exception)
    {
        conflictRunState = "failed";
        conflictStatus = exception is ConflictGroupingTooLargeException ? UiText.Conflict_ScanTooLarge : UiText.Conflict_ScanFailed;
        conflictPhase = exception switch
        {
            ConflictGroupingTooLargeException => string.Empty,
            UnauthorizedAccessException or System.IO.IOException => string.Format(UiText.Conflict_CannotRead, exception.Message),
            _ => UiText.Conflict_RetryScan
        };
        ResetConflictProgress();
        RefreshConflictResults();
    }
}
