using Sims4ModSieve.Core.Settings;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Reporting;
using Sims4ModSieve.Core.Diagnostics;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IDuplicateRunService duplicateRunService;
    private readonly DuplicateResultSession resultSession;
    private readonly IFolderPickerService folderPicker;
    private readonly IDuplicateSettingsStore settingsStore;
    private readonly IFileActionService fileActionService;
    private readonly IFileActionDialogService fileActionDialogs;
    private readonly long? conflictGroupingMemoryBudgetBytes;
    private readonly string? scanCacheDirectory;
    private readonly IUnexpectedErrorHandler unexpectedErrorHandler;
    private CancellationTokenSource? scanCancellation;
    private IReadOnlyList<DuplicateGroup>? lastDeleteSnapshot;
    private int resultGeneration;
    private int lastDeleteResultGeneration;
    private bool isHomeVisible = true;
    private bool isScannerVisible;
    private bool isConflictVisible;
    private bool isBusy;
    private int activeSettingsSaves;
    private Task settingsSaveQueue = Task.CompletedTask;
    private bool isProgressIndeterminate;
    private string? modsRoot;
    private bool isModsRootAvailable;
    private bool isStatusVisible;
    private string statusText = string.Empty;
    private string statusDetail = string.Empty;
    private double progressValue;
    private double progressMaximum = 1;
    private int discoveredFileCount;
    private int issueCount;
    private string fileActionStatusText = string.Empty;

    public MainWindowViewModel(
        IDuplicateRunService duplicateRunService,
        IFolderPickerService folderPicker,
        IDuplicateSettingsStore settingsStore,
        IFileActionService? fileActionService = null,
        IFileActionDialogService? fileActionDialogs = null,
        IUnexpectedErrorHandler? unexpectedErrorHandler = null,
        DuplicateResultSession? resultSession = null,
        IPackageConflictScanner? packageConflictScanner = null,
        IResourceContentComparer? resourceContentComparer = null,
        IScriptModuleScanner? scriptModuleScanner = null,
        SettingsSupportService? settingsSupport = null,
        Action<string>? conflictDetailsCopy = null,
        FileManagementStore? fileManagementStore = null,
        Func<IReadOnlyList<string>>? pickIgnoredFiles = null,
        ModDisableService? modDisableService = null,
        Func<IReadOnlyList<string>>? pickDisabledFiles = null,
        Func<string, bool>? confirmModChange = null,
        Func<DownloadedUpdate, Task>? startUpdate = null,
        long? conflictGroupingMemoryBudgetBytes = null,
        string? scanCacheDirectory = null,
        Func<IReadOnlyList<ScanSource>, string?, Sims4ModSieve.Core.Health.HealthEnvironmentSnapshot>? readHealthEnvironment = null,
        Sims4ModSieve.Core.Packages.IPackageIndexReader? gameIndexReader = null)
    {
        this.duplicateRunService = duplicateRunService;
        this.conflictDetailsCopy = conflictDetailsCopy ?? System.Windows.Clipboard.SetText;
        this.resultSession = resultSession ?? new DuplicateResultSession();
        this.folderPicker = folderPicker;
        this.settingsStore = settingsStore;
        gameResourceIndex = settingsStore is DuplicateSettingsStore gameSettings ? new(gameSettings.DataDirectory) : null;
        this.gameIndexReader = gameIndexReader;
        this.settingsSupport = settingsSupport ?? new SettingsSupportService();
        this.fileManagementStore = fileManagementStore ?? new FileManagementStore(
            settingsStore is DuplicateSettingsStore diskSettings ? diskSettings.DataDirectory : null);
        this.pickIgnoredFiles = pickIgnoredFiles ?? PickIgnoredFiles;
        this.modDisableService = modDisableService ?? new ModDisableService(
            settingsStore is DuplicateSettingsStore diskModSettings ? diskModSettings.DataDirectory
                : Path.Combine(Path.GetTempPath(), "Sims4ModSieve", Guid.NewGuid().ToString("N")),
            logProtectedPath: UnexpectedErrorHandler.LogProtectedPath);
        this.pickDisabledFiles = pickDisabledFiles ?? PickDisabledFiles;
        this.confirmModChange = confirmModChange;
        this.fileActionService = fileActionService ?? new FileActionService(new WindowsRecycleBinAdapter(),
            new PhysicalFileMetadataAccess(), this.fileManagementStore, this.modDisableService,
            logProtectedPath: UnexpectedErrorHandler.LogProtectedPath);
        this.fileActionDialogs = fileActionDialogs ?? new FileActionDialogService();
        this.conflictGroupingMemoryBudgetBytes = conflictGroupingMemoryBudgetBytes;
        this.scanCacheDirectory = scanCacheDirectory;
        this.readHealthEnvironment = readHealthEnvironment ?? ReadHealthEnvironment;
        this.unexpectedErrorHandler = unexpectedErrorHandler ?? new UnexpectedErrorHandler();
        this.packageConflictScanner = packageConflictScanner ?? new PackageConflictScanner(
            new PhysicalFileSystemAccess(), Sims4ModSieve.Packages.LlamaLogicPackageIndexReader.CreateDefault());
        this.resourceContentComparer = resourceContentComparer;
        this.scriptModuleScanner = scriptModuleScanner ?? new ScriptModuleScanner(new PhysicalFileSystemAccess());
        this.resultSession.PropertyChanged += OnResultSessionPropertyChanged;

        Sources.CollectionChanged += OnSourcesChanged;
        ConflictSources.CollectionChanged += OnSourcesChanged;
        OpenDuplicateScannerCommand = new RelayCommand(_ => ShowScanner(), _ => !IsBusy);
        OpenConflictCommand = new RelayCommand(_ => ShowConflict(), _ => !IsBusy);
        GoHomeCommand = new RelayCommand(_ => ShowHome(), _ => !IsBusy);
        AddSourceCommand = new RelayCommand(_ => AddSource(), _ => !IsBusy);
        ScanLinkTargetCommand = new RelayCommand(ScanLinkTarget,
            parameter => !IsBusy && parameter is string target && CanAddLinkTarget(target, ActiveSources));
        ChangeModsRootCommand = new AsyncRelayCommand(ChangeModsRootAsync, exception => ReportUnexpectedError(UiText.Main_SettingsNotSaved, exception), () => !IsBusy);
        RemoveSourceCommand = new RelayCommand(RemoveSource, _ => !IsBusy);
        StartScanCommand = new AsyncRelayCommand(
            StartScanAsync,
            exception => ReportUnexpectedError(UiText.Duplicate_ScanFailed, exception),
            CanStartScan);
        CancelScanCommand = new RelayCommand(_ => scanCancellation?.Cancel(), _ => IsBusy);
        ApplySuggestionsCommand = new RelayCommand(_ => this.resultSession.ApplySuggestions(), _ => VisibleDuplicateGroups.Count > 0 && !IsBusy);
        ClearSelectionCommand = new RelayCommand(_ => this.resultSession.ClearSelection(), _ => SelectedFileCount > 0 && !IsBusy);
        ToggleAllGroupsCommand = new RelayCommand(_ => ToggleAllGroups(), _ => VisibleDuplicateGroups.Count > 0 && !IsBusy);
        DeleteSelectedCommand = new AsyncRelayCommand(
            DeleteSelectedAsync,
            exception => ReportUnexpectedError(UiText.Duplicate_DeleteFailed, exception),
            () => SelectedFileCount > 0 && !IsBusy);
        UndoLastDeleteCommand = new AsyncRelayCommand(
            UndoLastDeleteAsync,
            exception => ReportUnexpectedError(UiText.Main_UndoFailed, exception),
            () => this.fileActionService.CanUndoLastDelete && !IsBusy);

        LoadSettings();
        InitializeConflict();
        InitializeSettings();
        InitializeUpdates(startUpdate);
        InitializeFileManagement();
    }

    public ObservableCollection<ScanSourceViewModel> Sources { get; } = [];

    public ObservableCollection<ScanSourceViewModel> ConflictSources { get; } = [];

    private ObservableCollection<ScanSourceViewModel> ActiveSources => IsConflictVisible ? ConflictSources : Sources;

    public IReadOnlyList<DuplicateGroupViewModel> Groups => resultSession.Groups;
    public IReadOnlyList<DuplicateGroupViewModel> VisibleDuplicateGroups => resultSession.VisibleDuplicateGroups;
    public string DuplicatePathQuery
    {
        get => resultSession.DuplicatePathQuery;
        set => DuplicateSearchRefreshTask = resultSession.SetPathQuery(value, null);
    }
    internal void SubmitDuplicateSearch(string query) =>
        DuplicateSearchRefreshTask = resultSession.SetPathQuery(query, DuplicateSearchTransitionRequested);
    internal Task DuplicateSearchRefreshTask { get; private set; } = Task.CompletedTask;
    internal event Func<Action, Task>? DuplicateSearchTransitionRequested;
    internal event Func<IReadOnlySet<string>, Action, Task>? DuplicateRemovalTransitionRequested;
    public PathSearch DuplicateSearch => resultSession.DuplicateSearch;
    public string DuplicateSearchStatus => resultSession.DuplicateSearchStatus;
    public bool ShowDuplicatePlaceholder => VisibleDuplicateGroups.Count == 0;
    public bool CanSearchDuplicateResults => !IsBusy && (HasResults || IsStatusVisible);

    public RelayCommand OpenDuplicateScannerCommand { get; }
    public RelayCommand OpenConflictCommand { get; }

    public RelayCommand GoHomeCommand { get; }

    public RelayCommand AddSourceCommand { get; }

    public AsyncRelayCommand ChangeModsRootCommand { get; }

    public RelayCommand RemoveSourceCommand { get; }

    public AsyncRelayCommand StartScanCommand { get; }

    public RelayCommand CancelScanCommand { get; }

    public RelayCommand ApplySuggestionsCommand { get; }

    public RelayCommand ClearSelectionCommand { get; }

    public RelayCommand ToggleAllGroupsCommand { get; }

    public AsyncRelayCommand DeleteSelectedCommand { get; }

    public AsyncRelayCommand UndoLastDeleteCommand { get; }

    public bool IsHomeVisible
    {
        get => isHomeVisible;
        private set => SetProperty(ref isHomeVisible, value);
    }

    public bool IsScannerVisible
    {
        get => isScannerVisible;
        private set => SetProperty(ref isScannerVisible, value);
    }

    public bool IsConflictVisible
    {
        get => isConflictVisible;
        private set
        {
            if (SetProperty(ref isConflictVisible, value))
            {
                RefreshConflictVisibility();
                ScanLinkTargetCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (!SetProperty(ref isBusy, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanEditSources));
            OnPropertyChanged(nameof(CanEditFileManagement));
            OnPropertyChanged(nameof(CanSearchDuplicateResults));
            OnPropertyChanged(nameof(CanEditGameIndexSettings));
            RefreshCommands();
        }
    }

    public bool IsSavingSettings => activeSettingsSaves > 0;

    public bool IsProgressIndeterminate
    {
        get => isProgressIndeterminate;
        private set => SetProperty(ref isProgressIndeterminate, value);
    }

    public bool IsStatusVisible
    {
        get => isStatusVisible;
        private set
        {
            if (!SetProperty(ref isStatusVisible, value)) return;
            OnPropertyChanged(nameof(DuplicatePlaceholderText));
            OnPropertyChanged(nameof(CanSearchDuplicateResults));
        }
    }

    public string? ModsRoot
    {
        get => modsRoot;
        private set
        {
            if (SetProperty(ref modsRoot, value))
            {
                OnPropertyChanged(nameof(ModsRootDisplay));
                OnPropertyChanged(nameof(HasModsRoot));
                OnPropertyChanged(nameof(ModsRootActionText));
                RefreshApplicationLocationWarning();
            }
        }
    }

    public string ModsRootDisplay => string.IsNullOrWhiteSpace(ModsRoot) ? UiText.Main_NotSet : ModsRoot;

    public bool HasModsRoot => !string.IsNullOrWhiteSpace(ModsRoot);

    public string ModsRootActionText => HasModsRoot ? UiText.Common_Change : UiText.Main_ChooseFolder;

    public bool IsModsRootAvailable
    {
        get => isModsRootAvailable;
        private set
        {
            if (SetProperty(ref isModsRootAvailable, value))
            {
                OnPropertyChanged(nameof(HasModsRootAvailabilityWarning));
            }
        }
    }

    public bool HasModsRootAvailabilityWarning => HasModsRoot && !IsModsRootAvailable;

    public string StatusText
    {
        get => statusText;
        private set
        {
            if (SetProperty(ref statusText, value)) OnPropertyChanged(nameof(DuplicatePlaceholderText));
        }
    }

    public string DuplicatePlaceholderText => DuplicateSearch.IsActive ? UiText.Duplicate_NoSearchResults
        : IsStatusVisible ? StatusText : UiText.Duplicate_NotScanned;

    public string StatusDetail
    {
        get => statusDetail;
        private set => SetProperty(ref statusDetail, value);
    }

    public double ProgressValue
    {
        get => progressValue;
        private set => SetProperty(ref progressValue, value);
    }

    public double ProgressMaximum
    {
        get => progressMaximum;
        private set => SetProperty(ref progressMaximum, value);
    }

    public int DiscoveredFileCount
    {
        get => discoveredFileCount;
        private set => SetProperty(ref discoveredFileCount, value);
    }

    public int IssueCount
    {
        get => issueCount;
        private set => SetProperty(ref issueCount, value);
    }

    public bool HasResults => resultSession.HasResults;

    public bool CanEditSources => !IsBusy;

    public int DuplicateGroupCount => resultSession.DuplicateGroupCount;

    public int DuplicateFileCount => resultSession.DuplicateFileCount;

    public int SelectedFileCount => resultSession.SelectedFileCount;

    public string DuplicateSizeText => resultSession.DuplicateSizeText;

    public string SelectedSizeText => resultSession.SelectedSizeText;

    public bool ShowExpandAllIcon => resultSession.ShowExpandAllIcon;

    public bool ShowCollapseAllIcon => resultSession.ShowCollapseAllIcon;

    public string ExpandCollapseToolTip => resultSession.ExpandCollapseToolTip;

    public string FileActionStatusText
    {
        get => fileActionStatusText;
        private set
        {
            if (SetProperty(ref fileActionStatusText, value))
            {
                OnPropertyChanged(nameof(HasFileActionStatus));
            }
        }
    }

    public bool HasFileActionStatus => !string.IsNullOrWhiteSpace(FileActionStatusText);

    public bool CanUndoLastDelete => lastDeleteOwner is not ("conflict" or "health") && fileActionService.CanUndoLastDelete;

    private void LoadSettings()
    {
        ReadSavedSettings();

        if (HasModsRoot)
        {
            AddSource(Sources, ModsRoot!);
            AddSource(ConflictSources, ModsRoot!);
        }

        RefreshAvailability();
    }

    public void RefreshSavedFolders()
    {
        if (IsBusy) return;
        if (settingsStore is DuplicateSettingsStore) ReadSavedSettings();
        RefreshAvailability();
        if (IsSettingsVisible && IsFoldersSettings) RefreshGameIndexStatus();
    }

    private void ReadSavedSettings()
    {
        try
        {
            ApplySavedSettings(settingsStore.Load());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SettingsFeedback = UiText.Main_SettingsLoadFailed;
        }
    }

    private void ApplySavedSettings(DuplicateSettings? settings)
    {
        var concurrency = settings?.HashConcurrency ?? DuplicateHashConcurrency.Auto;
        if (!Enum.IsDefined(concurrency)) concurrency = DuplicateHashConcurrency.Auto;
        SetProperty(ref duplicateHashConcurrency, concurrency, nameof(DuplicateHashConcurrency));
        var previousRoot = ModsRoot;
        ModsRoot = NormalizePathOrNull(settings?.ModsRoot) ?? settingsSupport.FindDefaultFolder("Mods");
        packageDepthOverride = settings?.PackageDepthOverride is int limit && limit >= 0
            ? Math.Min(limit, Sims4ModSieve.Core.Health.HealthCheckService.PackageDepthUpperBound) : null;
        if (previousRoot != ModsRoot && IsSettingsVisible) RefreshPackageDepth();
        TrayRoot = NormalizePathOrNull(settings?.TrayRoot);
        ApplyGameIndexSettings(settings);
    }

    private void ShowScanner()
    {
        IsSettingsVisible = false;
        RefreshAvailability();
        IsHomeVisible = false;
        IsConflictVisible = false;
        IsScannerVisible = true;
    }

    private void ShowHome()
    {
        IsSettingsVisible = false;
        IsScannerVisible = false;
        IsConflictVisible = false;
        IsHomeVisible = true;
    }

    private void AddSource()
    {
        var path = folderPicker.PickFolder(UiText.Duplicate_PickScanFolder, ModsRoot);
        if (path is not null)
        {
            AddSource(ActiveSources, path);
            RefreshAvailability();
        }
    }

    private async Task ChangeModsRootAsync()
    {
        var path = folderPicker.PickFolder(UiText.Main_PickModsFolder, ModsRoot);
        var normalizedPath = NormalizePathOrNull(path);
        if (normalizedPath is null)
        {
            return;
        }

        if (!await TrySaveFolderAsync("Mods", normalizedPath))
        {
            fileActionDialogs.ShowProblems(UiText.Main_SettingsNotSaved, [new FileActionFailure(string.Empty, SettingsFeedback)]);
            return;
        }

        ModsRoot = normalizedPath;
        var source = ActiveSources.FirstOrDefault(item => PathRulesEqual(item.Path, normalizedPath));
        if (source is null)
        {
            AddSource(ActiveSources, normalizedPath);
        }
        else
        {
            source.IsEnabled = true;
        }

        RefreshAvailability();
    }

    private void AddSource(ObservableCollection<ScanSourceViewModel> sources, string path)
    {
        var normalizedPath = NormalizePathOrNull(path);
        if (normalizedPath is null
            || sources.Any(source => PathRulesEqual(source.Path, normalizedPath)))
        {
            return;
        }

        sources.Add(new ScanSourceViewModel(normalizedPath));
    }

    private void RemoveSource(object? parameter)
    {
        if (parameter is not ScanSourceViewModel source)
        {
            return;
        }

        ActiveSources.Remove(source);
    }

    private bool CanStartScan() => !IsBusy && Sources.Any(source => source.IsEnabled);

    internal void CancelActiveScan()
    {
        scanCancellation?.Cancel();
        conflictCancellation?.Cancel();
        healthCancellation?.Cancel();
    }

    private async Task<CachingStableFileHasher?> OpenScanCacheAsync() => scanCacheDirectory is { } directory
        ? await Task.Run(() => CachingStableFileHasher.Open(directory)) : null;

    private async Task<DuplicateReport> RunDuplicateScanAsync(DuplicateRunInput input,
        IProgress<DuplicateScanProgress> progress, CachingStableFileHasher? cache, CancellationToken token)
    {
        if (cache is null) return await duplicateRunService.RunAsync(input, progress, token);
        return await cache.RunAsync(hasher => duplicateRunService.RunAsync(
            input with { FileHasher = hasher, Coverage = cache.Coverage }, progress, token), token);
    }

    private static async Task CommitScanCacheAsync(CachingStableFileHasher? cache, CancellationToken token)
    {
        if (cache is null) return;
        // Results are already published. Closing now still cancels any pending cache write.
        try { await Task.Run(() => cache.Commit(token), token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task StartScanAsync()
    {
        var enabledSources = Sources.Where(source => source.IsEnabled).ToArray();
        if (enabledSources.Length == 0)
        {
            return;
        }

        var storage = new WindowsStorageProfile();
        var modsRoot = ModsRoot;
        var externalDisabledPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var input = new DuplicateRunInput(
            enabledSources
                .Select(source => new DuplicateRunSource(source.Path, source.Name))
                .ToArray(),
            modsRoot)
        {
            HashConcurrency = DuplicateHashConcurrency,
            StorageProfile = storage,
            ObserveFile = modsRoot is null ? null : path => ObserveExternalDisabled(path, externalDisabledPaths),
        };

        using var performance = ScanPerformance.Start("重复检测");
        var timingOutcome = "未完成";
        ScanPerformance.Stage? renderingTiming = null;
        ResetResultSession();
        var generation = resultGeneration;
        scanCancellation = new CancellationTokenSource();
        IsBusy = true;
        IsProgressIndeterminate = true;
        IsStatusVisible = true;
        StatusText = UiText.Duplicate_PreparingScan;
        StatusDetail = string.Empty;

        var progressGate = new object();
        var acceptProgress = true;
        var progress = new Progress<DuplicateScanProgress>(value =>
        {
            lock (progressGate)
            {
                if (acceptProgress && generation == resultGeneration) UpdateProgress(value);
            }
        });

        try
        {
            await RefreshAvailabilityAsync(scanCancellation.Token);
            using var cache = await OpenScanCacheAsync();
            DuplicateReport report;
            try
            {
                report = await Task.Run(
                    () => RunDuplicateScanAsync(input, progress, cache, scanCancellation.Token),
                    scanCancellation.Token);
            }
            finally
            {
                lock (progressGate) acceptProgress = false;
            }

            if (generation != resultGeneration) return;
            StatusText = UiText.Duplicate_PreparingResults;
            IsProgressIndeterminate = true;
            IReadOnlyList<DuplicateGroupViewModel> resultGroups;
            using (var preparationTiming = ScanPerformance.Measure("界面 · 生成重复结果模型"))
            {
                resultGroups = await PrepareDuplicateGroupsAsync(report, scanCancellation.Token);
                RecordDuplicateCounts(preparationTiming, report, resultGroups);
            }
            if (generation != resultGeneration) return;
            scanCancellation.Token.ThrowIfCancellationRequested();
            renderingTiming = BeginResultRenderingTiming();
            RecordDuplicateCounts(renderingTiming, report, resultGroups);
            PublishDuplicateResults(report, resultGroups);
            timingOutcome = "完成";
            await RegisterExternalDisabledAsync(modsRoot, enabledSources.Select(source => source.Path),
                externalDisabledPaths, scanCancellation.Token);
            await CommitScanCacheAsync(cache, scanCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            timingOutcome = "已取消";
            if (generation == resultGeneration)
            {
                StatusText = UiText.Duplicate_ScanCancelled;
                StatusDetail = string.Empty;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            timingOutcome = "失败";
            if (generation == resultGeneration)
            {
                StatusText = UiText.Duplicate_ScanFailed;
                StatusDetail = exception.Message;
            }
        }
        finally
        {
            scanCancellation.Dispose();
            scanCancellation = null;
            IsBusy = false;
            IsProgressIndeterminate = false;
            RefreshResultProperties();
            await FinishScanTimingAsync(performance, timingOutcome, renderingTiming, storage);
        }
    }

    private Task<IReadOnlyList<DuplicateGroupViewModel>> PrepareDuplicateGroupsAsync(DuplicateReport report, CancellationToken token) =>
        Task.Run(() => resultSession.PrepareGroups(report.Groups, scanCancellation!.Token), token);

    private static void RecordDuplicateCounts(ScanPerformance.Stage? timing, DuplicateReport report,
        IReadOnlyList<DuplicateGroupViewModel> resultGroups)
    {
        if (timing is null) return;
        timing.Files = report.Groups.Sum(group => (long)group.Files.Count);
        timing.Bytes = report.Groups.Sum(group => group.FileSize * group.Files.Count);
        timing.ResultItems = resultGroups.Count;
    }

    private void PublishDuplicateResults(DuplicateReport report, IReadOnlyList<DuplicateGroupViewModel> resultGroups)
    {
        resultSession.Replace(resultGroups);

        IssueCount = report.Issues.Count;
        DiscoveredFileCount = report.DiscoveredFileCount;
        StatusText = report.DiscoveredFileCount == 0 && report.Issues.Count == 0
            ? UiText.Duplicate_NoModFiles
            : report.DiscoveredFileCount == 0 ? UiText.Duplicate_ScanIncomplete : report.Groups.Count == 0
            ? UiText.Duplicate_NoDuplicates
            : string.Format(UiText.Duplicate_FoundGroups, report.Groups.Count);
        var firstIssue = report.Issues.FirstOrDefault();
        DuplicateLinkTarget = firstIssue?.LinkTarget;
        StatusDetail = firstIssue is null
            ? string.Format(UiText.Duplicate_ScanSummaryComplete, report.DiscoveredFileCount)
            : string.Format(UiText.Duplicate_ScanSummaryIncomplete, report.DiscoveredFileCount, report.Issues.Count)
                + (firstIssue.Code.EndsWith("-failed", StringComparison.Ordinal) ? UiText.Duplicate_IssueUnreadablePrefix : UiText.Duplicate_IssueIncompletePrefix)
                + $"{firstIssue.Path}\n{firstIssue.Message}";
    }

    private void UpdateProgress(DuplicateScanProgress progress)
    {
        StatusText = progress.Phase == DuplicateScanPhase.Hashing && progress.Message.EndsWith('）')
            ? $"{progress.Message}…" : progress.Message;
        DiscoveredFileCount = progress.DiscoveredFileCount;
        IsProgressIndeterminate = progress.TotalItems is null || progress.Phase == DuplicateScanPhase.Discovering;
        if (progress.TotalItems is int total)
        {
            ProgressMaximum = Math.Max(1, total);
            ProgressValue = Math.Min(progress.CompletedItems, ProgressMaximum);
        }

        StatusDetail = progress.Phase switch
        {
            DuplicateScanPhase.Discovering => string.Format(UiText.Duplicate_DiscoveredFiles, progress.DiscoveredFileCount),
            DuplicateScanPhase.Hashing => string.Empty,
            _ => StatusDetail,
        };
    }

    internal event Func<Action?>? DuplicateViewportCaptureRequested;

    private void ToggleAllGroups()
    {
        var restoreViewport = DuplicateViewportCaptureRequested?.Invoke();
        resultSession.ToggleAllGroups();
        restoreViewport?.Invoke();
    }

    private async Task DeleteSelectedAsync()
    {
        if (IsBusy) return;
        var remaining = await RefreshMissingResultMembersAsync(
            Groups.SelectMany(group => group.Files).Where(file => file.IsSelected).Select(file => file.Path), fromConflicts: false);
        if (remaining.Count == 0) return;
        var selectedFiles = Groups
            .SelectMany(group => group.Files
                .Where(file => file.IsSelected && remaining.Contains(file.Path))
                .Select(file => new FileDeletionCandidate(
                    file.Path,
                    file.Size,
                    file.LastWriteTimeUtc,
                    group.GroupLabel,
                    ExpectedIdentity: file.Identity,
                    ExpectedSha256: group.Model.Sha256)))
            .ToArray();
        var fullySelectedGroups = Groups
            .Where(group => group.SelectedCount == group.Files.Count)
            .Select(group => group.GroupLabel)
            .ToArray();
        var snapshot = Groups.Select(group => group.Model).ToArray();
        var deletionGeneration = resultGeneration;
        var relatedConflictSession = conflictSession;
        IsBusy = true;
        try
        {
            var preflight = await Task.Run(() => fileActionService.Preflight(selectedFiles, fullySelectedGroups));
            if (!preflight.CanExecute)
            {
                fileActionDialogs.ShowProblems(UiText.Duplicate_CannotDelete, preflight.Problems);
                return;
            }
            if (!fileActionDialogs.ConfirmDeletion(preflight)) return;

            var result = await fileActionService.DeleteAsync(preflight);
            if (result.CompletedPaths.Count > 0)
            {
                if (deletionGeneration == resultGeneration)
                    RememberDeletion("duplicates", relatedConflictSession, snapshot, deletionGeneration, result.CompletedPaths);
                else fileActionService.ClearLastDelete();
                if (ReferenceEquals(relatedConflictSession, conflictSession) && IsConflictComplete)
                {
                    await UpdateConflictFilePathsAsync(relatedConflictSession, result.CompletedPaths, restore: false);
                }
                if (deletionGeneration == resultGeneration)
                {
                    await DuplicateSearchRefreshTask;
                    var removed = result.CompletedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    await ShowDuplicateRemovalAsync(removed, () =>
                    {
                        if (deletionGeneration == resultGeneration) resultSession.RemoveCompletedPaths(snapshot, removed);
                    });
                    FileActionStatusText = string.Format(UiText.Duplicate_MovedToRecycleBin, result.CompletedPaths.Count);
                }
            }

            ShowFileActionFailures(result, "删除");
        }
        finally
        {
            IsBusy = false;
            RefreshResultProperties();
        }
    }

    private Task ShowDuplicateRemovalAsync(IReadOnlySet<string> paths, Action apply)
    {
        if (DuplicateRemovalTransitionRequested is { } transition) return transition(paths, apply);
        apply();
        return Task.CompletedTask;
    }

    private async Task UndoLastDeleteAsync()
    {
        if (!fileActionService.CanUndoLastDelete)
        {
            return;
        }

        var snapshot = lastDeleteSnapshot;
        var generation = lastDeleteResultGeneration;
        var relatedSession = lastDeleteConflictSession;
        var relatedHealthSession = lastDeleteHealthSession;
        var owner = lastDeleteOwner;
        var restoreViewport = ConflictViewportCaptureRequested?.Invoke(false);
        IsBusy = true;
        try
        {
            var result = await fileActionService.UndoLastDeleteAsync();
            if (result.CompletedPaths.Count > 0)
            {
                var (duplicatePaths, conflictPaths, directoryCount, refreshManagement) = ResolveRestoredPaths(result, owner);
                if (refreshManagement) await RefreshFileManagementAsync();
                SynchronizeRestoredFiles(result, relatedHealthSession, snapshot, generation, duplicatePaths);

                if (ReferenceEquals(relatedSession, conflictSession) && IsConflictComplete)
                {
                    await UpdateConflictFilePathsAsync(conflictSession, conflictPaths, restore: true, restoreViewport);
                }
                var restoredText = RestorationFeedback(result, directoryCount);
                if (owner is "disabled" or "ignored")
                {
                    await RefreshFileManagementAsync();
                    FileManagementFeedback = string.Join("\n", new[] { restoredText, FileManagementFeedback }.Where(text => text.Length > 0));
                }
                else if (owner == "conflict" && ReferenceEquals(relatedSession, conflictSession)) ConflictFileActionStatusText = restoredText;
                else if (owner == "health" && ReferenceEquals(relatedHealthSession, healthSession)) healthSession.ActionStatus = restoredText;
                else if (owner is not ("conflict" or "health") && generation == resultGeneration) FileActionStatusText = restoredText;
            }

            if (owner == "health" && result.Failures.Count > 0) ShowHealthActionError(DistinctFailureMessages(result.Failures));
            else ShowFileActionFailures(result, "恢复");

            if (!fileActionService.CanUndoLastDelete)
            {
                lastDeleteSnapshot = null;
            }
        }
        finally
        {
            IsBusy = false;
            RefreshResultProperties();
        }
    }

    private (IReadOnlyList<string> DuplicatePaths, IReadOnlyList<string> ConflictPaths, int DirectoryCount, bool RefreshManagement)
        ResolveRestoredPaths(FileActionBatchResult result, string? owner)
    {
        var directoryPaths = (result.RestoredRecords ?? []).Where(record => record.Item.TargetKind == FileActionTargetKind.EmptyDirectory)
            .Select(record => record.Item.OriginalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> duplicatePaths = result.CompletedPaths.Where(path => !directoryPaths.Contains(path)).ToArray();
        IReadOnlyList<string> conflictPaths = duplicatePaths;
        var refreshManagement = false;
        if (owner is "conflict" or "health")
        {
            var disabledByPath = (result.RestoredRecords ?? []).Where(record => record.DisabledMod is not null)
                .ToDictionary(record => record.Item.OriginalPath, record => record.DisabledMod!, StringComparer.OrdinalIgnoreCase);
            conflictPaths = duplicatePaths.Select(path => disabledByPath.TryGetValue(path, out var disabled)
                ? disabled.OriginalPath : path).ToArray();
            refreshManagement = disabledByPath.Count > 0;
        }
        if (owner == "ignored")
        {
            var records = (result.RestoredRecords ?? []).Where(record => record.DisabledMod is null).ToArray();
            duplicatePaths = records.Where(record => MatchesDuplicateHistoryFile(record.Item.OriginalPath, record.Size, record.LastWriteTimeUtc))
                .Select(record => record.Item.OriginalPath).ToArray();
            conflictPaths = records.Where(record => conflictSession.MatchesOriginalFile(record.Item.OriginalPath, record.Size,
                record.LastWriteTimeUtc)).Select(record => record.Item.OriginalPath).ToArray();
        }
        return (duplicatePaths, conflictPaths, directoryPaths.Count, refreshManagement);
    }

    private void SynchronizeRestoredFiles(FileActionBatchResult result, HealthResultSession? relatedHealthSession,
        IReadOnlyList<DuplicateGroup>? snapshot, int generation, IReadOnlyList<string> duplicatePaths)
    {
        if (ReferenceEquals(relatedHealthSession, healthSession))
        {
            if (result.RestoredRecords is { Count: > 0 } records) SynchronizeHealthRestoredRecords(records);
            else healthSession.ApplyRestoredPaths(HealthReport?.Issues.Where(issue => issue.TargetKind == Sims4ModSieve.Core.Health.HealthTargetKind.File
                && result.CompletedPaths.Contains(healthSession.CurrentPath(issue), StringComparer.OrdinalIgnoreCase)).Select(issue => issue.Path) ?? []);
        }
        if (snapshot is not null && generation == resultGeneration)
        {
            RestoreDuplicateHistory(duplicatePaths);
        }
    }

    private static string RestorationFeedback(FileActionBatchResult result, int directoryCount)
    {
        var targetLabel = directoryCount == result.CompletedPaths.Count ? UiText.Main_RestoredEmptyFolders : directoryCount > 0 ? UiText.Main_RestoredItems : UiText.Main_RestoredFiles;
        return result.Failures.Count == 0
            ? string.Format(UiText.Main_Restored, result.CompletedPaths.Count, targetLabel)
            : string.Format(UiText.Main_RestoredPartly, result.CompletedPaths.Count, targetLabel);
    }

    private void ShowFileActionFailures(FileActionBatchResult result, string action)
    {
        if (action == "删除") SynchronizeHealthDeletedPaths(result.CompletedPaths);
        if (result.Failures.Count == 0) return;
        if (result.CompletedPaths.Count == 0)
        {
            fileActionDialogs.ShowFileActionResultProblems(string.Format(UiText.Main_ActionFailed, action), result.Failures);
            return;
        }

        var completed = result.CompletedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasFailedFiles = result.Failures.Any(failure => failure.Path.Length > 0 && !completed.Contains(failure.Path));
        fileActionDialogs.ShowFileActionResultProblems(hasFailedFiles ? string.Format(UiText.Main_ActionFailedForSome, action) : string.Format(UiText.Main_ActionNeedsAttention, action), result.Failures);
    }

    private void OnSourcesChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (eventArgs.OldItems is not null)
            foreach (ScanSourceViewModel source in eventArgs.OldItems)
                source.PropertyChanged -= OnSourcePropertyChanged;
        if (eventArgs.NewItems is not null)
            foreach (ScanSourceViewModel source in eventArgs.NewItems)
                source.PropertyChanged += OnSourcePropertyChanged;

        if (ReferenceEquals(sender, Sources))
        {
            if (Sources.Count == 0) ResetResultSession();
            OnPropertyChanged(nameof(Sources));
            StartScanCommand?.RaiseCanExecuteChanged();
        }
        else
        {
            if (ConflictSources.Count == 0) ResetConflictSession();
            RefreshHealthSourceWarnings();
            OnPropertyChanged(nameof(ConflictSources));
            StartConflictScanCommand?.RaiseCanExecuteChanged();
            StartHealthScanCommand?.RaiseCanExecuteChanged();
        }
        RefreshApplicationLocationWarning();
        RefreshLinkTargetActions();
    }

    private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(ScanSourceViewModel.IsEnabled))
        {
            StartScanCommand.RaiseCanExecuteChanged();
            StartConflictScanCommand?.RaiseCanExecuteChanged();
            StartHealthScanCommand?.RaiseCanExecuteChanged();
            RefreshApplicationLocationWarning();
            RefreshLinkTargetActions();
        }
    }

    internal Task AvailabilityRefresh { get; private set; } = Task.CompletedTask;
    private int availabilityGeneration;
    private bool trayAvailable;

    private void RefreshAvailability()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        AvailabilityRefresh = !OnDispatcher && dispatcher?.CheckAccess() == true
            ? dispatcher.InvokeAsync(() => RefreshAvailabilityAsync()).Task.Unwrap()
            : RefreshAvailabilityAsync();
    }

    private async Task RefreshAvailabilityAsync(CancellationToken token = default)
    {
        var generation = ++availabilityGeneration;
        var sources = Sources.Concat(ConflictSources).ToArray();
        var mods = ModsRoot;
        var tray = TrayRoot;
        var paths = sources.Select(source => source.Path).Append(mods).Append(tray)
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        HashSet<string> Probe() => paths.Where(Directory.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var available = OnDispatcher ? await Task.Run(Probe).WaitAsync(token) : Probe();
        if (generation != availabilityGeneration) return;
        foreach (var source in sources) source.IsAvailable = available.Contains(source.Path);
        IsModsRootAvailable = mods is not null && available.Contains(mods);
        trayAvailable = tray is not null && available.Contains(tray);
        OnPropertyChanged(nameof(HasTrayRootAvailabilityWarning));
        RefreshHealthSourceWarnings();
    }

    private static bool OnDispatcher =>
        SynchronizationContext.Current is System.Windows.Threading.DispatcherSynchronizationContext;

    private Task<bool> TrySaveFolderAsync(string kind, string? path) => TryUpdateSettingsAsync(settings =>
        kind == "Mods" ? settings with
        {
            ModsRoot = path, Sources = [],
            PackageDepthOverride = PathRulesEqual(ModsRoot ?? "", path ?? "") ? settings.PackageDepthOverride : null,
        } : settings with { TrayRoot = path, Sources = [] });

    private async Task<bool> TryUpdateSettingsAsync(Func<DuplicateSettings, DuplicateSettings> update)
    {
        var previous = settingsSaveQueue;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settingsSaveQueue = gate.Task;
        // 轻量配置保存走独立串行状态，避免触发全局 IsBusy 让整页导航和按钮短暂闪灰。
        var wasSaving = activeSettingsSaves > 0;
        activeSettingsSaves++;
        if (!wasSaving) OnPropertyChanged(nameof(IsSavingSettings));
        try
        {
            await previous;
            var current = new DuplicateSettings(ModsRoot, [], TrayRoot)
            {
                PackageDepthOverride = packageDepthOverride,
                HashConcurrency = DuplicateHashConcurrency, UseGameBaseInfo = UseGameBaseInfo, GameRoot = savedGameRoot,
            };
            DuplicateSettings Save()
            {
                if (settingsStore is DuplicateSettingsStore disk) return disk.Update(update);
                var next = update(current);
                settingsStore.Save(next);
                return next;
            }

            ApplySavedSettings(OnDispatcher ? await Task.Run(Save) : Save());
            RefreshAvailability();
            SettingsFeedback = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SettingsFeedback = UiText.Main_SettingsSaveFailedHint;
            return false;
        }
        finally
        {
            activeSettingsSaves--;
            if (activeSettingsSaves == 0) OnPropertyChanged(nameof(IsSavingSettings));
            gate.TrySetResult();
        }
    }

    private static string? NormalizePathOrNull(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            return string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)
                ? fullPath
                : Path.TrimEndingDirectorySeparator(fullPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool PathRulesEqual(string first, string second) =>
        StringComparer.OrdinalIgnoreCase.Equals(first, second);

    private void ReportUnexpectedError(string title, Exception exception)
    {
        IsBusy = false;
        unexpectedErrorHandler.Report(title, exception);
        RefreshResultProperties();
    }

    private void OnResultSessionPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (string.IsNullOrWhiteSpace(eventArgs.PropertyName))
        {
            OnPropertyChanged(null);
        }
        else
        {
            OnPropertyChanged(eventArgs.PropertyName);
            if (eventArgs.PropertyName == nameof(HasResults)) OnPropertyChanged(nameof(CanSearchDuplicateResults));
            if (eventArgs.PropertyName == nameof(VisibleDuplicateGroups))
            {
                OnPropertyChanged(nameof(ShowDuplicatePlaceholder));
                OnPropertyChanged(nameof(DuplicatePlaceholderText));
            }
        }

        RefreshResultCommands();
    }

    private void ResetResultSession()
    {
        resultGeneration++;
        scanCancellation?.Cancel();
        if (lastDeleteOwner is not ("conflict" or "health")) ClearFileActionHistory();
        FileActionStatusText = string.Empty;
        resultSession.Reset();
        IssueCount = 0;
        DiscoveredFileCount = 0;
        ProgressValue = 0;
        ProgressMaximum = 1;
        IsProgressIndeterminate = false;
        IsStatusVisible = false;
        StatusText = string.Empty;
        StatusDetail = string.Empty;
        DuplicateLinkTarget = null;
    }

    private void ClearFileActionHistory()
    {
        fileActionService.ClearLastDelete();
        lastDeleteSnapshot = null;
        lastDeleteOwner = null;
        lastDeleteConflictSession = null;
        lastDeleteHealthSession = null;
        FileActionStatusText = string.Empty;
        OnPropertiesChanged(nameof(CanUndoConflictDelete), nameof(CanUndoLastDelete));
        RefreshHealthResults();
        UndoLastDeleteCommand.RaiseCanExecuteChanged();
    }

    private void RefreshResultProperties()
    {
        OnPropertiesChanged(nameof(CanUndoConflictDelete), nameof(CanUndoLastDelete));
        RefreshHealthResults();
        RefreshResultCommands();
    }

    private void RefreshResultCommands()
    {
        RaiseCanExecuteChanged(ApplySuggestionsCommand, ClearSelectionCommand, ToggleAllGroupsCommand, ToggleAllConflictGroupsCommand);
        RaiseCanExecuteChanged(DeleteSelectedCommand, UndoLastDeleteCommand);
    }

    private void RefreshCommands()
    {
        RaiseCanExecuteChanged(GoHomeCommand, OpenDuplicateScannerCommand, OpenConflictCommand, AddSourceCommand,
            ScanLinkTargetCommand, RemoveSourceCommand, CancelScanCommand,
            CancelConflictScanCommand, ConflictBackCommand, OpenConflictSectionCommand, IgnoreConflictCommand,
            OpenConflictRelationshipsCommand, JumpToConflictGroupCommand, OpenConflictDuplicatesCommand,
            DeleteConflictFileCommand, ToggleConflictFileEnabledCommand);
        RaiseCanExecuteChanged(ChangeModsRootCommand, StartScanCommand, StartConflictScanCommand,
            DeleteSelectedConflictFilesCommand, DisableSelectedConflictFilesCommand);
        RefreshHealthResults();
        RefreshSettingsCommands();
        RefreshManagementCommands();
        RefreshResultCommands();
    }

    private static bool MatchesDisabledStamp(DisabledModRecord record, long? length, DateTime? lastWriteUtc, FileIdentity? identity) =>
        record.Identity is not null && record.Size == length && record.LastWriteTimeUtc == lastWriteUtc && record.Identity == identity;

    private static bool MatchesDisabledRecord(DisabledModRecord record, string path, long? length, DateTime? lastWriteUtc, FileIdentity? identity) =>
        PathRulesEqual(record.OriginalPath, path) && MatchesDisabledStamp(record, length, lastWriteUtc, identity);

    private DisabledModRecord? FindSieveDisabledRecord(string path, long? length, DateTime? lastWriteUtc, FileIdentity? identity) =>
        SieveDisabledRecords.FirstOrDefault(record => MatchesDisabledRecord(record, path, length, lastWriteUtc, identity));

    private bool MatchesDuplicateHistoryFile(string path, long size, DateTime? lastWriteUtc) =>
        duplicateHistorySnapshot.SelectMany(group => group.Files).Any(file =>
            PathRulesEqual(file.Path, path) && file.Size == size && file.LastWriteTimeUtc == lastWriteUtc);

    private static string DistinctFailureMessages(IEnumerable<FileActionFailure> failures) =>
        string.Join("\n", failures.Select(failure => failure.Message).Distinct());

    private void TryCopyText(string text, Action onError, Action? onSuccess = null)
    {
        try { conflictDetailsCopy(text); }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException)
        {
            onError();
            return;
        }
        onSuccess?.Invoke();
    }

    private static void RaiseCanExecuteChanged(params ReadOnlySpan<RelayCommand?> commands)
    {
        foreach (var command in commands) command?.RaiseCanExecuteChanged();
    }

    private static void RaiseCanExecuteChanged(params ReadOnlySpan<AsyncRelayCommand?> commands)
    {
        foreach (var command in commands) command?.RaiseCanExecuteChanged();
    }
}
