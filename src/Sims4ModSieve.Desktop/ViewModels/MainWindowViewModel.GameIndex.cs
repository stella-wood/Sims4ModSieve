using System.IO;
using Microsoft.Data.Sqlite;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly GameResourceIndex? gameResourceIndex;
    private readonly IPackageIndexReader? gameIndexReader;
    private bool useGameBaseInfo = true;
    private bool? pendingUseGameBaseInfo;
    private string? savedGameRoot;
    private GameIndexStatus? gameIndexStatus;
    private string? gameIndexProgress;
    private string gameIndexFeedback = string.Empty;

    public AsyncRelayCommand ChooseGameRootCommand { get; private set; } = null!;
    public RelayCommand OpenGameFolderCommand { get; private set; } = null!;

    public bool UseGameBaseInfo
    {
        get => pendingUseGameBaseInfo ?? useGameBaseInfo;
        set
        {
            if (value == (pendingUseGameBaseInfo ?? useGameBaseInfo) || IsBusy) return;
            pendingUseGameBaseInfo = value;
            PendingSettingChange = ObserveSettingChangeAsync(SaveGameBaseInfoAsync(value));
        }
    }

    private async Task SaveGameBaseInfoAsync(bool value)
    {
        GameIndexFeedback = string.Empty;
        try
        {
            if (await TryUpdateSettingsAsync(settings => settings with { UseGameBaseInfo = value, Sources = [] }))
                RefreshGameIndexStatus();
            else
            {
                GameIndexFeedback = SettingsFeedback;
                SettingsFeedback = string.Empty;
                if (pendingUseGameBaseInfo == value) pendingUseGameBaseInfo = null;
                OnPropertyChanged(nameof(UseGameBaseInfo));
            }
        }
        finally
        {
            if (pendingUseGameBaseInfo == value) pendingUseGameBaseInfo = null;
        }
    }

    public string? GameInstallRoot => gameIndexStatus?.GameRoot ?? savedGameRoot;
    public bool HasGameInstallRoot => GameInstallRoot is not null;
    public string GameInstallRootDisplay => GameInstallRoot ?? "未设置";
    public string ChooseGameRootText => GameInstallRoot is null ? "选择文件夹" : "更改";
    public bool CanEditGameIndexSettings => !IsBusy;
    public string GameIndexFeedback { get => gameIndexFeedback; private set => SetProperty(ref gameIndexFeedback, value); }

    public string GameIndexStatusText
    {
        get
        {
            if (gameIndexProgress is not null) return gameIndexProgress;
            if (!UseGameBaseInfo || gameIndexStatus is not { Snapshot: { } snapshot } status)
                return GameIndexStatus.NoInformation;

            var version = status.OfflineNotice ?? $"版本 {snapshot.GameVersion ?? "未知"}";
            var readTime = status.ReadAtUtc is { } time ? $" · 读取于 {time.ToLocalTime():yyyy-MM-dd HH:mm}" : string.Empty;
            var complete = snapshot.IsComplete ? string.Empty : " · 快照不完整，未命中为未知。下次健康检查将复查";
            return version + readTime + complete;
        }
    }

    private void InitializeGameIndexSettings()
    {
        ChooseGameRootCommand = SaveCommand(() => ChooseFolderAsync("Game", "选择游戏安装位置", GameInstallRoot));
        OpenGameFolderCommand = SettingsCommand(() => RunFolderOperation("Game", () => settingsSupport.OpenFolder(GameInstallRoot ?? string.Empty)));
    }

    private void ApplyGameIndexSettings(DuplicateSettings? settings)
    {
        var root = NormalizePathOrNull(settings?.GameRoot);
        var changed = !StringComparer.OrdinalIgnoreCase.Equals(root, savedGameRoot);
        savedGameRoot = root;
        var enabledChanged = SetProperty(ref useGameBaseInfo, settings?.UseGameBaseInfo ?? true, nameof(UseGameBaseInfo));
        if (changed) gameIndexStatus = null;
        if (changed || enabledChanged) NotifyGameIndexStatus();
    }

    private void RefreshGameIndexStatus()
    {
        try { gameIndexStatus = gameResourceIndex?.Inspect(savedGameRoot); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            gameIndexStatus = null;
        }
        NotifyGameIndexStatus();
    }

    private void NotifyGameIndexStatus()
    {
        OnPropertiesChanged(nameof(GameInstallRoot), nameof(HasGameInstallRoot),
            nameof(GameInstallRootDisplay), nameof(ChooseGameRootText), nameof(GameIndexStatusText));
    }

    private async Task SaveGameRootAsync(string path, bool refreshIndexStatus = true)
    {
        var normalized = NormalizePathOrNull(path);
        if (!GamePackageInventory.IsInstallationAvailable(normalized))
        {
            GameIndexFeedback = "请选择包含 Data 文件夹的游戏安装目录";
            return;
        }
        if (await TryUpdateSettingsAsync(settings => settings with { GameRoot = normalized, Sources = [] }))
        {
            GameIndexFeedback = string.Empty;
            CancelDefaultFolderCandidate();
            if (refreshIndexStatus) RefreshGameIndexStatus();
        }
        else
        {
            GameIndexFeedback = SettingsFeedback;
            SettingsFeedback = string.Empty;
        }
    }

    private async Task<GameIndexSnapshot?> ReadGameIndexAsync(HealthResultSession session, CancellationToken token)
    {
        if (!UseGameBaseInfo || gameResourceIndex is not { } index) return null;

        GameIndexFeedback = string.Empty;
        try
        {
            if (savedGameRoot is null)
            {
                var candidate = await Task.Run(() => settingsSupport.FindDefaultFolder("Game"), token);
                token.ThrowIfCancellationRequested();
                if (candidate is null || !GamePackageInventory.IsInstallationAvailable(candidate)) return null;
                await SaveGameRootAsync(candidate, refreshIndexStatus: false);
                token.ThrowIfCancellationRequested();
            }

            if (savedGameRoot is not { } root) return null;
            var (status, version) = await Task.Run(() =>
            {
                var inspected = index.Inspect(root);
                return (inspected, inspected.IsInstallationAvailable ? GamePackageInventory.ReadVersion(root).Version : null);
            }, token);
            token.ThrowIfCancellationRequested();
            gameIndexStatus = status;
            if (!status.IsInstallationAvailable
                || status.Snapshot is { IsComplete: true } snapshot && (version is null || version == snapshot.GameVersion))
                return status.Snapshot;

            gameIndexProgress = status.Snapshot is null ? "第一次读取游戏本体信息，请耐心等待…" : "正在检查游戏本体…";
            session.Status = gameIndexProgress;
            OnPropertiesChanged(nameof(HealthPlaceholderText), nameof(HealthStatus), nameof(ConflictWorkStatus), nameof(GameIndexStatusText));
            var (prepared, build) = await Task.Run(() => index.PrepareAsync(status,
                gameIndexReader ?? LlamaLogicPackageIndexReader.CreateDefault(), token), token);
            gameIndexStatus = prepared;
            if (build is null)
            {
                GameIndexFeedback = "游戏安装目录已无法访问，未能读取游戏本体";
                return null;
            }
            if (build.Issues.Count != 0)
                GameIndexFeedback = $"游戏本体未完整读取：{build.Issues[0]}";
            return prepared.Snapshot;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException
            or System.Security.SecurityException or ArgumentException)
        {
            GameIndexFeedback = $"无法读取游戏本体：{exception.Message}";
            return null;
        }
        finally
        {
            gameIndexProgress = null;
            NotifyGameIndexStatus();
        }
    }
}
