using System.ComponentModel;
using System.IO;
using System.Net.Http;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private enum UpdateState { Available, Downloading, Ready, Waiting, Starting }
    private AvailableUpdate? availableUpdate;
    private UpdateCheckService? updateService;
    private bool updateCheckStarted;
    private bool isCheckingForUpdates;
    private UpdateCheckResult? manualUpdateCheckResult;
    private CancellationTokenSource? manualUpdateCheckCancellation;
    private UpdateState updateState;
    private DownloadedUpdate? downloadedUpdate;
    private CancellationTokenSource? updateDownloadCancellation;
    private readonly CancellationTokenSource updateLifetime = new();
    private Func<DownloadedUpdate, Task> startUpdate = null!;
    private string updateStatusText = string.Empty;
    private double updateProgress;

    public bool HasAvailableUpdate => availableUpdate is not null;
    public string AvailableUpdateText => string.Format(UiText.Update_NewVersion, availableUpdate?.Version.Split('+')[0]);
    public string CurrentVersionText => string.Format(UiText.Update_CurrentVersion, ProductVersion);
    public string UpdateStatusText => updateStatusText;
    public double UpdateDownloadProgress => updateProgress;
    public bool IsUpdateDownloading => updateState == UpdateState.Downloading;
    public bool ShowUpdateDownload => downloadedUpdate is null && !IsUpdateDownloading;
    public bool ShowUpdateRestart => downloadedUpdate is not null;
    public bool IsManualUpdateChecking { get; private set; }
    public bool IsManualUpdateCurrent => manualUpdateCheckResult?.Status == UpdateCheckStatus.UpToDate;
    public string ManualUpdateCheckText => manualUpdateCheckResult?.FailureReason is { } reason
        ? string.Format(UiText.Update_CheckFailed, reason) : string.Empty;
    public bool ShowManualUpdate => manualUpdateCheckResult?.Status == UpdateCheckStatus.Available && HasAvailableUpdate;
    public bool ShowUpdateReleasePage => manualUpdateCheckResult?.Status == UpdateCheckStatus.Failed;
    public AsyncRelayCommand CheckUpdateCommand { get; private set; } = null!;
    public RelayCommand OpenUpdateReleasePageCommand { get; private set; } = null!;
    public AsyncRelayCommand DownloadUpdateCommand { get; private set; } = null!;
    public AsyncRelayCommand RestartUpdateCommand { get; private set; } = null!;
    public RelayCommand CancelUpdateDownloadCommand { get; private set; } = null!;
    public event EventHandler? UpdateRestartRequested;

    private void InitializeUpdates(Func<DownloadedUpdate, Task>? start)
    {
        startUpdate = start ?? (download => UpdateCheckService.StartInstallerAsync(download, AppContext.BaseDirectory, updateLifetime.Token));
        CheckUpdateCommand = new(CheckManualUpdateAsync,
            _ => SetManualUpdateCheckResult(new(UpdateCheckStatus.Failed, FailureReason: UiText.Update_CannotCheckNow)),
            () => updateService is not null && !isCheckingForUpdates && !IsManualUpdateCurrent
                && updateState is UpdateState.Available or UpdateState.Downloading or UpdateState.Ready);
        OpenUpdateReleasePageCommand = new(_ => RunSettingsOperation(
            () => settingsSupport.OpenReleasePage(UpdateCheckService.LatestReleaseUrl),
            message => AboutFeedback = message, string.Empty, UiText.Update_OpenReleasePageFailed));
        DownloadUpdateCommand = new(DownloadUpdateAsync, ShowUpdateError,
            () => availableUpdate is not null && !isCheckingForUpdates && updateState == UpdateState.Available);
        RestartUpdateCommand = new(RestartUpdateAsync, ShowUpdateError, () => updateState == UpdateState.Ready);
        CancelUpdateDownloadCommand = new(_ => updateDownloadCancellation?.Cancel(), _ => IsUpdateDownloading);
    }

    public async Task CheckForUpdatesAsync(UpdateCheckService service, CancellationToken cancellationToken = default)
    {
        if (updateCheckStarted) return;
        updateCheckStarted = true;
        updateService = service;
        await CheckForUpdatesCoreAsync(manual: false, cancellationToken);
    }

    private Task CheckManualUpdateAsync()
    {
        if (updateState == UpdateState.Available) return CheckForUpdatesCoreAsync(manual: true);
        SetManualUpdateCheckResult(null);
        SetManualUpdateCheckResult(new(UpdateCheckStatus.Available, availableUpdate));
        return Task.CompletedTask;
    }

    internal void ResetManualUpdateCheck()
    {
        manualUpdateCheckCancellation?.Cancel();
        SetManualUpdateCheckResult(null);
    }

    private async Task CheckForUpdatesCoreAsync(bool manual, CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token, cancellationToken);
        isCheckingForUpdates = true;
        if (manual)
        {
            manualUpdateCheckCancellation = cancellation;
            SetManualUpdateCheckResult(null, checking: true);
        }
        NotifyUpdateState();
        try
        {
            var result = await updateService!.CheckAsync(ProductVersion, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            if (result.Status != UpdateCheckStatus.Failed && availableUpdate != result.Update)
            {
                availableUpdate = result.Update;
                updateStatusText = string.Empty;
                OnPropertyChanged(nameof(AvailableUpdateText));
                OnPropertyChanged(nameof(HasAvailableUpdate));
            }
            if (manual) SetManualUpdateCheckResult(result);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            isCheckingForUpdates = false;
            if (manual) manualUpdateCheckCancellation = null;
            NotifyUpdateState();
        }
    }

    private void SetManualUpdateCheckResult(UpdateCheckResult? result, bool checking = false)
    {
        manualUpdateCheckResult = result;
        IsManualUpdateChecking = checking;
        OnPropertiesChanged(nameof(IsManualUpdateChecking), nameof(IsManualUpdateCurrent),
            nameof(ManualUpdateCheckText), nameof(ShowManualUpdate), nameof(ShowUpdateReleasePage));
        CheckUpdateCommand.RaiseCanExecuteChanged();
    }

    private async Task DownloadUpdateAsync()
    {
        if (availableUpdate is null || updateService is null) return;
        updateState = UpdateState.Downloading;
        updateStatusText = UiText.Update_Downloading;
        updateProgress = 0;
        NotifyUpdateState();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        updateDownloadCancellation = cancellation;
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (updateState != UpdateState.Downloading || cancellation.IsCancellationRequested) return;
                updateProgress = value;
                OnPropertyChanged(nameof(UpdateDownloadProgress));
            });
            downloadedUpdate = await updateService.DownloadAsync(availableUpdate, progress, cancellation.Token);
            updateState = UpdateState.Ready;
            updateStatusText = UiText.Update_Downloaded;
        }
        catch (OperationCanceledException)
        {
            updateState = UpdateState.Available;
            updateStatusText = cancellation.IsCancellationRequested ? UiText.Update_DownloadCanceled : UiText.Update_DownloadTimedOut;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException or UnauthorizedAccessException)
        {
            updateState = UpdateState.Available;
            updateStatusText = exception is InvalidDataException ? exception.Message : UiText.Update_DownloadFailed;
        }
        finally
        {
            updateDownloadCancellation = null;
            NotifyUpdateState();
        }
    }

    private async Task RestartUpdateAsync()
    {
        if (downloadedUpdate is null) return;
        updateState = UpdateState.Waiting;
        updateStatusText = UiText.Update_WaitingForOperation;
        NotifyUpdateState();
        if (IsBusy)
        {
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(IsBusy) && !IsBusy) idle.TrySetResult();
            }
            PropertyChanged += Changed;
            try { await idle.Task.WaitAsync(updateLifetime.Token); }
            finally { PropertyChanged -= Changed; }
        }
        updateLifetime.Token.ThrowIfCancellationRequested();
        updateState = UpdateState.Starting;
        updateStatusText = UiText.Update_Preparing;
        IsBusy = true;
        NotifyUpdateState();
        var handedOff = false;
        try
        {
            await startUpdate(downloadedUpdate);
            handedOff = true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
            or Win32Exception)
        {
            updateState = UpdateState.Ready;
            updateStatusText = exception is InvalidDataException or InvalidOperationException
                ? exception.Message : UiText.Update_StartFailed;
            if (exception is InvalidDataException)
            {
                UpdateCheckService.DiscardDownload(downloadedUpdate.Path);
                downloadedUpdate = null;
                updateState = UpdateState.Available;
            }
        }
        finally
        {
            IsBusy = false;
            NotifyUpdateState();
        }
        if (handedOff) UpdateRestartRequested?.Invoke(this, EventArgs.Empty);
    }

    public void StopUpdates()
    {
        updateLifetime.Cancel();
        if (downloadedUpdate is not null && updateState != UpdateState.Starting)
            UpdateCheckService.DiscardDownload(downloadedUpdate.Path);
    }

    private void ShowUpdateError(Exception exception)
    {
        updateStatusText = UiText.Update_Incomplete;
        NotifyUpdateState();
    }

    private void NotifyUpdateState()
    {
        OnPropertiesChanged(nameof(UpdateStatusText), nameof(UpdateDownloadProgress), nameof(IsUpdateDownloading),
            nameof(ShowUpdateDownload), nameof(ShowUpdateRestart));
        RaiseCanExecuteChanged(CancelUpdateDownloadCommand);
        RaiseCanExecuteChanged(CheckUpdateCommand, DownloadUpdateCommand, RestartUpdateCommand);
    }
}
