using System.IO;
using System.Windows;
using System.Windows.Threading;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Diagnostics;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

public enum CacheClearState { Idle, Clearing, Cleared }

public sealed partial class MainWindowViewModel
{
    private readonly SettingsSupportService settingsSupport;
    private bool isSettingsVisible;
    private string settingsSection = "folders";
    private string? trayRoot;
    private DuplicateHashConcurrency duplicateHashConcurrency;
    private DuplicateHashConcurrency? pendingHashConcurrency;
    private string settingsFeedback = string.Empty;
    private string modsFolderFeedback = string.Empty;
    private string trayFolderFeedback = string.Empty;
    private string diagnosticsFeedback = string.Empty;
    private string aiFeedback = string.Empty;
    private bool isAiPromptCopied;
    private string aboutFeedback = string.Empty;
    private string creditsFeedback = string.Empty;
    private string cacheSize = string.Empty;
    private string cacheFeedback = string.Empty;
    private CacheClearState cacheClearStatus;
    private string licenseText = string.Empty;
    private string? licenseDocument;
    private IReadOnlyList<DiagnosticLog> diagnosticLogs = [];
    private string latestScanTiming = UiText.ScanTiming_None;
    private DefaultFolderCandidate? defaultFolderCandidate;

    public sealed record DefaultFolderCandidate(string Kind, string Path);

    public RelayCommand OpenSettingsCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsSectionCommand { get; private set; } = null!;
    public AsyncRelayCommand ChangeDefaultModsRootCommand { get; private set; } = null!;
    public AsyncRelayCommand ChangeTrayRootCommand { get; private set; } = null!;
    public AsyncRelayCommand ClearTrayRootCommand { get; private set; } = null!;
    public RelayCommand FindDefaultFolderCommand { get; private set; } = null!;
    public AsyncRelayCommand ApplyDefaultFolderCandidateCommand { get; private set; } = null!;
    public RelayCommand CancelDefaultFolderCandidateCommand { get; private set; } = null!;
    public RelayCommand OpenModsFolderCommand { get; private set; } = null!;
    public RelayCommand OpenTrayFolderCommand { get; private set; } = null!;
    public AsyncRelayCommand RefreshDiagnosticsCommand { get; private set; } = null!;
    public AsyncRelayCommand CopyDiagnosticsCommand { get; private set; } = null!;
    public RelayCommand CopyAiPromptCommand { get; private set; } = null!;
    public RelayCommand OpenAiFolderCommand { get; private set; } = null!;
    public AsyncRelayCommand CopyScanTimingCommand { get; private set; } = null!;
    public RelayCommand OpenLogFolderCommand { get; private set; } = null!;
    public RelayCommand OpenFeedbackCommand { get; private set; } = null!;
    public RelayCommand OpenProjectCommand { get; private set; } = null!;
    public RelayCommand OpenAfdianCommand { get; private set; } = null!;
    public RelayCommand OpenLicenseCommand { get; private set; } = null!;
    public AsyncRelayCommand ClearCacheCommand { get; private set; } = null!;

    public bool IsSettingsVisible { get => isSettingsVisible; private set => SetProperty(ref isSettingsVisible, value); }
    public string SettingsSection => settingsSection;
    public bool IsFoldersSettings { get => settingsSection == "folders"; set { if (value && !IsBusy) SelectSettingsSection("folders"); } }
    public bool IsDiagnosticsSettings { get => settingsSection == "diagnostics"; set { if (value && !IsBusy) SelectSettingsSection("diagnostics"); } }
    public bool IsAiSettings { get => settingsSection == "ai"; set { if (value && !IsBusy) SelectSettingsSection("ai"); } }
    public bool IsAboutSettings { get => settingsSection == "about"; set { if (value && !IsBusy) SelectSettingsSection("about"); } }
    public bool IsCreditsSettings { get => settingsSection == "credits"; set { if (value && !IsBusy) SelectSettingsSection("credits"); } }
    public IReadOnlyList<string> SupporterNames { get; private set; } = [];
    public bool HasSupporters => SupporterNames.Count > 0;
    public string? TrayRoot
    {
        get => trayRoot;
        private set
        {
            if (!SetProperty(ref trayRoot, value)) return;
            OnPropertiesChanged(nameof(TrayRootDisplay), nameof(HasTrayRoot),
                nameof(TrayRootActionText), nameof(HasTrayRootAvailabilityWarning),
                nameof(HealthPlaceholderText), nameof(HealthStatus), nameof(ConflictWorkStatus));
            RaiseCanExecuteChanged(StartHealthScanCommand);
            RefreshApplicationLocationWarning();
        }
    }
    public string TrayRootDisplay => TrayRoot ?? UiText.Settings_NotSet;
    public bool HasTrayRoot => TrayRoot is not null;
    public string TrayRootActionText => HasTrayRoot ? UiText.Common_Change : UiText.Settings_ChooseFolder;
    public bool HasTrayRootAvailabilityWarning => HasTrayRoot && !trayAvailable;
    public string ApplicationLocationWarning => settingsSupport.GetApplicationLocationWarning(ModsRoot, TrayRoot,
        Sources.Concat(ConflictSources).Where(source => source.IsEnabled).Select(source => source.Path));
    public bool HasApplicationLocationWarning => ApplicationLocationWarning.Length > 0;

    private void RefreshApplicationLocationWarning()
    {
        OnPropertyChanged(nameof(ApplicationLocationWarning));
        OnPropertyChanged(nameof(HasApplicationLocationWarning));
    }
    public string SettingsFeedback { get => settingsFeedback; private set => SetProperty(ref settingsFeedback, value); }
    public DuplicateHashConcurrency DuplicateHashConcurrency
    {
        get => pendingHashConcurrency ?? duplicateHashConcurrency;
        set
        {
            if (value == (pendingHashConcurrency ?? duplicateHashConcurrency) || IsBusy || !Enum.IsDefined(value)) return;
            pendingHashConcurrency = value;
            PendingSettingChange = ObserveSettingChangeAsync(SaveConcurrencyAsync(value));
        }
    }

    private int detectedPackageDepth = HealthCheckService.MaxPackageDepth;
    private int? packageDepthOverride;
    private int? pendingPackageDepth;
    private int depthChange;

    public int PackageDepth
    {
        get => pendingPackageDepth ?? packageDepthOverride ?? detectedPackageDepth;
        set
        {
            value = Math.Clamp(value, 0, HealthCheckService.PackageDepthUpperBound);
            if (IsBusy || value == PackageDepth) return;
            pendingPackageDepth = value;
            OnPropertyChanged();
            PendingSettingChange = ObserveSettingChangeAsync(SavePackageDepthAsync(value, ++depthChange));
        }
    }

    private async Task SavePackageDepthAsync(int value, int change)
    {
        try
        {
            await TryUpdateSettingsAsync(settings => settings with { PackageDepthOverride = value, Sources = [] });
        }
        finally
        {
            if (depthChange == change)
            {
                pendingPackageDepth = null;
                OnPropertyChanged(nameof(PackageDepth));
            }
        }
    }

    private void RefreshPackageDepth()
    {
        detectedPackageDepth = HealthCheckService.MaxPackageDepth;
        OnPropertyChanged(nameof(PackageDepth));
        if (ModsRoot is { } root && packageDepthOverride is null)
            _ = DetectPackageDepthAsync(root);
    }

    private async Task DetectPackageDepthAsync(string root)
    {
        var depth = await Task.Run(() => HealthGameSettings.ReadPackageDepth(root));
        if (ModsRoot != root || packageDepthOverride is not null || pendingPackageDepth is not null) return;
        SetProperty(ref detectedPackageDepth, depth, nameof(PackageDepth));
    }

    internal Task PendingSettingChange { get; private set; } = Task.CompletedTask;

    private async Task ObserveSettingChangeAsync(Task save)
    {
        try { await save; }
        catch (Exception exception) { ReportUnexpectedError(UiText.Settings_NotSaved, exception); }
    }

    private AsyncRelayCommand SaveCommand(Func<Task> save) =>
        new(() => PendingSettingChange = save(), exception => ReportUnexpectedError(UiText.Settings_NotSaved, exception), () => !IsBusy);

    private async Task SaveConcurrencyAsync(DuplicateHashConcurrency value)
    {
        try
        {
            if (!await TryUpdateSettingsAsync(settings => settings with { HashConcurrency = value, Sources = [] }))
            {
                if (pendingHashConcurrency == value) pendingHashConcurrency = null;
                OnPropertyChanged(nameof(DuplicateHashConcurrency));
            }
        }
        finally
        {
            if (pendingHashConcurrency == value) pendingHashConcurrency = null;
        }
    }

    public string ModsFolderFeedback { get => modsFolderFeedback; private set => SetProperty(ref modsFolderFeedback, value); }
    public string TrayFolderFeedback { get => trayFolderFeedback; private set => SetProperty(ref trayFolderFeedback, value); }
    public string DiagnosticsFeedback { get => diagnosticsFeedback; private set => SetProperty(ref diagnosticsFeedback, value); }
    public string AiFeedback { get => aiFeedback; private set => SetProperty(ref aiFeedback, value); }
    public bool IsAiPromptCopied { get => isAiPromptCopied; private set => SetProperty(ref isAiPromptCopied, value); }
    public string AiPrompt => string.Format(UiText.Settings_AiPrompt, settingsSupport.ApplicationDirectory).ReplaceLineEndings();
    public string AboutFeedback { get => aboutFeedback; private set => SetProperty(ref aboutFeedback, value); }
    public string CreditsFeedback { get => creditsFeedback; private set => SetProperty(ref creditsFeedback, value); }
    public string CacheSize { get => cacheSize; private set => SetProperty(ref cacheSize, value); }
    public string CacheFeedback { get => cacheFeedback; private set => SetProperty(ref cacheFeedback, value); }
    public CacheClearState CacheClearStatus { get => cacheClearStatus; private set => SetProperty(ref cacheClearStatus, value); }
    public string LicenseText { get => licenseText; private set => SetProperty(ref licenseText, value); }
    public bool HasLicenseText => !string.IsNullOrEmpty(LicenseText);
    public string ProductVersion => settingsSupport.ProductVersion;
    public IReadOnlyList<DiagnosticLog> DiagnosticLogs => diagnosticLogs;
    public string LatestScanTiming
    {
        get => latestScanTiming;
        private set
        {
            if (SetProperty(ref latestScanTiming, value)) UpdateScanTimingPresentation(value);
        }
    }
    public bool HasNoDiagnosticErrors => !diagnosticLogs.Any(log => log.HasContent || log.ReadFailed);
    public string DiagnosticText => HasNoDiagnosticErrors ? UiText.Settings_NoErrors : settingsSupport.BuildDiagnosticText(diagnosticLogs);
    public DefaultFolderCandidate? FolderCandidate => defaultFolderCandidate;
    public bool HasModsFolderCandidate => defaultFolderCandidate?.Kind == "Mods";
    public bool HasTrayFolderCandidate => defaultFolderCandidate?.Kind == "Tray";
    public bool HasGameFolderCandidate => defaultFolderCandidate?.Kind == "Game";

    public event Action? GameInfoSettingsRequested;

    private RelayCommand SettingsCommand(Action action) => new(_ =>
    {
        if (!IsBusy) action();
    }, _ => !IsBusy);

    private void InitializeSettings()
    {
        SupporterNames = settingsSupport.ReadSupporters();
        OpenSettingsCommand = new(section =>
        {
            if (IsBusy) return;
            ShowSettings();
            if (section is "files") SelectSettingsSection("files");
            else if (section is "game")
            {
                SelectSettingsSection("folders");
                GameInfoSettingsRequested?.Invoke();
            }
        }, _ => !IsBusy);
        SelectSettingsSectionCommand = new(section =>
        {
            if (!IsBusy) SelectSettingsSection(section as string);
        }, _ => !IsBusy);
        ChangeDefaultModsRootCommand = SaveCommand(() => ChooseFolderAsync("Mods", UiText.Settings_ChooseDefaultModsFolder, ModsRoot));
        ChangeTrayRootCommand = SaveCommand(() => ChooseFolderAsync("Tray", UiText.Settings_ChooseTrayFolder, TrayRoot));
        InitializeGameIndexSettings();
        ClearTrayRootCommand = SaveCommand(() => SaveFolderAsync("Tray", null));
        FindDefaultFolderCommand = new(kind =>
        {
            if (!IsBusy && kind is "Mods" or "Tray" or "Game") FindDefaultFolder((string)kind);
        }, _ => !IsBusy);
        ApplyDefaultFolderCandidateCommand = SaveCommand(ApplyDefaultFolderCandidateAsync);
        CancelDefaultFolderCandidateCommand = SettingsCommand(CancelDefaultFolderCandidate);
        OpenModsFolderCommand = SettingsCommand(() => RunFolderOperation("Mods", () => settingsSupport.OpenFolder(ModsRoot ?? string.Empty)));
        OpenTrayFolderCommand = SettingsCommand(() => RunFolderOperation("Tray", () => settingsSupport.OpenFolder(TrayRoot ?? string.Empty)));
        ClearCacheCommand = new(ClearCacheAsync, _ =>
        {
            CacheClearStatus = CacheClearState.Idle;
            CacheFeedback = UiText.Settings_ClearCacheIncomplete;
        }, () => !IsBusy && scanCacheDirectory is not null);
        RefreshDiagnosticsCommand = new(RefreshDiagnosticsAsync, _ => DiagnosticsFeedback = UiText.Settings_ReadDiagnosticsFailed, () => !IsBusy);
        CopyDiagnosticsCommand = new(async () =>
        {
            await RefreshDiagnosticsAsync();
            RunSettingsOperation(() => settingsSupport.CopyDiagnosticText(diagnosticLogs),
                message => DiagnosticsFeedback = message, UiText.Settings_DiagnosticsCopied, UiText.Settings_CopyFailed);
        }, _ => DiagnosticsFeedback = UiText.Settings_CopyFailed, () => !IsBusy);
        CopyScanTimingCommand = new AsyncRelayCommand(async () =>
        {
            LatestScanTiming = await settingsSupport.ReadLatestScanTimingAsync();
            RunSettingsOperation(() => settingsSupport.CopyScanTiming(ScanTimingText),
                message => DiagnosticsFeedback = message, UiText.Settings_ScanTimingCopied, UiText.Settings_CopyFailed);
        }, _ => DiagnosticsFeedback = UiText.Settings_CopyFailed, () => !IsBusy);
        var copyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        copyTimer.Tick += (_, _) =>
        {
            copyTimer.Stop();
            IsAiPromptCopied = false;
        };
        CopyAiPromptCommand = SettingsCommand(() =>
        {
            copyTimer.Stop();
            RunSettingsOperation(() => settingsSupport.CopyAiPrompt(AiPrompt),
                message => AiFeedback = message, string.Empty, UiText.Settings_CopyFailed);
            IsAiPromptCopied = AiFeedback.Length == 0;
            if (IsAiPromptCopied) copyTimer.Start();
        });
        OpenAiFolderCommand = SettingsCommand(() => RunSettingsOperation(() => settingsSupport.OpenFolder(settingsSupport.ApplicationDirectory),
            message => AiFeedback = message, string.Empty, UiText.Settings_OpenFolderFailed));
        OpenLogFolderCommand = SettingsCommand(() => RunSettingsOperation(() => settingsSupport.OpenFolder(settingsSupport.LogDirectory),
            message => DiagnosticsFeedback = message, string.Empty, UiText.Settings_OpenLogFolderFailed));
        OpenFeedbackCommand = SettingsCommand(() => RunSettingsOperation(() => settingsSupport.OpenProjectPage(feedback: true),
            message => DiagnosticsFeedback = message, string.Empty, UiText.Settings_OpenFeedbackFailed));
        OpenProjectCommand = SettingsCommand(() => RunSettingsOperation(() => settingsSupport.OpenProjectPage(),
            message => AboutFeedback = message, string.Empty, UiText.Settings_OpenProjectFailed));
        OpenAfdianCommand = SettingsCommand(() => RunSettingsOperation(settingsSupport.OpenAfdianPage,
            message => CreditsFeedback = message, string.Empty, UiText.Settings_OpenAfdianFailed));
        OpenLicenseCommand = new(document =>
        {
            if (IsBusy || document is not ("LICENSE" or "THIRD-PARTY-NOTICES.md")) return;
            RunSettingsOperation(() =>
            {
                if (licenseDocument == (string)document)
                {
                    LicenseText = string.Empty;
                    licenseDocument = null;
                }
                else
                {
                    LicenseText = settingsSupport.OpenLicenseDocument((string)document);
                    licenseDocument = (string)document;
                }
                OnPropertyChanged(nameof(HasLicenseText));
            }, message => AboutFeedback = message, string.Empty, UiText.Settings_ReadLicenseFailed);
        }, _ => !IsBusy);
    }

    private void ShowSettings()
    {
        RefreshSavedFolders();
        IsHomeVisible = false;
        IsScannerVisible = false;
        IsConflictVisible = false;
        IsSettingsVisible = true;
        RefreshActiveSettingsSection();
    }

    private void SelectSettingsSection(string? section)
    {
        if (section is not ("folders" or "files" or "diagnostics" or "ai" or "about" or "credits") || section == settingsSection) return;
        settingsSection = section;
        OnPropertiesChanged(nameof(SettingsSection), nameof(IsFoldersSettings), nameof(IsDiagnosticsSettings),
            nameof(IsAiSettings), nameof(IsAboutSettings), nameof(IsCreditsSettings), nameof(IsFileManagementSettings));
        RefreshActiveSettingsSection();
    }

    private void RefreshActiveSettingsSection()
    {
        if (IsDiagnosticsSettings) RefreshDiagnosticsCommand.Execute(null);
        if (IsFileManagementSettings) StartFileManagementRefresh();
        if (!IsFoldersSettings) return;
        RefreshPackageDepth();
        RefreshCacheSize();
        RefreshGameIndexStatus();
    }

    private void RefreshCacheSize()
    {
        var size = scanCacheDirectory is { } directory ? SqliteSha256Cache.GetSize(directory) : null;
        CacheSize = size is { } bytes ? DuplicateGroupViewModel.FormatBytes(bytes).Replace(" ", string.Empty) : UiText.Settings_CacheSizeUnavailable;
    }

    private async Task ClearCacheAsync()
    {
        var cleared = false;
        IsBusy = true;
        try
        {
            if (!fileActionDialogs.ConfirmFiles(UiText.Settings_ClearCache, UiText.Settings_ClearCacheConfirm))
                return;
            CacheFeedback = string.Empty;
            CacheClearStatus = CacheClearState.Clearing;
            var directory = scanCacheDirectory!;
            var clear = Task.Run(() => SqliteSha256Cache.Clear(directory));
            await Task.WhenAll(clear, Task.Delay(240));
            cleared = await clear;
            if (!cleared)
                CacheFeedback = string.Format(UiText.Settings_ClearCacheFailed, SqliteSha256Cache.DatabasePath(directory));
        }
        finally
        {
            IsBusy = false;
            RefreshCacheSize();
            CacheClearStatus = cleared ? CacheClearState.Cleared : CacheClearState.Idle;
        }
        if (!cleared) return;
        await Task.Delay(TimeSpan.FromSeconds(2));
        CacheClearStatus = CacheClearState.Idle;
    }

    private async Task ChooseFolderAsync(string kind, string title, string? initialDirectory)
    {
        string? path = null;
        RunFolderOperation(kind, () => path = folderPicker.PickFolder(title, initialDirectory));
        if (path is null) return;
        if (kind == "Game") await SaveGameRootAsync(path);
        else await SaveFolderAsync(kind, path);
    }

    private async Task SaveFolderAsync(string kind, string? path)
    {
        var normalized = NormalizePathOrNull(path);
        if (path is not null && normalized is null)
        {
            SetFolderFeedback(kind, UiText.Settings_InvalidFolderPath);
            return;
        }
        if (!await TrySaveFolderAsync(kind, normalized)) return;
        SetFolderFeedback(kind, string.Empty);
        CancelDefaultFolderCandidate();
    }

    private void FindDefaultFolder(string kind) => RunFolderOperation(kind, () =>
    {
        defaultFolderCandidate = settingsSupport.FindDefaultFolder(kind) is { } path ? new(kind, path) : null;
        NotifyFolderCandidate();
        SetFolderFeedback(kind, defaultFolderCandidate is null ? UiText.Settings_DefaultFolderNotFound : string.Empty);
    });

    private async Task ApplyDefaultFolderCandidateAsync()
    {
        if (defaultFolderCandidate is { Kind: "Game" } game) await SaveGameRootAsync(game.Path);
        else if (defaultFolderCandidate is { } candidate) await SaveFolderAsync(candidate.Kind, candidate.Path);
    }

    private void CancelDefaultFolderCandidate()
    {
        defaultFolderCandidate = null;
        NotifyFolderCandidate();
    }

    private void NotifyFolderCandidate() => OnPropertiesChanged(nameof(FolderCandidate),
        nameof(HasModsFolderCandidate), nameof(HasTrayFolderCandidate), nameof(HasGameFolderCandidate));

    public async Task RefreshDiagnosticsAsync()
    {
        diagnosticLogs = await settingsSupport.ReadDiagnosticsAsync();
        LatestScanTiming = await settingsSupport.ReadLatestScanTimingAsync();
        OnPropertiesChanged(nameof(DiagnosticLogs), nameof(HasNoDiagnosticErrors), nameof(DiagnosticText));
    }

    private bool HasVisibleResultWindow => Application.Current?.Dispatcher.CheckAccess() == true
        && Application.Current.Windows.Cast<Window>().Any(window => window.IsVisible && ReferenceEquals(window.DataContext, this));

    private ScanPerformance.Stage? BeginResultRenderingTiming() => ScanPerformance.Measure(HasVisibleResultWindow
        ? "界面 · 绑定、首屏布局和绘制提交"
        : "界面 · 结果绑定（无可见窗口，未测渲染）");

    private async Task FinishScanTimingAsync(ScanPerformance performance, string outcome,
        ScanPerformance.Stage? renderingTiming, WindowsStorageProfile storage)
    {
        // Render 优先级先于 ContextIdle；只等待首次可见列表，不遍历虚拟化的全部行。
        if (renderingTiming is not null && HasVisibleResultWindow)
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        renderingTiming?.Dispose();
        var summary = performance.Finish(outcome, storage.Describe());
        LatestScanTiming = await settingsSupport.WriteScanTimingAsync(summary);
    }

    private void SetFolderFeedback(string kind, string message)
    {
        if (kind == "Mods") ModsFolderFeedback = message;
        else if (kind == "Tray") TrayFolderFeedback = message;
        else GameIndexFeedback = message;
    }

    private void RunFolderOperation(string kind, Action action)
    {
        SetFolderFeedback(kind, string.Empty);
        try { action(); }
        catch (Exception) { SetFolderFeedback(kind, UiText.Settings_FolderOperationFailed); }
    }

    private static void RunSettingsOperation(Action action, Action<string> feedback, string success, string failure)
    {
        try { action(); feedback(success); }
        catch (Exception) { feedback(failure); }
    }

    private void RefreshSettingsCommands()
    {
        RaiseCanExecuteChanged(OpenSettingsCommand, SelectSettingsSectionCommand, FindDefaultFolderCommand,
            CancelDefaultFolderCandidateCommand, OpenModsFolderCommand, OpenTrayFolderCommand, OpenLogFolderCommand,
            OpenFeedbackCommand, OpenProjectCommand, OpenAfdianCommand, OpenLicenseCommand,
            CopyAiPromptCommand, OpenAiFolderCommand, OpenGameFolderCommand);
        RaiseCanExecuteChanged(ChangeDefaultModsRootCommand, ChangeTrayRootCommand, ClearTrayRootCommand,
            ApplyDefaultFolderCandidateCommand, ChooseGameRootCommand);
        RaiseCanExecuteChanged(RefreshDiagnosticsCommand, CopyDiagnosticsCommand, CopyScanTimingCommand, ClearCacheCommand);
    }
}
