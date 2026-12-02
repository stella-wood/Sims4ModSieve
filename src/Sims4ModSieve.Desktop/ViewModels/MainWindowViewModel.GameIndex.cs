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
    private string? savedGameRoot;
    private GameIndexStatus? gameIndexStatus;
    private string? gameIndexProgress;
    private string gameIndexFeedback = string.Empty;

    public RelayCommand ChooseGameRootCommand { get; private set; } = null!;
    public RelayCommand OpenGameFolderCommand { get; private set; } = null!;
    public AsyncRelayCommand ReadGameIndexCommand { get; private set; } = null!;

    public bool UseGameBaseInfo
    {
        get => useGameBaseInfo;
        set
        {
            if (value == useGameBaseInfo || IsBusy) return;
            GameIndexFeedback = string.Empty;
            if (TryUpdateSettings(settings => settings with { UseGameBaseInfo = value, Sources = [] }))
                RefreshGameIndexStatus();
            else
            {
                GameIndexFeedback = SettingsFeedback;
                SettingsFeedback = string.Empty;
                OnPropertyChanged();
            }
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
            var complete = snapshot.IsComplete ? string.Empty : " · 快照不完整，未命中为未知";
            return version + readTime + complete;
        }
    }

    private void InitializeGameIndexSettings()
    {
        ChooseGameRootCommand = SettingsCommand(ChooseGameRoot);
        OpenGameFolderCommand = SettingsCommand(() => RunFolderOperation("Game", () => settingsSupport.OpenFolder(GameInstallRoot ?? string.Empty)));
        ReadGameIndexCommand = new(ReadGameIndexAsync, _ => GameIndexFeedback = "无法读取游戏本体，请重试",
            () => !IsBusy && UseGameBaseInfo && gameResourceIndex is not null && GameInstallRoot is not null);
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
        OnPropertyChanged(nameof(GameInstallRoot));
        OnPropertyChanged(nameof(HasGameInstallRoot));
        OnPropertyChanged(nameof(GameInstallRootDisplay));
        OnPropertyChanged(nameof(ChooseGameRootText));
        OnPropertyChanged(nameof(GameIndexStatusText));
        ReadGameIndexCommand?.RaiseCanExecuteChanged();
    }

    private void ChooseGameRoot() => RunFolderOperation("Game", () =>
    {
        var path = folderPicker.PickFolder("选择游戏安装位置", GameInstallRoot);
        if (path is not null) SaveGameRoot(path);
    });

    private void SaveGameRoot(string path)
    {
        var normalized = NormalizePathOrNull(path);
        if (!GamePackageInventory.IsInstallationAvailable(normalized))
        {
            GameIndexFeedback = "请选择包含 Data 文件夹的游戏安装目录";
            return;
        }
        if (TryUpdateSettings(settings => settings with { GameRoot = normalized, Sources = [] }))
        {
            GameIndexFeedback = string.Empty;
            CancelDefaultFolderCandidate();
            RefreshGameIndexStatus();
        }
        else
        {
            GameIndexFeedback = SettingsFeedback;
            SettingsFeedback = string.Empty;
        }
    }

    private async Task ReadGameIndexAsync()
    {
        var index = gameResourceIndex!;
        var root = savedGameRoot;
        GameIndexFeedback = string.Empty;
        using var cancellation = new CancellationTokenSource();
        scanCancellation = cancellation;
        IsBusy = true;
        try
        {
            var status = await Task.Run(() => index.Inspect(root), cancellation.Token);
            if (status.IsInstallationAvailable)
            {
                gameIndexProgress = status.Snapshot is null ? "第一次读取游戏本体，以后不用" : "正在检查游戏本体…";
                NotifyGameIndexStatus();
                (status, _) = await Task.Run(() => index.PrepareAsync(status,
                    gameIndexReader ?? LlamaLogicPackageIndexReader.CreateDefault(), cancellation.Token), cancellation.Token);
            }
            gameIndexStatus = status;
        }
        finally
        {
            gameIndexProgress = null;
            scanCancellation = null;
            IsBusy = false;
            NotifyGameIndexStatus();
        }
    }
}
