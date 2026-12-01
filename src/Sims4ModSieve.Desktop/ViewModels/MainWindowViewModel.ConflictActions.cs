using System.Diagnostics;
using System.IO;
using System.Windows;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string? lastDeleteOwner;
    private readonly HashSet<string> lastDeletePendingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> conflictDetailsCopy;
    private ConflictResultSession? lastDeleteConflictSession;
    private ConflictRelationshipsViewModel? conflictRelationships;
    public ConflictRelationshipsViewModel? ConflictRelationships
    {
        get => conflictRelationships;
        private set => SetProperty(ref conflictRelationships, value);
    }
    public RelayCommand IgnoreConflictCommand { get; private set; } = null!;
    public RelayCommand OpenConflictRelationshipsCommand { get; private set; } = null!;
    public RelayCommand CloseConflictRelationshipsCommand { get; private set; } = null!;
    public RelayCommand JumpToConflictGroupCommand { get; private set; } = null!;
    public RelayCommand OpenConflictDuplicatesCommand { get; private set; } = null!;
    public RelayCommand DeleteConflictFileCommand { get; private set; } = null!;
    public RelayCommand OpenConflictFolderCommand { get; private set; } = null!;
    public RelayCommand CopyConflictDetailsCommand { get; private set; } = null!;
    public RelayCommand CopyConflictPathCommand { get; private set; } = null!;
    public RelayCommand ToggleConflictFileEnabledCommand { get; private set; } = null!;
    public Task ConflictFileActionTask { get; private set; } = Task.CompletedTask;
    public event Action<string>? ConflictGroupLocationRequested;
    public event Action<DuplicateGroupViewModel>? DuplicateGroupLocationRequested;
    public bool CanUndoConflictDelete => lastDeleteOwner == "conflict" && fileActionService.CanUndoLastDelete;
    private string conflictFileActionStatusText = string.Empty;
    private bool showConflictFileManagementLink;
    public bool ShowConflictFileManagementLink { get => showConflictFileManagementLink; private set => SetProperty(ref showConflictFileManagementLink, value); }
    public string ConflictFileActionStatusText
    {
        get => conflictFileActionStatusText;
        private set { ShowConflictFileManagementLink = false; SetProperty(ref conflictFileActionStatusText, value); }
    }

    private void InitializeConflictActions()
    {
        CopyConflictPathCommand = new RelayCommand(value =>
        {
            if (value is not ConflictResultRow { File: not null } row) return;
            try { conflictDetailsCopy(CurrentConflictPath(row)); }
            catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException)
            { ConflictFileActionStatusText = "复制未完成"; }
        });
        ToggleConflictFileEnabledCommand = new RelayCommand(value =>
        {
            if (value is not ConflictResultRow row) return;
            if (ConflictActionAppliesToSelection(row)) { ConflictFileActionTask = DisableSelectedConflictFilesAsync(); return; }
            ConflictFileActionTask = ToggleConflictFileEnabledAsync(row);
        }, CanRunConflictRowAction);
        IgnoreConflictCommand = new RelayCommand(value =>
        {
            if (!IsConflictComplete || value is not ConflictResultRow row) return;
            if (ConflictActionAppliesToSelection(row)) { IgnoreSelectedConflictFiles(); return; }
            TogglePersistentIgnoredFile(row);
        }, _ => !IsBusy);
        OpenConflictRelationshipsCommand = new RelayCommand(value =>
        {
            if (value is ConflictResultRow { File: { } file }) ConflictRelationships = conflictSession.Relationships(file.Path);
        }, _ => !IsBusy);
        CloseConflictRelationshipsCommand = new RelayCommand(_ => ConflictRelationships = null);
        JumpToConflictGroupCommand = new RelayCommand(value =>
        {
            if (value is ConflictGroupLink link) ConflictRowsRefreshTask = LocateConflictGroupAsync(link);
        }, _ => !IsBusy);
        OpenConflictDuplicatesCommand = new RelayCommand(value =>
        {
            ConflictRelationships = null;
            ShowScanner();
            var key = value is ConflictGroupLink link ? link.Key : null;
            var duplicate = conflictSession.Cards.FirstOrDefault(card => card.Key == key)?.Duplicate;
            var match = duplicate is null ? null : Groups.FirstOrDefault(group => group.Model.Sha256 == duplicate.Sha256
                && group.Model.FileSize == duplicate.FileSize && group.Model.Files.Any(file => duplicate.Files.Any(other => PathRulesEqual(file.Path, other.Path))));
            if (match is not null) DuplicateGroupLocationRequested?.Invoke(match);
        }, _ => !IsBusy);
        OpenConflictFolderCommand = new RelayCommand(value =>
        {
            var path = value switch { ConflictResultRow row => CurrentConflictPath(row), ConflictFile file => file.Path, _ => null };
            if (path is null) return;
            try
            {
                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                start.ArgumentList.Add("/select,");
                start.ArgumentList.Add(path);
                Process.Start(start);
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
            { fileActionDialogs.ShowProblems("无法打开文件夹", [new(path, exception.Message)]); }
        });
        CopyConflictDetailsCommand = new RelayCommand(value =>
        {
            if (value is not ConflictResultRow row || row.CopyText.Length == 0) return;
            try { conflictDetailsCopy(row.CopyText); }
            catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException)
            { ConflictFileActionStatusText = "复制未完成"; }
        });
        DeleteConflictFileCommand = new RelayCommand(value =>
        {
            if (value is not ConflictResultRow row) return;
            if (ConflictActionAppliesToSelection(row)) { ConflictFileActionTask = DeleteSelectedConflictFilesAsync(); return; }
            ConflictFileActionTask = DeleteConflictFileAsync(row);
        }, CanRunConflictRowAction);
    }

    private bool CanRunConflictRowAction(object? value) => !IsBusy && value is ConflictResultRow row
        && (ConflictActionAppliesToSelection(row) || row.File is { Stamp: not null });

    private DisabledModRecord? DisabledRecordFor(ConflictResultRow row) => row.File is { Stamp: { } stamp } file
        ? SieveDisabledRecords.FirstOrDefault(record => PathRulesEqual(record.OriginalPath, file.Path)
            && record.Size == stamp.Length && record.LastWriteTimeUtc == stamp.LastWriteTimeUtc
            && record.Identity is not null && record.Identity == stamp.Identity) : null;

    private string CurrentConflictPath(ConflictResultRow row) => DisabledRecordFor(row)?.DisabledPath ?? row.File?.Path ?? "";

    public async Task ToggleConflictFileEnabledAsync(ConflictResultRow row)
    {
        if (IsBusy || !IsConflictComplete || row.File?.Stamp is not { } stamp
            || !conflictSession.MatchesOriginalFile(row.File.Path, stamp.Length, stamp.LastWriteTimeUtc)) return;
        var record = DisabledRecordFor(row);
        if (record is null)
        {
            if ((await RefreshMissingResultMembersAsync([row.File.Path], fromConflicts: true)).Count == 0) return;
            await DisableFilesAsync([row.File.Path],
                new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase) { [row.File.Path] = stamp });
        }
        else await RestoreDisabledFilesAsync([record.Id]);
        ConflictFileActionStatusText = FileManagementFeedback;
        if (record is null)
        {
            var disabledCount = SieveDisabledRecords.Count(item => PathRulesEqual(item.OriginalPath, row.File.Path)
                && item.Size == stamp.Length && item.LastWriteTimeUtc == stamp.LastWriteTimeUtc
                && item.Identity is not null && item.Identity == stamp.Identity);
            if (disabledCount > 0)
            {
                ConflictFileActionStatusText = $"已禁用 {disabledCount} 个文件，";
                ShowConflictFileManagementLink = true;
            }
        }
    }

    private async Task LocateConflictGroupAsync(ConflictGroupLink link)
    {
        if (!conflictSession.Cards.Any(card => card.Key == link.Key)) return;
        ConflictRelationships = null;
        conflictView = "all";
        conflictFilter = "all";
        showSelectedConflicts = false;
        conflictTypes.UnionWith(["override", "collection", "suspected", "duplicates", "script-conflict", "script-duplicate"]);
        if (conflictSession.IsGroupIgnored(link.Key)) showIgnoredConflicts = true;
        if (!conflictSession.GetExpandedKeysSnapshot().Contains(link.Key)) conflictSession.ToggleExpanded(link.Key);
        RefreshConflictFilterChoices();
        foreach (var property in new[] { nameof(ConflictView), nameof(ConflictFilter), nameof(IsAllFilterSelected), nameof(IsDifferentFilterSelected),
            nameof(IsSameFilterSelected), nameof(IsIncompleteFilterSelected) }) OnPropertyChanged(property);
        await RefreshConflictRowsAsync();
        ConflictGroupLocationRequested?.Invoke(link.Key);
    }

    public async Task DeleteConflictFileAsync(ConflictResultRow row)
    {
        if (IsBusy || row.File?.Stamp is not { } stamp || !conflictSession.Cards.Any(card => card.Key == row.OwnerKey
            && card.Files.Any(file => PathRulesEqual(file.Path, row.File.Path)))
            && !conflictSession.Problems.Any(problem => PathRulesEqual(problem.Path, row.File.Path))) return;
        var originalRows = conflictRows;
        var restoreViewport = ConflictViewportCaptureRequested?.Invoke(false);
        if ((await RefreshMissingResultMembersAsync([row.File.Path], fromConflicts: true)).Count == 0) return;
        if (DisabledRecordFor(row) is { } disabled)
        {
            await DeleteDisabledFileAsync(disabled.Id);
            ConflictFileActionStatusText = FileManagementFeedback;
            return;
        }
        var session = conflictSession;
        var duplicateHash = session.Cards.FirstOrDefault(card => card.Key == row.OwnerKey)?.Duplicate?.Sha256;
        if (!ReferenceEquals(conflictRows, originalRows)) restoreViewport = ConflictViewportCaptureRequested?.Invoke(false);
        await DeleteResultFileAsync(new(row.File.Path, stamp.Length, stamp.LastWriteTimeUtc, row.GroupLabel,
            ExpectedIdentity: stamp.Identity, ExpectedSha256: duplicateHash), session, restoreViewport: restoreViewport);
    }

    private async Task DeleteResultFileAsync(FileDeletionCandidate candidate, ConflictResultSession session,
        string owner = "conflict", HealthResultSession? health = null, ConflictViewportCapture? restoreViewport = null)
    {
        var isDirectory = candidate.TargetKind == FileActionTargetKind.EmptyDirectory;
        var duplicateGeneration = resultGeneration;
        var duplicateSnapshot = Groups.Select(group => group.Model).ToArray();
        bool IsCurrent() => owner == "health" ? ReferenceEquals(health, healthSession) : ReferenceEquals(session, conflictSession);
        IsBusy = true;
        try
        {
            var preflight = await Task.Run(() => fileActionService.Preflight(
                [candidate], []));
            if (!IsCurrent()) return;
            if (!preflight.CanExecute)
            {
                if (owner == "health") ShowHealthActionError(string.Join("\n", preflight.Problems.Select(problem => problem.Message).Distinct()));
                else fileActionDialogs.ShowProblems("暂时不能删除", preflight.Problems);
                return;
            }
            if (!fileActionDialogs.ConfirmDeletion(preflight)) return;
            if (!IsCurrent()) return;
            var result = await fileActionService.DeleteAsync(preflight);
            var logicalPaths = candidate.DisabledMod is { } disabled
                ? result.CompletedPaths.Select(path => PathRulesEqual(path, disabled.DisabledPath) ? disabled.OriginalPath : path).ToArray()
                : result.CompletedPaths;
            if (result.CompletedPaths.Count > 0)
            {
                if (!IsCurrent())
                {
                    if (!isDirectory && duplicateGeneration == resultGeneration) resultSession.SynchronizeDeletedPaths(result.CompletedPaths);
                    fileActionService.ClearLastDelete();
                    return;
                }
                if (isDirectory)
                {
                    lastDeleteOwner = "health";
                    lastDeleteHealthSession = health;
                    lastDeleteConflictSession = null;
                    lastDeleteSnapshot = null;
                    lastDeletePendingPaths.Clear();
                    lastDeletePendingPaths.UnionWith(result.CompletedPaths);
                    health!.ApplyDeletedDirectoryRecords(result.DeletedRecords ?? []);
                }
                else RememberDeletion(owner, session, duplicateSnapshot, duplicateGeneration, result.CompletedPaths);
                if (!isDirectory && ReferenceEquals(session, conflictSession))
                {
                    // 旧投影继续使用其不可变快照，更新完成后才发布新行。
                    await UpdateConflictFilePathsAsync(session, logicalPaths, restore: false, restoreViewport);
                }
                if (!isDirectory && duplicateGeneration == resultGeneration) resultSession.SynchronizeDeletedPaths(logicalPaths);
                if (owner == "health")
                {
                    lastDeleteHealthSession = health;
                    health!.ActionStatus = isDirectory ? $"本次删除 {result.CompletedPaths.Count} 个空文件夹，已移入回收站"
                        : $"本次删除 {result.CompletedPaths.Count} 个文件，已移入回收站";
                }
                else if (ReferenceEquals(session, conflictSession)) ConflictFileActionStatusText = $"本次删除 {result.CompletedPaths.Count} 个文件，已移入回收站";
            }
            if (owner == "health")
            {
                if (!isDirectory) SynchronizeHealthDeletedPaths(result.CompletedPaths);
                if (result.Failures.Count > 0) ShowHealthActionError(string.Join("\n", result.Failures.Select(failure => failure.Message).Distinct()));
                if (candidate.DisabledMod is not null && result.CompletedPaths.Count > 0) await RefreshFileManagementAsync();
            }
            else ShowFileActionFailures(result, "删除");
        }
        catch (Exception exception)
        {
            if (owner == "health") ShowHealthActionError("删除没有完成，请确认文件仍存在且没有被其他程序占用");
            else unexpectedErrorHandler.Report("删除没有完成", exception);
        }
        finally { IsBusy = false; RefreshResultProperties(); RefreshConflictResults(); RefreshHealthResults(); }
    }

    private void RememberDeletion(string owner, ConflictResultSession session, IReadOnlyList<DuplicateGroup> snapshot, int generation, IReadOnlyList<string> completedPaths)
    {
        TrackDuplicateHistory(snapshot, generation, completedPaths);
        lastDeletePendingPaths.Clear();
        lastDeletePendingPaths.UnionWith(completedPaths);
        lastDeleteOwner = owner;
        lastDeleteHealthSession = healthSession;
        lastDeleteConflictSession = session;
        lastDeleteSnapshot = snapshot;
        lastDeleteResultGeneration = generation;
    }

    private void ClearConflictFileActionHistory()
    {
        ConflictFileActionStatusText = string.Empty;
        if (lastDeleteOwner == "conflict") ClearFileActionHistory();
    }

    private async Task UpdateConflictFilePathsAsync(ConflictResultSession session, IReadOnlyList<string> paths, bool restore,
        ConflictViewportCapture? restoreViewport = null, bool refreshMissingMembers = false)
    {
        var prepared = session.ProjectionSnapshot();
        await Task.Run(() =>
        {
            if (restore) prepared.ApplyRestoredPaths(paths);
            else if (refreshMissingMembers) prepared.ApplyMissingPaths(paths);
            else prepared.ApplyDeletedPaths(paths);
        });
        if (!ReferenceEquals(session, conflictSession) || !IsConflictComplete) return;
        session.AcceptFileChanges(prepared);
        if (!restore)
        {
            conflictSelectedPaths.ExceptWith(paths);
            RefreshConflictSelection();
        }
        if (ConflictRelationships is { } relationships) ConflictRelationships = session.Relationships(relationships.File.Path);
        await RefreshConflictRowsAsync(restoreViewport?.Restore, animateRemoval: !restore && !refreshMissingMembers, removalViewport: restoreViewport);
        RefreshConflictResults();
    }
}
