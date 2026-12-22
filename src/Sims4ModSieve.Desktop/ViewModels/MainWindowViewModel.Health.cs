using System.Diagnostics;
using System.IO;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Tray;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;
using Microsoft.Win32;
using System.Security.Principal;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Scripts;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private HealthResultSession healthSession = new();
    private CancellationTokenSource? healthCancellation;
    private readonly Func<IReadOnlyList<ScanSource>, string?, HealthEnvironmentSnapshot> readHealthEnvironment;
    private HealthResultSession? lastDeleteHealthSession;
    private bool checkTrayInHealth = true;
    private int healthResultRevision;
    internal int HealthResultRevision => healthResultRevision;
    internal event Func<Action?>? HealthBulkToggleViewportRequested;

    public AsyncRelayCommand StartHealthScanCommand { get; private set; } = null!;
    public RelayCommand CancelHealthScanCommand { get; private set; } = null!;
    public RelayCommand CopyHealthPathCommand { get; private set; } = null!;
    public RelayCommand CopyHealthTrayReferenceCommand { get; private set; } = null!;
    public RelayCommand OpenHealthFolderCommand { get; private set; } = null!;
    public RelayCommand DeleteHealthFileCommand { get; private set; } = null!;
    public RelayCommand ToggleHealthFileEnabledCommand { get; private set; } = null!;
    public RelayCommand IgnoreHealthCommand { get; private set; } = null!;
    public RelayCommand ToggleShowIgnoredHealthCommand { get; private set; } = null!;
    public RelayCommand ToggleAllHealthGroupsCommand { get; private set; } = null!;
    public RelayCommand OpenHealthTrayFolderCommand { get; private set; } = null!;
    public bool CheckTrayInHealth
    {
        get => checkTrayInHealth;
        set
        {
            if (!CanEditSources || !SetProperty(ref checkTrayInHealth, value)) return;
            OnPropertiesChanged(nameof(HealthPlaceholderText), nameof(HealthStatus), nameof(ConflictWorkStatus));
            RaiseCanExecuteChanged(StartHealthScanCommand);
        }
    }
    public Task HealthFileActionTask { get; private set; } = Task.CompletedTask;
    public bool ShowIgnoredHealth => healthSession.ShowIgnored;
    public bool CanUndoHealthDelete => lastDeleteOwner == "health" && ReferenceEquals(lastDeleteHealthSession, healthSession) && fileActionService.CanUndoLastDelete;
    public string HealthFileActionStatusText => healthSession.ActionStatus;
    private string healthActionErrorText = "";
    public string HealthActionErrorText => healthActionErrorText;
    public bool IsConflictHealth => IsConflictVisible && conflictSection == "health";
    public bool IsConflictWorkPage => IsConflictBasic || IsConflictHealth;
    public bool IsHealthScanning => healthSession.State == HealthRunState.Scanning;
    public bool HasCompletedHealthScan => healthSession.HasCompletedScan;
    public bool ShowHealthRescan => HasCompletedHealthScan && !IsHealthScanning;
    public bool ShowHealthStart => !HasCompletedHealthScan && !IsHealthScanning;
    public bool IsHealthComplete => healthSession.State == HealthRunState.Complete;
    public HealthCheckReport? HealthReport => healthSession.Report;
    public IReadOnlyList<object> HealthRows => healthSession.Rows;
    public IReadOnlyList<HealthSectionLink> HealthSections => healthSession.Sections;
    public bool IsAllHealthSeveritiesSelected => healthSession.IncludeAllSeverities;
    public bool IsAbnormalHealthSeveritySelected => healthSession.IsSingleSeverity(HealthIssueSeverity.Abnormal);
    public bool IsRiskHealthSeveritySelected => healthSession.IsSingleSeverity(HealthIssueSeverity.Risk);
    public bool IsNoEffectHealthSeveritySelected => healthSession.IsSingleSeverity(HealthIssueSeverity.NoEffect);
    public bool IsIncompleteHealthSeveritySelected => healthSession.IsSingleSeverity(HealthIssueSeverity.Incomplete);
    public bool IncludeAllHealthSeverities { get => healthSession.IncludeAllSeverities; set => ApplyHealthFilterChange(healthSession.SetAllSeverities(value)); }
    public bool IncludeHealthAbnormal { get => healthSession.HasSeverity(HealthIssueSeverity.Abnormal); set => ApplyHealthFilterChange(healthSession.SetSeverity(HealthIssueSeverity.Abnormal, value)); }
    public bool IncludeHealthRisk { get => healthSession.HasSeverity(HealthIssueSeverity.Risk); set => ApplyHealthFilterChange(healthSession.SetSeverity(HealthIssueSeverity.Risk, value)); }
    public bool IncludeHealthNoEffect { get => healthSession.HasSeverity(HealthIssueSeverity.NoEffect); set => ApplyHealthFilterChange(healthSession.SetSeverity(HealthIssueSeverity.NoEffect, value)); }
    public bool IncludeHealthIncomplete { get => healthSession.HasSeverity(HealthIssueSeverity.Incomplete); set => ApplyHealthFilterChange(healthSession.SetSeverity(HealthIssueSeverity.Incomplete, value)); }
    public bool IncludeAllHealthSections { get => healthSession.IncludeAllSections; set => ApplyHealthFilterChange(healthSession.SetAllSections(value)); }
    public bool IncludeHealthStructureSection { get => healthSession.HasSection(UiText.Health_SectionStructure); set => ApplyHealthFilterChange(healthSession.SetSection(UiText.Health_SectionStructure, value)); }
    public bool IncludeHealthUnreadableSection { get => healthSession.HasSection(UiText.Health_SectionUnreadable); set => ApplyHealthFilterChange(healthSession.SetSection(UiText.Health_SectionUnreadable, value)); }
    public bool IncludeHealthArchiveSection { get => healthSession.HasSection(UiText.Health_SectionArchive); set => ApplyHealthFilterChange(healthSession.SetSection(UiText.Health_SectionArchive, value)); }
    public bool IncludeHealthCacheSection { get => healthSession.HasSection(UiText.Health_SectionCache); set => ApplyHealthFilterChange(healthSession.SetSection(UiText.Health_SectionCache, value)); }
    public bool IncludeHealthEnvironmentSection { get => healthSession.HasSection(UiText.Health_SectionEnvironment); set => ApplyHealthFilterChange(healthSession.SetSection(UiText.Health_SectionEnvironment, value)); }
    public bool IncludeHealthTraySection { get => healthSession.HasSection(UiText.Health_SectionTray); set => ApplyHealthFilterChange(healthSession.SetSection(UiText.Health_SectionTray, value)); }
    public bool HasActiveHealthFilter => !IncludeAllHealthSeverities || !IncludeAllHealthSections || ShowIgnoredHealth;
    public bool ShowCollapseAllHealthIcon => healthSession.AreAllVisibleGroupsExpanded;
    public bool ShowExpandAllHealthIcon => !ShowCollapseAllHealthIcon;
    public string HealthExpandCollapseToolTip => ShowCollapseAllHealthIcon ? UiText.Health_CollapseAll : UiText.Health_ExpandAll;
    public bool ShowHealthPlaceholder => HealthRows.Count == 0;
    private bool IsTrayCheckPending => IsHealthComplete && CheckTrayInHealth && HasTrayRoot && HealthReport is { Tray: null };
    public string HealthPlaceholderText
    {
        get
        {
            if (IsTrayCheckPending) return UiText.Health_TrayNotCheckedHint;
            if (IsHealthComplete && HealthReport?.HasNoProblems == true) return UiText.Health_NoProblems;
            return HealthReport is { } report && (report.Issues.Count > 0 || report.Tray is not null) && ShowHealthPlaceholder
                ? UiText.Health_NoVisibleResults : healthSession.Status;
        }
    }
    public string HealthStatus => IsTrayCheckPending ? UiText.Health_TrayNotChecked : healthSession.Status;
    public AsyncRelayCommand StartConflictWorkScanCommand => IsConflictHealth ? StartHealthScanCommand : StartConflictScanCommand;
    public RelayCommand CancelConflictWorkScanCommand => IsConflictHealth ? CancelHealthScanCommand : CancelConflictScanCommand;
    public bool IsConflictWorkScanning => IsConflictHealth ? IsHealthScanning : IsConflictScanning;
    public bool IsConflictWorkNotScanning => !IsConflictWorkScanning;
    private int healthCompleted;
    private int healthTotal;
    private string healthPhase = "";

    public string ConflictWorkStatus => IsConflictHealth ? (healthTotal > 0 ? HealthStatus.TrimEnd('…') : HealthStatus) : ConflictStatus;
    public string ConflictWorkProgressText => !IsConflictHealth ? ConflictProgressText :
        healthTotal > 0 ? string.Format(UiText.Health_ProgressCount, healthCompleted, healthTotal) : "";
    public string ConflictWorkPhase => IsConflictHealth ? healthPhase : ConflictPhase;
    public bool ConflictWorkIndeterminate => IsConflictHealth ? healthTotal == 0 : ConflictIndeterminate;
    public int ConflictWorkCompleted => IsConflictHealth ? healthCompleted : ConflictCompleted;
    public int ConflictWorkMaximum => IsConflictHealth ? Math.Max(1, healthTotal) : ConflictProgressMaximum;

    private void SetHealthProgress(string phase = "", int completed = 0, int? total = null)
    {
        healthPhase = phase;
        healthTotal = Math.Max(0, total ?? 0);
        healthCompleted = Math.Clamp(completed, 0, healthTotal);
        OnPropertiesChanged(nameof(ConflictWorkStatus), nameof(ConflictWorkPhase), nameof(ConflictWorkProgressText),
            nameof(ConflictWorkMaximum), nameof(ConflictWorkCompleted), nameof(ConflictWorkIndeterminate));
    }

    internal HealthScopeDraft CreateHealthScopeDraft() => new(
        new[]
        {
            new HealthScopeSource("Mods", ModsRoot, ConflictSources.FirstOrDefault(source => PathRulesEqual(source.Path, ModsRoot ?? ""))?.IsEnabled ?? false),
            new HealthScopeSource("Tray", TrayRoot, CheckTrayInHealth),
        }.Concat(ConflictSources.Where(source => !PathRulesEqual(source.Path, ModsRoot ?? ""))
            .Select(source => new HealthScopeSource(UiText.Health_OtherFolder, source.Path, source.IsEnabled))), folderPicker);

    internal async Task<bool> ApplyHealthScopeAsync(HealthScopeDraft draft)
    {
        if (!CanEditSources) return false;
        var mods = draft.Sources.Single(source => source.Kind == "Mods");
        var tray = draft.Sources.Single(source => source.Kind == "Tray");
        var normalizedMods = NormalizePathOrNull(mods.Path);
        var normalizedTray = NormalizePathOrNull(tray.Path);
        if (draft.Sources.Any(source => source.Path is not null && NormalizePathOrNull(source.Path) is null))
        { ShowHealthActionError(UiText.Health_InvalidFolderPath); return false; }
        var changedMods = !PathRulesEqual(ModsRoot ?? "", normalizedMods ?? "");
        if ((changedMods || !PathRulesEqual(TrayRoot ?? "", normalizedTray ?? ""))
            && !await TryUpdateSettingsAsync(settings => settings with { ModsRoot = normalizedMods, TrayRoot = normalizedTray,
                PackageDepthOverride = changedMods ? null : settings.PackageDepthOverride, Sources = [] }))
        { ShowHealthActionError(SettingsFeedback); return false; }

        var desired = draft.Sources.Where(source => source.Kind != "Tray" && source.Path is not null)
            .Select(source => (Path: NormalizePathOrNull(source.Path)!, Enabled: source.IsEnabled)).ToList();
        if (changedMods && normalizedMods is not null)
        {
            // 检查页更改 Mods 会加入或启用新位置，旧来源仍保留。
            var old = ConflictSources.FirstOrDefault(source => PathRulesEqual(source.Path, mods.OriginalPath ?? ""));
            if (old is not null) desired.Add((old.Path, old.IsEnabled));
        }
        var byPath = desired.GroupBy(source => source.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Any(source => source.Enabled), StringComparer.OrdinalIgnoreCase);
        // 先加入新来源，再移除旧来源，避免路径替换途中短暂清空而重置结果。
        foreach (var (path, enabled) in byPath)
        {
            var source = ConflictSources.FirstOrDefault(source => PathRulesEqual(source.Path, path));
            if (source is null) ConflictSources.Add(new(path, enabled));
            else source.IsEnabled = enabled;
        }
        foreach (var source in ConflictSources.Where(source => !byPath.ContainsKey(source.Path)).ToArray()) ConflictSources.Remove(source);
        CheckTrayInHealth = tray.IsEnabled;
        RefreshAvailability();
        return true;
    }

    private void InitializeHealth()
    {
        InitializeHealthSelection();
        DeleteHealthFileCommand = new(value => HealthFileActionTask = ObserveFileRowActionAsync(HealthActionAppliesToSelection(value)
            ? DeleteSelectedHealthFilesAsync() : DeleteHealthFileAsync(value), fromHealth: true));
        ToggleHealthFileEnabledCommand = new(value => HealthFileActionTask = ObserveFileRowActionAsync(HealthActionAppliesToSelection(value)
            ? DisableSelectedHealthFilesAsync() : ToggleHealthFileEnabledAsync(value), fromHealth: true));
        IgnoreHealthCommand = new(value =>
        {
            if (HealthActionAppliesToSelection(value)) IgnoreSelectedHealthFiles();
            else ToggleHealthIgnored(value);
        });
        ToggleShowIgnoredHealthCommand = new(_ => { healthSession.ToggleShowIgnored(); healthResultRevision++; RefreshHealthResults(); });
        ToggleAllHealthGroupsCommand = new(_ => ToggleAllHealthGroups(),
            _ => !IsBusy && IsHealthComplete && healthSession.HasExpandableGroups);
        StartHealthScanCommand = new AsyncRelayCommand(StartHealthScanAsync,
            _ => FailHealthSession(healthSession), () => !IsBusy
                && (ConflictSources.Any(source => source.IsEnabled) || CheckTrayInHealth && HasTrayRoot));
        OpenHealthTrayFolderCommand = new RelayCommand(_ =>
        {
            if (HealthReport?.Tray is not { } tray) return;
            try { settingsSupport.OpenFolder(tray.TrayRoot); }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException
                or UnauthorizedAccessException or ArgumentException)
            { ShowHealthActionError(UiText.Health_OpenTrayFolderFailed); }
        });
        CancelHealthScanCommand = new RelayCommand(_ => healthCancellation?.Cancel(), _ => IsHealthScanning && healthCancellation is not null);
        CopyHealthPathCommand = new RelayCommand(value =>
        {
            if (TryHealthAction(value, out var issue))
                TryCopyText(healthSession.CurrentPath(issue), () => ShowHealthActionError(UiText.Health_CopyPathFailed));
        });
        CopyHealthTrayReferenceCommand = new RelayCommand(value =>
        {
            if (value is not HealthTrayReferenceRow reference) return;
            TryCopyText(reference.Id, () => ShowHealthActionError(UiText.Health_CopyIdFailed), () =>
            {
                healthSession.ActionStatus = UiText.Health_IdCopied;
                OnPropertyChanged(nameof(HealthFileActionStatusText));
            });
        });
        OpenHealthFolderCommand = new RelayCommand(value =>
        {
            if (!TryHealthAction(value, out var issue)) return;
            try
            {
                var path = healthSession.CurrentPath(issue);
                if (value is HealthStatusRow && issue.Kind is HealthIssueKind.ModEnablement or HealthIssueKind.ResourceConfig)
                {
                    settingsSupport.OpenFolder(Path.GetDirectoryName(path)!);
                    return;
                }
                if (value is HealthStatusRow && Directory.Exists(path))
                {
                    settingsSupport.OpenFolder(path);
                    return;
                }
                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                start.ArgumentList.Add("/select,");
                start.ArgumentList.Add(path);
                Process.Start(start);
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException
                or UnauthorizedAccessException or ArgumentException)
            { ShowHealthActionError(UiText.Health_OpenFolderFailed); }
        });
    }

    private bool TryHealthAction(object? value, out HealthIssue issue)
    {
        issue = (value as HealthFindingRow)?.Issue ?? (value as HealthStatusRow)?.Issue ?? value as HealthIssue ?? null!;
        if (IsBusy) { ShowHealthActionError(UiText.Health_Busy); return false; }
        if (issue is null || issue.Path.Length == 0 || !healthSession.Contains(issue))
        { ShowHealthActionError(UiText.Health_ResultExpired); return false; }
        return true;
    }

    private void ShowHealthActionError(string message)
    {
        healthActionErrorText = "";
        OnPropertyChanged(nameof(HealthActionErrorText));
        healthActionErrorText = message;
        OnPropertyChanged(nameof(HealthActionErrorText));
    }

    private void ResetHealthSession(bool preserveCompleted = false)
    {
        healthCancellation?.Cancel();
        SetHealthProgress();
        if (lastDeleteOwner == "health") ClearFileActionHistory();
        lastDeleteHealthSession = null;
        healthActionErrorText = "";
        OnPropertyChanged(nameof(HealthActionErrorText));
        healthSession = new() { HasCompletedScan = preserveCompleted && healthSession.HasCompletedScan };
        healthResultRevision++;
        RefreshHealthResults();
    }

    private void PublishHealthReport(HealthResultSession session, HealthCheckReport report)
    {
        if (!ReferenceEquals(session, healthSession)) return;
        session.ReplaceReport(report, GetHealthSourceWarnings());
        session.SetIgnoredFiles(ignoredRecords.Select(record => record.Path));
        RefreshHealthDisabledFiles();
        session.HasCompletedScan = true;
        session.State = HealthRunState.Complete;
        session.Status = report.HasNoProblems ? UiText.Health_NoProblems
            : report.IsComplete ? UiText.Health_CheckComplete : UiText.Health_CheckPartlyComplete;
        healthResultRevision++;
        RefreshHealthResults();
    }

    internal HealthGroupHeader? ToggleHealthGroup(HealthGroupHeader header)
    {
        var updated = healthSession.ToggleExpanded(header);
        if (updated is not null)
        {
            OnPropertiesChanged(nameof(HealthRows), nameof(HealthSections),
                nameof(ShowCollapseAllHealthIcon), nameof(ShowExpandAllHealthIcon), nameof(HealthExpandCollapseToolTip));
            RaiseCanExecuteChanged(ToggleAllHealthGroupsCommand);
        }
        return updated;
    }

    internal void ToggleHealthTray()
    {
        healthSession.ToggleTrayExpanded();
        OnPropertiesChanged(nameof(HealthRows), nameof(HealthSections),
            nameof(ShowCollapseAllHealthIcon), nameof(ShowExpandAllHealthIcon), nameof(HealthExpandCollapseToolTip));
        RaiseCanExecuteChanged(ToggleAllHealthGroupsCommand);
    }

    internal void ToggleAllHealthGroups()
    {
        if (IsBusy || !IsHealthComplete || !healthSession.HasExpandableGroups) return;
        var restoreViewport = HealthBulkToggleViewportRequested?.Invoke();
        if (!healthSession.ToggleAllVisibleGroups()) return;
        OnPropertiesChanged(nameof(HealthRows), nameof(HealthSections),
            nameof(ShowCollapseAllHealthIcon), nameof(ShowExpandAllHealthIcon), nameof(HealthExpandCollapseToolTip));
        RaiseCanExecuteChanged(ToggleAllHealthGroupsCommand);
        restoreViewport?.Invoke();
    }

    internal HealthTrayEntryRow? SetHealthTrayEntryExpanded(HealthTrayEntryRow entry, bool isExpanded)
    {
        var updated = healthSession.SetTrayEntryExpanded(entry, isExpanded);
        if (updated is not null) OnPropertyChanged(nameof(HealthRows));
        return updated;
    }

    internal bool SelectHealthSeverity(HealthIssueSeverity? severity) => ApplyHealthFilterChange(healthSession.SelectSeverity(severity));

    private bool ApplyHealthFilterChange(bool changed)
    {
        if (!changed) return false;
        healthResultRevision++;
        RefreshHealthResults();
        return true;
    }

    private IReadOnlySet<string> GetHealthSourceWarnings()
    {
        var paths = ConflictSources.Where(source => source.HasAvailabilityWarning)
            .Select(source => NormalizePathOrNull(source.Path)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (HasModsRootAvailabilityWarning && ModsRoot is { } modsRoot) paths.Add(modsRoot);
        return paths;
    }

    private void RefreshHealthSourceWarnings()
    {
        if (HealthReport is null || !healthSession.UpdateSourceWarnings(GetHealthSourceWarnings())) return;
        OnPropertyChanged(nameof(HealthRows));
        OnPropertyChanged(nameof(HealthSections));
        OnPropertyChanged(nameof(ShowHealthPlaceholder));
        OnPropertyChanged(nameof(HealthPlaceholderText));
        OnPropertiesChanged(nameof(ShowCollapseAllHealthIcon), nameof(ShowExpandAllHealthIcon), nameof(HealthExpandCollapseToolTip));
        RaiseCanExecuteChanged(ToggleAllHealthGroupsCommand);
    }

    private void FailHealthSession(HealthResultSession session)
    {
        if (!ReferenceEquals(session, healthSession)) return;
        session.State = HealthRunState.Failed;
        session.Status = UiText.Health_CheckFailed;
        healthResultRevision++;
        RefreshHealthResults();
    }

    private async Task StartHealthScanAsync()
    {
        var sources = ConflictSources.Where(source => source.IsEnabled)
            .Select((source, index) => new ScanSource(source.Path, source.Path, true, index, source.Name)).ToArray();
        var modsRoot = ModsRoot;
        var trayRoot = CheckTrayInHealth ? TrayRoot : null;
        var useGameInfo = UseGameBaseInfo;
        var options = new ConflictScanOptions(DuplicateHashConcurrency, new WindowsStorageProfile());
        ResetHealthSession(preserveCompleted: true);
        var session = healthSession;
        session.CaptureSources(sources.Select(source => source.Path));
        using var cancellation = new CancellationTokenSource();
        healthCancellation = cancellation;
        session.State = HealthRunState.Scanning;
        session.Status = UiText.Health_CheckingFiles;
        IsBusy = true;
        RefreshHealthResults();
        try
        {
            var token = cancellation.Token;
            await RefreshAvailabilityAsync(token);
            // Game index data is only used by the Tray check; skip reading it when Tray is not checked.
            var gameSnapshot = trayRoot is null ? null : await ReadGameIndexAsync(session, token);
            token.ThrowIfCancellationRequested();
            session.Status = UiText.Health_CheckingFiles;
            OnPropertiesChanged(nameof(HealthPlaceholderText), nameof(HealthStatus), nameof(ConflictWorkStatus));
            var stage = -1;
            void Report(int next, string phase, int completed, int? total)
            {
                if (token.IsCancellationRequested || !ReferenceEquals(healthCancellation, cancellation)
                    || !ReferenceEquals(healthSession, session) || !IsHealthScanning || next < stage) return;
                if (next == stage && healthTotal > 0 && (total != healthTotal || completed < healthCompleted)) return;
                stage = next;
                SetHealthProgress(phase, completed, total);
            }

            SetHealthProgress(trayRoot is null ? UiText.Health_FindingResources : UiText.Health_ReadingTray);
            var packagesProgress = new Progress<PackageConflictScanProgress>(p =>
            {
                if (p.Phase < PackageConflictScanPhase.ReadingIndexes) Report(0, UiText.Health_FindingResources, 0, null);
                else Report(1, UiText.Health_ReadingIndexes, p.CompletedItems, p.TotalItems);
            });
            var scriptsProgress = new Progress<ScriptModuleScanProgress>(p =>
            {
                if (p.Phase < ScriptModuleScanPhase.ReadingArchives) Report(2, UiText.Health_FindingScripts, 0, null);
                else Report(3, UiText.Health_ReadingScripts, p.CompletedItems, p.TotalItems);
            });
            IProgress<string> finalProgress = new Progress<string>(phase => Report(4, phase, 0, null));
            var report = await Task.Run(async () =>
            {
                var elapsed = Stopwatch.StartNew();
                var trayEntries = Array.Empty<TrayEntry>();
                var trayReadFailed = false;
                if (trayRoot is not null)
                {
                    try { trayEntries = TrayReader.Read(trayRoot, token).ToArray(); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    { trayReadFailed = true; }
                }
                var queries = TrayCcCheck.CollectQueries(trayEntries, token);
                var packages = await packageConflictScanner.ScanAsync(new(sources)
                {
                    Options = options, CollectHealthData = true,
                    SkipConflictCandidates = true,
                    TrayMods = queries.Count == 0 ? null : (modsRoot, queries.Select(query => query.Instance).ToHashSet()),
                }, packagesProgress, token);
                token.ThrowIfCancellationRequested();
                var scripts = await scriptModuleScanner.ScanAsync(new(sources), scriptsProgress, token);
                token.ThrowIfCancellationRequested();
                finalProgress.Report(trayRoot is null ? UiText.Health_OrganizingResults : UiText.Health_CheckingTrayReferences);
                var health = CreateHealthReport(packages, scripts, sources, modsRoot, token);
                if (trayRoot is null) return health;

                var (gameMatches, gameInfo) = GameResourceIndex.FindTrayGameMatches(
                    gameResourceIndex, queries, useGameInfo, gameSnapshot, token);
                var tray = TrayCcCheck.Compare(trayRoot, trayEntries, packages.TrayMods, gameMatches, gameInfo, token)
                    with { Elapsed = elapsed.Elapsed, FolderReadFailed = trayReadFailed };
                return health with
                {
                    Tray = tray,
                    IsComplete = health.IsComplete && !trayReadFailed && tray.UnknownEntryCount == 0
                        && !trayEntries.Any(entry => entry.Status != TrayReadStatus.Complete),
                };
            }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            PublishHealthReport(session, report);
        }
        catch (OperationCanceledException)
        {
            if (!ReferenceEquals(session, healthSession)) return;
            session.State = HealthRunState.Cancelled;
            session.Status = UiText.Health_CheckCancelled;
            healthResultRevision++;
            RefreshHealthResults();
        }
        catch (Exception)
        {
            FailHealthSession(session);
        }
        finally
        {
            if (ReferenceEquals(healthCancellation, cancellation))
            {
                healthCancellation = null;
                SetHealthProgress();
                IsBusy = false;
                RefreshHealthResults();
            }
        }
    }

    private void RefreshHealthResults()
    {
        RefreshHealthSelection();
        OnPropertiesChanged(nameof(IsConflictHealth), nameof(IsConflictWorkPage), nameof(IsHealthScanning),
            nameof(IsHealthComplete), nameof(HasCompletedHealthScan), nameof(ShowHealthRescan), nameof(ShowHealthStart), nameof(HealthReport), nameof(HealthResultRevision), nameof(HealthRows), nameof(HealthSections), nameof(ShowHealthPlaceholder),
            nameof(IsAllHealthSeveritiesSelected), nameof(IsAbnormalHealthSeveritySelected), nameof(IsRiskHealthSeveritySelected),
            nameof(IsNoEffectHealthSeveritySelected), nameof(IsIncompleteHealthSeveritySelected),
            nameof(IncludeAllHealthSeverities), nameof(IncludeHealthAbnormal), nameof(IncludeHealthRisk),
            nameof(IncludeHealthNoEffect), nameof(IncludeHealthIncomplete),
            nameof(IncludeAllHealthSections), nameof(IncludeHealthStructureSection), nameof(IncludeHealthUnreadableSection),
            nameof(IncludeHealthArchiveSection), nameof(IncludeHealthCacheSection), nameof(IncludeHealthEnvironmentSection),
            nameof(IncludeHealthTraySection), nameof(HasActiveHealthFilter),
            nameof(ShowCollapseAllHealthIcon), nameof(ShowExpandAllHealthIcon), nameof(HealthExpandCollapseToolTip),
            nameof(HealthPlaceholderText), nameof(HealthStatus), nameof(StartConflictWorkScanCommand),
            nameof(ShowIgnoredHealth), nameof(HealthFileActionStatusText), nameof(CanUndoHealthDelete),
            nameof(CancelConflictWorkScanCommand), nameof(IsConflictWorkScanning), nameof(IsConflictWorkNotScanning),
            nameof(ConflictWorkStatus), nameof(ConflictWorkProgressText), nameof(ConflictWorkPhase), nameof(ConflictWorkIndeterminate),
            nameof(ConflictWorkMaximum), nameof(ConflictWorkCompleted));
        RaiseCanExecuteChanged(CancelHealthScanCommand);
        RaiseCanExecuteChanged(StartHealthScanCommand);
        RaiseCanExecuteChanged(ToggleAllHealthGroupsCommand);
    }

    private HealthCheckReport CreateHealthReport(PackageConflictScanReport packages, Sims4ModSieve.Core.Scripts.ScriptModuleScanReport scripts,
        IReadOnlyList<ScanSource> sources, string? modsRoot, CancellationToken cancellationToken)
    {
        var environment = readHealthEnvironment(sources, modsRoot);
        if ((pendingPackageDepth ?? packageDepthOverride) is { } limit)
            environment = environment with { PackageDepth = limit };
        var report = new HealthCheckService().Analyze(packages, scripts, modsRoot, cancellationToken, environment);
        var stamps = new Dictionary<string, FileStamp?>(StringComparer.OrdinalIgnoreCase);
        var issues = report.Issues.Select(issue =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (issue.TargetKind != HealthTargetKind.File || issue.Stamp is not null) return issue;
            if (!stamps.TryGetValue(issue.Path, out var stamp))
            {
                try
                {
                    if ((File.GetAttributes(issue.Path) & FileAttributes.Directory) != 0)
                        return issue with { TargetKind = HealthTargetKind.Directory };
                    stamp = new PhysicalFileSystemAccess().GetFileStamp(issue.Path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
                stamps[issue.Path] = stamp;
            }
            return issue with { Stamp = stamp };
        }).ToArray();
        return report with { Issues = Array.AsReadOnly(issues) };
    }

    internal static HealthEnvironmentSnapshot ReadHealthEnvironment(IReadOnlyList<ScanSource> sources, string? modsRoot)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var available = true;
        try
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var manager = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            if (sid is null) available = false;
            else if (manager is not null)
                foreach (var name in manager.GetSubKeyNames().Where(name => name.StartsWith("OneDrive!", StringComparison.OrdinalIgnoreCase)))
                {
                    using var userRoots = manager.OpenSubKey(name + @"\UserSyncRoots");
                    if (userRoots?.GetValue(sid) is string path && NormalizePathOrNull(path) is { } normalized) roots.Add(normalized);
                }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { available = false; }
        return NormalizePathOrNull(modsRoot) is { } root
            && sources.Any(source => StringComparer.OrdinalIgnoreCase.Equals(NormalizePathOrNull(source.Path), root))
            ? HealthGameSettings.Read(root, roots.ToArray(), available)
            : new(roots.ToArray(), available);
    }

    private void ToggleHealthIgnored(object? value)
    {
        if (IsBusy) { ShowHealthActionError(UiText.Health_Busy); return; }
        if (value is HealthGroupHeader header)
        {
            if (!HealthRows.Any(row => ReferenceEquals(row, header))) { ShowHealthActionError(UiText.Health_GroupExpired); return; }
            healthSession.ToggleIgnored(header);
            RefreshHealthResults();
            return;
        }
        if (!TryHealthAction(value, out var issue)) return;
        if (issue.TargetKind != HealthTargetKind.File && issue.Kind != HealthIssueKind.ThumbnailCache) healthSession.ToggleIgnored(issue);
        else
        {
            try
            {
                var path = Path.GetFullPath(issue.Path);
                var ignored = ignoredRecords.Any(record => PathRulesEqual(record.Path, path));
                if (!ChangeManagementData(data => data with { Ignored = ignored
                    ? data.Ignored.Where(record => !PathRulesEqual(record.Path, path)).ToArray()
                    : data.Ignored.Append(new IgnoredFileRecord(path, issue.Stamp?.Length ?? issue.Size ?? 0, DateTime.UtcNow)).ToArray() }))
                    ShowHealthActionError(UiText.Health_SaveIgnoredFailed);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            { ShowHealthActionError(UiText.Health_IgnorePathInvalid); }
        }
        RefreshHealthResults();
    }

    private void RefreshHealthDisabledFiles()
    {
        healthSession.SetDisabledFiles(SieveDisabledRecords.Select(record => (record.OriginalPath, record.DisabledPath,
            new FileStamp(record.Size, record.LastWriteTimeUtc, record.Identity))));
        RefreshHealthResults();
    }

    private async Task ToggleHealthFileEnabledAsync(object? value)
    {
        if (!TryHealthAction(value, out var issue)) return;
        if (issue.TargetKind != HealthTargetKind.File || Path.GetExtension(issue.Path).ToLowerInvariant() is not (".package" or ".ts4script"))
        { ShowHealthActionError(UiText.Health_DisableUnsupported); return; }
        if (issue.Stamp is not { Identity: not null } stamp)
        { ShowHealthActionError(UiText.Health_IdentityUnavailableForAction); return; }
        var session = healthSession;
        FileManagementFeedback = "";
        var record = FindSieveDisabledRecord(issue.Path, stamp.Length, stamp.LastWriteTimeUtc, stamp.Identity);
        if (record is null) await DisableFilesAsync([issue.Path], new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase) { [issue.Path] = stamp }, showProblems: false);
        else await RestoreDisabledFilesAsync([record.Id], showProblems: false);
        if (!ReferenceEquals(session, healthSession)) return;
        session.ActionStatus = FileManagementFeedback;
        RefreshHealthDisabledFiles();
    }

    private async Task DeleteHealthFileAsync(object? value)
    {
        if (!TryHealthAction(value, out var issue)) return;
        if (issue.TargetKind == HealthTargetKind.Directory && issue.Kind == HealthIssueKind.EmptyDirectory)
        {
            await DeleteResultFileAsync(FileDeletionCandidate.ForEmptyDirectory(issue.Path, issue.DirectoryIdentity),
                conflictSession, "health", healthSession);
            return;
        }
        if (issue.TargetKind != HealthTargetKind.File)
        { ShowHealthActionError(UiText.Health_DeleteUnsupported); return; }
        if (issue.Stamp is not { Identity: not null } stamp)
        { ShowHealthActionError(UiText.Health_IdentityUnavailableForDelete); return; }
        var disabled = FindSieveDisabledRecord(issue.Path, stamp.Length, stamp.LastWriteTimeUtc, stamp.Identity);
        await DeleteResultFileAsync(new(disabled?.DisabledPath ?? issue.Path, stamp.Length, stamp.LastWriteTimeUtc,
            "健康检查", disabled, stamp.Identity), conflictSession, "health", healthSession);
    }

    private void SynchronizeHealthDeletedPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || HealthReport is null) return;
        var deleted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        healthSession.ApplyDeletedPaths(HealthReport.Issues.Where(issue => issue.TargetKind == HealthTargetKind.File
            && deleted.Contains(healthSession.CurrentPath(issue))).Select(issue => issue.Path).ToArray());
        lastDeleteHealthSession = healthSession;
        RefreshHealthResults();
    }

    private void SynchronizeHealthRestoredRecords(IReadOnlyList<DeletedFileRecord> records)
    {
        var paths = new List<string>();
        foreach (var record in records)
        {
            try
            {
                if (record.Item.TargetKind == FileActionTargetKind.EmptyDirectory)
                {
                    var identity = PhysicalFileIdentity.ReadDirectory(record.Item.OriginalPath);
                    if (healthSession.MatchesDeletedDirectory(record, identity)) paths.Add(record.Item.OriginalPath);
                    continue;
                }
                var stamp = new PhysicalFileSystemAccess().GetFileStamp(record.Item.OriginalPath);
                var original = record.DisabledMod?.OriginalPath ?? record.Item.OriginalPath;
                if (stamp.Length == record.Size && stamp.LastWriteTimeUtc == record.LastWriteTimeUtc
                    && healthSession.MatchesOriginalFile(original, stamp)) paths.Add(original);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        healthSession.ApplyRestoredPaths(paths);
        RefreshHealthResults();
    }
}
