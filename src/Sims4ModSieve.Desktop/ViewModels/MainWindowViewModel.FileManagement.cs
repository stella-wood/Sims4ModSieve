using Sims4ModSieve.Core.Settings;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly FileManagementStore fileManagementStore;
    private readonly Func<IReadOnlyList<string>> pickIgnoredFiles;
    private readonly ModDisableService modDisableService;
    private readonly Func<IReadOnlyList<string>> pickDisabledFiles;
    private readonly Func<string, bool>? confirmModChange;
    private IReadOnlyList<DisabledModRecord> disabledRecords = [];
    private IEnumerable<DisabledModRecord> SieveDisabledRecords => disabledRecords.Where(record => !record.IsExternal);
    private IReadOnlyList<IgnoredFileRecord> ignoredRecords = [];
    private string fileManagementFeedback = string.Empty;
    private int duplicateHistoryGeneration = -1;
    private IReadOnlyList<DuplicateGroup> duplicateHistorySnapshot = [];
    private readonly HashSet<string> duplicateHistoryMissingPaths = new(StringComparer.OrdinalIgnoreCase);

    public FileManagementSectionViewModel DisabledFiles { get; private set; } = null!;
    public FileManagementSectionViewModel RecentDeletedFiles { get; private set; } = null!;
    public FileManagementSectionViewModel IgnoredFiles { get; private set; } = null!;
    public bool IsFileManagementSettings { get => settingsSection == "files"; set { if (value && !IsBusy) SelectSettingsSection("files"); } }
    public string FileManagementFeedback { get => fileManagementFeedback; private set => SetProperty(ref fileManagementFeedback, value); }
    public AsyncRelayCommand RefreshFileManagementCommand { get; private set; } = null!;
    public Task FileManagementRefreshTask { get; private set; } = Task.CompletedTask;
    private bool isFileManagementRefreshing;
    public bool IsFileManagementRefreshing
    {
        get => isFileManagementRefreshing;
        private set
        {
            if (!SetProperty(ref isFileManagementRefreshing, value)) return;
            OnPropertyChanged(nameof(CanEditFileManagement));
            RefreshManagementCommands();
        }
    }
    public bool CanEditFileManagement => !IsBusy && !IsFileManagementRefreshing;

    private void InitializeFileManagement()
    {
        RefreshFileManagementCommand = new(() => { StartFileManagementRefresh(); return FileManagementRefreshTask; },
            exception => FileManagementFeedback = exception.Message, () => CanEditFileManagement);
        DisabledFiles = new(() => CanEditFileManagement)
        {
            Title = UiText.Settings_Disabled, TimeHeader = UiText.Settings_DisabledTime, EmptyText = UiText.Settings_NoDisabledFiles, HasAdd = true, IsDisabled = true,
            AddCommand = ModChangeCommand(() => DisableFilesAsync(pickDisabledFiles())),
        };
        RecentDeletedFiles = new(() => CanEditFileManagement)
        {
            Title = UiText.Settings_RecentlyDeleted, TimeHeader = UiText.Settings_DeletedTime, EmptyText = UiText.Settings_NoRecentlyDeletedFiles, HasFolder = true,
            OpenFolderCommand = SettingsCommand(() => RunSettingsOperation(settingsSupport.OpenRecycleBin,
                message => { if (message.Length > 0) RecentDeletedFiles.Error(message); else RecentDeletedFiles.ClearFeedback(); }, "", UiText.Settings_OpenRecycleBinFailed)),
        };
        IgnoredFiles = new(() => CanEditFileManagement)
        {
            Title = UiText.Settings_Ignored, TimeHeader = UiText.Settings_IgnoredTime, EmptyText = UiText.Settings_NoIgnoredFiles, HasAdd = true, IsIgnored = true,
            AddCommand = SettingsCommand(() => AddIgnoredFiles(pickIgnoredFiles())),
        };
        RecentDeletedFiles.BulkRestoreCommand = ManagementCommand(() => RestoreManagedFilesAsync(
            RecentDeletedFiles.Files.Where(row => row.IsSelected).Select(row => row.Id).ToArray()), () => RecentDeletedFiles.HasSelection);
        IgnoredFiles.BulkRemoveCommand = ManagementCommand(() => RemoveIgnoredAsync(IgnoredFiles.Files.Where(row => row.IsSelected).Select(row => row.Path).ToArray()),
            () => IgnoredFiles.HasSelection, IgnoredFiles);
        IgnoredFiles.BulkDeleteCommand = ModChangeCommand(() => DeleteIgnoredFilesAsync(
            IgnoredFiles.Files.Where(row => row.IsSelected).Select(row => row.Path).ToArray()), () => IgnoredFiles.HasSelection, IgnoredFiles);
        DisabledFiles.BulkRestoreCommand = ModChangeCommand(() => RestoreDisabledFilesAsync(
            DisabledFiles.Files.Where(row => row.IsSelected).Select(row => row.Id).ToArray()), () => DisabledFiles.HasSelection);
        DisabledFiles.BulkDeleteCommand = ModChangeCommand(() => DeleteDisabledFilesAsync(
            DisabledFiles.Files.Where(row => row.IsSelected).Select(row => row.Id).ToArray()), () => DisabledFiles.HasSelection);
        try { PublishManagementData(fileManagementStore.Load()); }
        catch (Exception exception) when (IsManagementException(exception)) { IgnoredFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_ReadFileManagementFailed, exception.Message)); RecentDeletedFiles.Error(FileManagementFeedback); }
        try { PublishDisabledMods(modDisableService.Load()); }
        catch (Exception exception) when (IsManagementException(exception)) { DisabledFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_ReadDisabledRecordsFailed, exception.Message)); }
    }

    private AsyncRelayCommand ManagementCommand(Func<Task> action, Func<bool>? canExecute = null, FileManagementSectionViewModel? section = null) =>
        new(async () =>
        {
            IsBusy = true;
            try { await action(); }
            finally { IsBusy = false; RefreshManagementCommands(); }
        }, exception => (section ?? RecentDeletedFiles).Error(FileManagementFeedback = exception.Message), () => CanEditFileManagement && (canExecute?.Invoke() ?? true));

    private static bool IsManagementException(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException;

    private void PublishManagementData(FileManagementData data, bool animateRemoval = false)
    {
        ignoredRecords = data.Ignored;
        IgnoredFiles.Replace(data.Ignored.OrderByDescending(record => record.IgnoredAtUtc).Select(record => new ManagedFileRow
        {
            Id = record.Path, Path = record.Path, SizeText = DuplicateGroupViewModel.FormatBytes(record.Size),
            TimeText = ManagementTime(record.IgnoredAtUtc), TimeTooltip = record.IgnoredAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            CanRemove = true, RemoveCommand = ManagementCommand(() => RemoveIgnoredAsync([record.Path]), section: IgnoredFiles),
            CanDelete = true, DeleteCommand = ModChangeCommand(() => DeleteIgnoredFileAsync(record.Path), section: IgnoredFiles),
        }));
        conflictSession.SetIgnoredFiles(ignoredRecords.Select(record => record.Path));
        healthSession.SetIgnoredFiles(ignoredRecords.Select(record => record.Path));
        RefreshHealthResults();
        if (IsConflictComplete) QueueConflictRowsRefresh(animateRemoval: animateRemoval);
    }

    private bool ChangeManagementData(Func<FileManagementData, FileManagementData> change, bool animateRemoval = false)
    {
        try { PublishManagementData(fileManagementStore.Update(change), animateRemoval); FileManagementFeedback = ""; return true; }
        catch (Exception exception) when (IsManagementException(exception))
        { FileManagementFeedback = string.Format(UiText.Settings_NotSavedReason, exception.Message); return false; }
    }

    public void AddIgnoredFiles(IReadOnlyList<string> paths)
    {
        if (IsBusy || paths.Count == 0) return;
        try
        {
            var candidates = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => !ignoredRecords.Any(record => StringComparer.OrdinalIgnoreCase.Equals(record.Path, path))).Select(path =>
            {
                var info = new FileInfo(path);
                return new IgnoredFileRecord(path, info.Length, DateTime.UtcNow);
            }).ToArray();
            if (candidates.Length == 0) return;
            if (candidates.Length > 1 && !fileActionDialogs.ConfirmFiles(UiText.Settings_IgnoreFiles,
                MultiFileConfirmationWindow.ConfirmationMessage(UiText.Settings_ActionIgnore, candidates.Length, closeGame: false))) return;
            IgnoredFiles.ClearFeedback();
            if (ChangeManagementData(data => data with { Ignored = data.Ignored.Concat(candidates)
                .DistinctBy(record => record.Path, StringComparer.OrdinalIgnoreCase).ToArray() }, animateRemoval: true))
                IgnoredFiles.Report(UiText.Settings_ActionIgnore, candidates.Length, 0);
            else IgnoredFiles.Error(FileManagementFeedback);
        }
        catch (Exception exception) when (IsManagementException(exception)) { IgnoredFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_AddFilesFailed, exception.Message)); }
    }

    private void TogglePersistentIgnoredFile(ConflictResultRow row)
    {
        if (row.File is null) { conflictSession.ToggleIgnored(row); QueueConflictRowsRefresh(animateRemoval: true); return; }
        var path = Path.GetFullPath(row.File.Path);
        if (ignoredRecords.Any(record => StringComparer.OrdinalIgnoreCase.Equals(record.Path, path))) RemoveIgnoredFiles([path]);
        else ChangeManagementData(data => data with { Ignored = data.Ignored.Append(new IgnoredFileRecord(path, row.File.Stamp?.Length ?? 0, DateTime.UtcNow)).ToArray() }, animateRemoval: true);
    }

    public void RemoveIgnoredFiles(IReadOnlyList<string> paths)
    {
        if (IsBusy || paths.Count == 0) return;
        var requested = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remove = ignoredRecords.Where(record => requested.Contains(record.Path))
            .Select(record => record.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (remove.Count == 0) return;
        if (remove.Count > 1 && !fileActionDialogs.ConfirmFiles(UiText.Settings_IgnoreFiles,
            MultiFileConfirmationWindow.ConfirmationMessage(UiText.Settings_ActionStopIgnoring, remove.Count, closeGame: false))) return;
        ChangeManagementData(data => data with { Ignored = data.Ignored.Where(record => !remove.Contains(record.Path)).ToArray() });
    }

    private async Task RemoveIgnoredAsync(string[] paths)
    {
        IgnoredFiles.ClearFeedback();
        if (paths.Length > 1 && !fileActionDialogs.ConfirmFiles(UiText.Settings_IgnoreFiles,
            MultiFileConfirmationWindow.ConfirmationMessage(UiText.Settings_ActionStopIgnoring, paths.Length, closeGame: false))) return;
        IgnoredFiles.BeginLoading(paths);
        try
        {
            var remove = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var updated = await Task.Run(() => fileManagementStore.Update(data => data with
            {
                Ignored = data.Ignored.Where(record => !remove.Contains(record.Path)).ToArray()
            }));
            PublishManagementData(updated);
            IgnoredFiles.Report(UiText.Settings_ActionStopIgnoring, paths.Length, 0);
        }
        finally { IgnoredFiles.EndLoading(); }
    }

    public Task DeleteIgnoredFileAsync(string path) => DeleteIgnoredFilesAsync([path]);

    public async Task DeleteIgnoredFilesAsync(IReadOnlyList<string> paths)
    {
        if (!CanEditFileManagement || paths.Count == 0) return;
        var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var records = ignoredRecords.Where(record => selected.Contains(record.Path)).ToArray();
        if (records.Length == 0) return;
        var generation = resultGeneration;
        var snapshot = Groups.Select(group => group.Model).ToArray();
        var session = conflictSession;
        var disabled = disabledRecords;
        IgnoredFiles.ClearFeedback();
        IsBusy = true;
        try
        {
            var preflight = await Task.Run(() =>
            {
                var candidates = new List<FileDeletionCandidate>();
                var failures = new List<FileActionFailure>();
                foreach (var record in records)
                {
                    try
                    {
                        var info = new FileInfo(record.Path);
                        var disabledRecord = disabled.SingleOrDefault(item => PathRulesEqual(item.DisabledPath, record.Path));
                        candidates.Add(new(record.Path, disabledRecord?.Size ?? info.Length,
                            disabledRecord?.LastWriteTimeUtc ?? info.LastWriteTimeUtc, "", disabledRecord,
                            disabledRecord is null ? PhysicalFileIdentity.Read(record.Path) : disabledRecord.Identity));
                    }
                    catch (Exception exception) when (IsManagementException(exception))
                    { failures.Add(new(record.Path, exception.Message)); }
                }
                var checkedFiles = fileActionService.Preflight(candidates, []);
                return checkedFiles with { Problems = checkedFiles.Problems.Concat(failures).ToArray() };
            });
            if (!preflight.CanExecute)
            {
                IgnoredFiles.Error(DistinctFailureMessages(preflight.Problems));
                fileActionDialogs.ShowProblems(UiText.Settings_CannotDeleteNow, preflight.Problems);
                return;
            }
            if (!fileActionDialogs.ConfirmDeletion(preflight)) return;
            IgnoredFiles.BeginLoading(paths);
            var result = await fileActionService.DeleteAsync(preflight);
            if (result.CompletedPaths.Count > 0)
            {
                foreach (var row in IgnoredFiles.Files.Where(row => result.CompletedPaths.Contains(row.Path, StringComparer.OrdinalIgnoreCase)))
                    row.IsSelected = false;
                if (generation == resultGeneration)
                {
                    RememberDeletion("ignored", session, snapshot, generation, result.CompletedPaths);
                    resultSession.SynchronizeDeletedPaths(result.CompletedPaths);
                }
                else fileActionService.ClearLastDelete();
                if (ReferenceEquals(session, conflictSession) && IsConflictComplete)
                    await UpdateConflictFilePathsAsync(session, result.CompletedPaths, restore: false);
                await RefreshFileManagementAsync();
                FileManagementFeedback = string.Join("\n", new[] { string.Format(UiText.Settings_FilesRecycled, result.CompletedPaths.Count), FileManagementFeedback }
                    .Where(text => text.Length > 0));
            }
            IgnoredFiles.Report(UiText.Settings_ActionRecycle, result.CompletedPaths.Count, records.Length - result.CompletedPaths.Count, DistinctFailureMessages(result.Failures));
            ShowFileActionFailures(result, "删除");
        }
        catch (Exception exception) when (IsManagementException(exception)) { IgnoredFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_DeleteIncomplete, exception.Message)); }
        finally { IgnoredFiles.EndLoading(); IsBusy = false; RefreshResultProperties(); RefreshManagementCommands(); }
    }

    private static string ManagementTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today ? string.Format(UiText.Settings_TodayAt, local.ToString("HH:mm")) : local.Date == DateTime.Today.AddDays(-1)
            ? string.Format(UiText.Settings_YesterdayAt, local.ToString("HH:mm")) : local.ToString("yyyy-MM-dd HH:mm");
    }

    private static IReadOnlyList<string> PickIgnoredFiles()
    {
        var dialog = new OpenFileDialog { Title = UiText.Settings_AddIgnoredFiles, Multiselect = true,
            Filter = UiText.Settings_ModAndAllFilesFilter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }

    private static IReadOnlyList<string> PickDisabledFiles()
    {
        var dialog = new OpenFileDialog { Title = UiText.Settings_ChooseFilesToDisable, Multiselect = true,
            Filter = UiText.Settings_ModFilesFilter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }

    private bool ConfirmModChange(string action, int count) => confirmModChange?.Invoke(action)
        ?? fileActionDialogs.ConfirmFiles(string.Format(UiText.Settings_FilesActionTitle, action),
            MultiFileConfirmationWindow.ConfirmationMessage(action, count, closeGame: true));

    private AsyncRelayCommand ModChangeCommand(Func<Task> action, Func<bool>? canExecute = null,
        FileManagementSectionViewModel? section = null) =>
        new(action, exception => (section ?? DisabledFiles).Error(FileManagementFeedback = exception.Message),
            () => CanEditFileManagement && (canExecute?.Invoke() ?? true));

    private static void ObserveExternalDisabled(string path, HashSet<string> paths)
    {
        if (ModDisableService.TryGetExternalOriginalPath(path, out _)) paths.Add(path);
    }

    private async Task RegisterExternalDisabledAsync(string? modsRoot, IEnumerable<string> scanSources, HashSet<string> paths,
        CancellationToken cancellationToken)
    {
        if (modsRoot is null || cancellationToken.IsCancellationRequested) return;
        try
        {
            var result = await Task.Run(() => modDisableService.RegisterExternalInMods(modsRoot, scanSources, paths, cancellationToken), cancellationToken);
            if (result is not null) PublishDisabledMods(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (IsManagementException(exception))
        {
            FileManagementFeedback = string.Format(UiText.Settings_RegisterExternalFailed, exception.Message);
        }
    }

    private void PublishDisabledMods(DisabledModsResult result)
    {
        disabledRecords = result.Records;
        DisabledFiles.Replace(result.Records.OrderBy(record => record.IsExternal).ThenByDescending(record => record.DisabledAtUtc)
            .Select(record => new ManagedFileRow
            {
                Id = record.Id, Path = record.OriginalPath, SizeText = DuplicateGroupViewModel.FormatBytes(record.Size),
                IsExternalDisabled = record.IsExternal,
                TimeText = ManagementTime(record.DisabledAtUtc), TimeTooltip = record.DisabledAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                CanRestore = true, RestoreText = UiText.Settings_Enable, RestoreCommand = ModChangeCommand(() => RestoreDisabledFilesAsync([record.Id])),
                CanDelete = true, DeleteCommand = ModChangeCommand(() => DeleteDisabledFileAsync(record.Id)),
            }));
        if (result.Failures.Count > 0) DisabledFiles.Error(FileManagementFeedback = DistinctFailureMessages(result.Failures));
        if (IsConflictComplete) QueueConflictRowsRefresh();
        RefreshHealthDisabledFiles();
    }

    public async Task DisableFilesAsync(IReadOnlyList<string> paths,
        IReadOnlyDictionary<string, FileStamp>? expectedStamps = null, bool confirmed = false, bool showProblems = true)
    {
        if (IsBusy || paths.Count == 0) return;
        DisabledFiles.ClearFeedback();
        if (!confirmed && !ConfirmModChange(UiText.Settings_ActionDisable, paths.Count)) return;
        var generation = resultGeneration;
        var snapshot = Groups.Select(group => group.Model).ToArray();
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => modDisableService.Disable(paths, expectedStamps));
            if (result.CompletedPaths.Count > 0)
            {
                if (generation == resultGeneration)
                {
                    TrackDuplicateHistory(snapshot, generation, result.CompletedPaths);
                    resultSession.SynchronizeDeletedPaths(result.CompletedPaths);
                }
            }
            await FinishModChangeAsync(result, UiText.Settings_ActionDisable, restore: false, showProblems);
            if (IsConflictComplete) await RefreshConflictRowsAsync();
        }
        catch (Exception exception) when (IsManagementException(exception))
        {
            DisabledFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_DisableIncomplete, exception.Message));
            if (!showProblems) ShowHealthActionError(UiText.Settings_DisableIncompleteHint);
        }
        finally { IsBusy = false; RefreshResultProperties(); RefreshManagementCommands(); }
    }

    public Task DeleteDisabledFileAsync(string id) => DeleteDisabledFilesAsync([id]);

    public async Task DeleteDisabledFilesAsync(IReadOnlyList<string> ids)
    {
        if (!CanEditFileManagement || ids.Count == 0) return;
        var records = disabledRecords.Where(record => ids.Contains(record.Id)).ToArray();
        if (records.Length == 0) return;
        var session = conflictSession;
        DisabledFiles.ClearFeedback();
        IsBusy = true;
        try
        {
            var preflight = await Task.Run(() => fileActionService.Preflight(
                records.Select(record => new FileDeletionCandidate(record.DisabledPath, record.Size,
                    record.LastWriteTimeUtc, "", record, record.Identity)).ToArray(), []));
            if (!preflight.CanExecute)
            {
                DisabledFiles.Error(DistinctFailureMessages(preflight.Problems));
                fileActionDialogs.ShowProblems(UiText.Settings_CannotDeleteNow, preflight.Problems);
                return;
            }
            if (!fileActionDialogs.ConfirmDeletion(preflight)) return;
            DisabledFiles.BeginLoading(ids);
            var result = await fileActionService.DeleteAsync(preflight);
            if (result.CompletedPaths.Count > 0)
            {
                lastDeleteOwner = "disabled";
                lastDeleteSnapshot = null;
                lastDeleteConflictSession = null;
                lastDeleteResultGeneration = resultGeneration;
                PublishDisabledMods(new(disabledRecords.Where(record => !result.CompletedPaths.Contains(
                    record.DisabledPath, StringComparer.OrdinalIgnoreCase)).ToArray(), []));
                var removedPaths = records.Where(record => !record.IsExternal
                    && result.CompletedPaths.Contains(record.DisabledPath, StringComparer.OrdinalIgnoreCase))
                    .Select(record => record.OriginalPath).ToArray();
                if (ReferenceEquals(session, conflictSession) && IsConflictComplete && removedPaths.Length > 0)
                    await UpdateConflictFilePathsAsync(session, removedPaths, restore: false);
                await RefreshFileManagementAsync();
                FileManagementFeedback = string.Join("\n", new[] { UiText.Settings_Recycled, FileManagementFeedback }.Where(text => text.Length > 0));
            }
            DisabledFiles.Report(UiText.Settings_ActionRecycle, result.CompletedPaths.Count, records.Length - result.CompletedPaths.Count, DistinctFailureMessages(result.Failures));
            ShowFileActionFailures(result, "删除");
        }
        catch (Exception exception) when (IsManagementException(exception)) { DisabledFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_DeleteIncomplete, exception.Message)); }
        finally { DisabledFiles.EndLoading(); IsBusy = false; RefreshResultProperties(); RefreshManagementCommands(); }
    }

    public async Task RestoreDisabledFilesAsync(IReadOnlyList<string> ids, bool showProblems = true)
    {
        if (IsBusy || ids.Count == 0) return;
        DisabledFiles.ClearFeedback();
        if (!ConfirmModChange(UiText.Settings_ActionEnable, ids.Count)) return;
        DisabledFiles.BeginLoading(ids);
        var records = disabledRecords.Where(record => ids.Contains(record.Id)).ToArray();
        var generation = resultGeneration;
        var session = conflictSession;
        IsBusy = true;
        try
        {
            var (result, nameTaken) = await Task.Run(() =>
            {
                var batch = modDisableService.Restore(ids);
                var occupied = ids.Count == 1 && records.Length == 1 && batch.CompletedPaths.Count == 0
                    && batch.Failures.Any(failure => PathRulesEqual(failure.Path, records[0].OriginalPath))
                    && File.Exists(records[0].OriginalPath);
                return (batch, occupied);
            });
            var restored = records.Where(record => !record.IsExternal
                && result.CompletedPaths.Contains(record.OriginalPath, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (generation == resultGeneration)
                RestoreDuplicateHistory(restored.Where(record => MatchesDuplicateHistoryFile(record.OriginalPath, record.Size, record.LastWriteTimeUtc))
                    .Select(record => record.OriginalPath).ToArray());
            if (ReferenceEquals(session, conflictSession) && IsConflictComplete && restored.Length > 0)
                await UpdateConflictFilePathsAsync(session, restored.Where(record => session.MatchesOriginalFile(
                    record.OriginalPath, record.Size, record.LastWriteTimeUtc)).Select(record => record.OriginalPath).ToArray(), restore: true);
            await FinishModChangeAsync(result, UiText.Settings_ActionEnable, restore: true, showProblems, nameTaken);
            if (IsConflictComplete) await RefreshConflictRowsAsync();
        }
        catch (Exception exception) when (IsManagementException(exception))
        {
            DisabledFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_EnableIncomplete, exception.Message));
            if (!showProblems) ShowHealthActionError(UiText.Settings_EnableIncompleteHint);
        }
        finally { DisabledFiles.EndLoading(); IsBusy = false; RefreshResultProperties(); RefreshManagementCommands(); }
    }

    private async Task FinishModChangeAsync(ModDisableBatchResult result, string action, bool restore, bool showProblems = true, bool nameTaken = false)
    {
        var failures = result.Failures.ToList();
        if (restore)
            PublishDisabledMods(new(disabledRecords.Where(record => !result.CompletedPaths.Contains(
                record.OriginalPath, StringComparer.OrdinalIgnoreCase)).ToArray(), []));
        try
        {
            var current = await Task.Run(modDisableService.Load);
            PublishDisabledMods(current);
            failures.AddRange(current.Failures);
        }
        catch (Exception exception) when (IsManagementException(exception))
        { failures.Add(new("", string.Format(UiText.Settings_RefreshDisabledRecordsFailed, exception.Message))); }
        var completed = result.CompletedPaths.Count > 0
            ? string.Format(UiText.Settings_FilesActionDoneCacheHint, action, result.CompletedPaths.Count) : "";
        FileManagementFeedback = string.Join("\n", new[] { completed }.Concat(failures.Select(failure => failure.Message))
            .Where(message => message.Length > 0).Distinct());
        var failed = result.Failures.Count(failure => failure.Path.Length > 0
            && !result.CompletedPaths.Contains(failure.Path, StringComparer.OrdinalIgnoreCase));
        DisabledFiles.Report(action, result.CompletedPaths.Count, failed, DistinctFailureMessages(failures), nameTaken);
        if (failures.Count > 0 && showProblems) fileActionDialogs.ShowProblems(string.Format(UiText.Settings_ActionNeedsAttention, action), failures);
        if (failures.Count > 0 && !showProblems) ShowHealthActionError(DistinctFailureMessages(failures));
    }

    public async Task RefreshFileManagementAsync()
    {
        FileManagementFeedback = "";
        DisabledModsResult? disabled = null;
        FileManagementData? data = null;
        try { disabled = await Task.Run(modDisableService.Load); }
        catch (Exception exception) when (IsManagementException(exception))
        { DisabledFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_RefreshDisabledRecordsFailed, exception.Message)); }
        try { data = await Task.Run(fileManagementStore.Load); }
        catch (Exception exception) when (IsManagementException(exception))
        {
            IgnoredFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_RefreshFailed, exception.Message));
            RecentDeletedFiles.Error(FileManagementFeedback);
        }
        try
        {
            var recent = await fileActionService.GetRecentlyDeletedAsync();
            RecentDeletedFiles.Replace(recent.Files.Select(record => new ManagedFileRow
            {
                Id = record.Id, Path = record.Item.OriginalPath, SizeText = record.Item.TargetKind == FileActionTargetKind.EmptyDirectory
                    ? "—" : DuplicateGroupViewModel.FormatBytes(record.Size),
                TimeText = ManagementTime(record.DeletedAtUtc), TimeTooltip = record.DeletedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                CanRestore = true, RestoreCommand = ManagementCommand(() => RestoreManagedFilesAsync([record.Id])),
            }));
            if (recent.Failures.Count > 0)
                RecentDeletedFiles.Error(FileManagementFeedback = DistinctFailureMessages(recent.Failures));
        }
        catch (Exception exception) when (IsManagementException(exception)) { RecentDeletedFiles.Error(FileManagementFeedback = string.Format(UiText.Settings_RefreshFailed, exception.Message)); }
        if (data is not null) PublishManagementData(data);
        if (disabled is not null)
        {
            PublishDisabledMods(disabled);
            if (IsConflictComplete)
                await UpdateConflictFilePathsAsync(conflictSession, SieveDisabledRecords.Where(record => conflictSession.MatchesOriginalFile(
                    record.OriginalPath, record.Size, record.LastWriteTimeUtc)).Select(record => record.OriginalPath).ToArray(), restore: true);
        }
        RefreshResultProperties();
    }

    private void StartFileManagementRefresh()
    {
        if (!CanEditFileManagement) return;
        FileManagementRefreshTask = RunFileManagementRefreshAsync();
    }

    private async Task RunFileManagementRefreshAsync()
    {
        IsFileManagementRefreshing = true;
        DisabledFiles.BeginLoading();
        RecentDeletedFiles.BeginLoading();
        IgnoredFiles.BeginLoading();
        try { await RefreshFileManagementAsync(); }
        finally
        {
            DisabledFiles.EndLoading();
            RecentDeletedFiles.EndLoading();
            IgnoredFiles.EndLoading();
            IsFileManagementRefreshing = false;
        }
    }

    public async Task RestoreManagedFilesAsync(IReadOnlyList<string> ids)
    {
        RecentDeletedFiles.BeginLoading(ids);
        try
        {
            var result = await fileActionService.RestoreDeletedAsync(ids);
            if (result.CompletedPaths.Count > 0)
            {
                var records = (result.RestoredRecords ?? []).Where(record => record.DisabledMod is null
                    && record.Item.TargetKind == FileActionTargetKind.File).ToArray();
                SynchronizeHealthRestoredRecords(result.RestoredRecords ?? []);
                var duplicatePaths = records.Where(record => MatchesDuplicateHistoryFile(record.Item.OriginalPath, record.Size, record.LastWriteTimeUtc))
                    .Select(record => record.Item.OriginalPath).ToArray();
                RestoreDuplicateHistory(duplicatePaths);
                var conflictPaths = records.Where(record => conflictSession.MatchesOriginalFile(record.Item.OriginalPath, record.Size,
                    record.LastWriteTimeUtc)).Select(record => record.Item.OriginalPath).ToArray();
                if (IsConflictComplete && conflictPaths.Length > 0) await UpdateConflictFilePathsAsync(conflictSession, conflictPaths, restore: true);
            }
            ShowFileActionFailures(result, "恢复");
            await RefreshFileManagementAsync();
            RecentDeletedFiles.Report(UiText.Settings_ActionRestore, result.CompletedPaths.Count, ids.Count - result.CompletedPaths.Count,
                DistinctFailureMessages(result.Failures));
        }
        finally { RecentDeletedFiles.EndLoading(); }
    }

    private void TrackDuplicateHistory(IReadOnlyList<DuplicateGroup> snapshot, int generation, IReadOnlyList<string> paths)
    {
        if (duplicateHistoryGeneration != generation)
        {
            duplicateHistoryGeneration = generation;
            duplicateHistorySnapshot = snapshot;
            duplicateHistoryMissingPaths.Clear();
        }
        duplicateHistoryMissingPaths.UnionWith(paths);
    }

    private void RestoreDuplicateHistory(IReadOnlyList<string> paths)
    {
        if (duplicateHistoryGeneration != resultGeneration || !paths.Any(duplicateHistoryMissingPaths.Contains)) return;
        duplicateHistoryMissingPaths.ExceptWith(paths);
        resultSession.RestoreCompletedPaths(duplicateHistorySnapshot, duplicateHistoryMissingPaths);
    }

    private void RefreshManagementCommands()
    {
        if (RecentDeletedFiles is null) return;
        RefreshFileManagementCommand.RaiseCanExecuteChanged();
        foreach (var section in new[] { DisabledFiles, RecentDeletedFiles, IgnoredFiles })
        {
            section.ToggleMultiSelectCommand.RaiseCanExecuteChanged();
            section.SelectAllCommand.RaiseCanExecuteChanged();
            section.ClearSelectionCommand.RaiseCanExecuteChanged();
            section.BulkRestoreCommand?.RaiseCanExecuteChanged();
            section.BulkDeleteCommand?.RaiseCanExecuteChanged();
            section.BulkRemoveCommand?.RaiseCanExecuteChanged();
            (section.AddCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (section.AddCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            section.OpenFolderCommand?.RaiseCanExecuteChanged();
            foreach (var row in section.Files)
            {
                row.RestoreCommand?.RaiseCanExecuteChanged(); row.RemoveCommand?.RaiseCanExecuteChanged(); row.DeleteCommand?.RaiseCanExecuteChanged();
            }
        }
    }
}
