using System.IO;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    public AsyncRelayCommand DeleteSelectedHealthFilesCommand { get; private set; } = null!;
    public AsyncRelayCommand DisableSelectedHealthFilesCommand { get; private set; } = null!;
    public RelayCommand IgnoreSelectedHealthFilesCommand { get; private set; } = null!;

    public bool IsHealthMultiSelect
    {
        get => healthSession.IsMultiSelect;
        set
        {
            if (IsBusy || !IsHealthComplete || value == healthSession.IsMultiSelect) return;
            healthSession.SetMultiSelect(value);
            RefreshHealthSelection();
        }
    }
    public bool CanEditHealthSelection => IsHealthComplete && !IsBusy;
    public int HealthSelectedCount => healthSession.SelectedCount;
    public string HealthSelectionText => string.Format(UiText.Health_SelectedCount, HealthSelectedCount);
    public string HealthMultiSelectText => IsHealthMultiSelect ? UiText.Health_CancelMultiSelect : UiText.Health_MultiSelect;
    public bool CanRunHealthSelectionAction => IsHealthMultiSelect && HealthSelectedCount > 0 && !IsBusy && IsHealthComplete;

    internal bool HealthActionAppliesToSelection(object? value) =>
        ((value as HealthFindingRow)?.Issue ?? value as HealthIssue) is { } issue && healthSession.Contains(issue) && healthSession.IsSelected(issue);

    internal void SetHealthFileSelected(HealthFindingRow row, bool selected)
    {
        if (IsBusy || !IsHealthComplete) return;
        healthSession.SetSelected(row, selected);
        RefreshHealthSelection();
    }

    private void InitializeHealthSelection()
    {
        DeleteSelectedHealthFilesCommand = new(DeleteSelectedHealthFilesAsync,
            _ => ShowHealthActionError(UiText.Health_DeleteFailedRescan), () => CanRunHealthSelectionAction);
        DisableSelectedHealthFilesCommand = new(DisableSelectedHealthFilesAsync,
            _ => ShowHealthActionError(UiText.Health_DisableFailedRescan), () => CanRunHealthSelectionAction);
        IgnoreSelectedHealthFilesCommand = new(_ => IgnoreSelectedHealthFiles(), _ => CanRunHealthSelectionAction);
    }

    private void RefreshHealthSelection()
    {
        OnPropertiesChanged(nameof(IsHealthMultiSelect), nameof(HealthSelectedCount), nameof(HealthSelectionText),
            nameof(HealthMultiSelectText), nameof(CanEditHealthSelection), nameof(CanRunHealthSelectionAction));
        RaiseCanExecuteChanged(DeleteSelectedHealthFilesCommand, DisableSelectedHealthFilesCommand);
        RaiseCanExecuteChanged(IgnoreSelectedHealthFilesCommand);
    }

    private List<FileDeletionCandidate> HealthSelectionCandidates(bool disable, List<FileActionFailure> failures)
    {
        var candidates = new List<FileDeletionCandidate>();
        foreach (var issue in healthSession.SelectedIssues)
        {
            if (disable && Path.GetExtension(issue.Path).ToLowerInvariant() is not (".package" or ".ts4script"))
            { failures.Add(new(issue.Path, UiText.Health_DisableUnsupported)); continue; }
            if (issue.Stamp is not { Identity: not null } stamp)
            { failures.Add(new(issue.Path, UiText.Health_IdentityUnavailable)); continue; }
            var disabled = FindSieveDisabledRecord(issue.Path, stamp.Length, stamp.LastWriteTimeUtc, stamp.Identity);
            if (disable && disabled is not null)
            { failures.Add(new(issue.Path, UiText.Health_AlreadyDisabled)); continue; }
            candidates.Add(new(disabled?.DisabledPath ?? issue.Path, stamp.Length, stamp.LastWriteTimeUtc,
                "健康检查", disabled, stamp.Identity));
        }
        return candidates;
    }

    private void ShowHealthSelectionFailures(string action, IReadOnlyList<FileActionFailure> failures, string additionalErrors = "")
    {
        if (failures.Count > 0)
            ShowHealthActionError(string.Join("\n", new[] { additionalErrors,
                string.Format(UiText.Health_FilesActionFailed, failures.Select(failure => failure.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(), action, DistinctFailureMessages(failures)) }.Where(text => text.Length > 0)));
    }

    private async Task DeleteSelectedHealthFilesAsync()
    {
        if (!CanRunHealthSelectionAction) return;
        var health = healthSession;
        var conflict = conflictSession;
        var generation = resultGeneration;
        var snapshot = Groups.Select(group => group.Model).ToArray();
        var failures = new List<FileActionFailure>();
        var selected = HealthSelectionCandidates(disable: false, failures);
        IsBusy = true;
        try
        {
            // 每项仍经过原服务的快照核对；不支持的项目不阻止其余文件进入同一个撤回批次。
            var checks = await Task.Run(() => selected.Select(candidate => fileActionService.Preflight([candidate], [])).ToArray());
            if (!ReferenceEquals(health, healthSession)) return;
            failures.AddRange(checks.SelectMany(check => check.Problems));
            var candidates = checks.Where(check => check.CanExecute).SelectMany(check => check.Candidates).ToArray();
            if (candidates.Length == 0) { ShowHealthSelectionFailures(UiText.Health_DeleteVerb, failures); return; }
            var preflight = new FileDeletionPreflight(candidates, [], []);
            if (!fileActionDialogs.ConfirmDeletion(preflight) || !ReferenceEquals(health, healthSession)) return;
            var result = await fileActionService.DeleteAsync(preflight);
            failures.AddRange(result.Failures);
            if (result.CompletedPaths.Count > 0)
            {
                var byPath = candidates.ToDictionary(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase);
                var logicalPaths = result.CompletedPaths.Select(path => byPath[path].DisabledMod?.OriginalPath ?? path).ToArray();
                if (!ReferenceEquals(health, healthSession))
                {
                    if (generation == resultGeneration) resultSession.SynchronizeDeletedPaths(logicalPaths);
                    fileActionService.ClearLastDelete();
                    return;
                }
                RememberDeletion("health", conflict, snapshot, generation, result.CompletedPaths);
                SynchronizeHealthDeletedPaths(result.CompletedPaths);
                PublishDisabledMods(new(disabledRecords.Where(record => !result.CompletedPaths.Contains(
                    record.DisabledPath, StringComparer.OrdinalIgnoreCase)).ToArray(), []));
                if (ReferenceEquals(conflict, conflictSession))
                    await UpdateConflictFilePathsAsync(conflict, logicalPaths, restore: false);
                if (generation == resultGeneration) resultSession.SynchronizeDeletedPaths(logicalPaths);
                health.ActionStatus = string.Format(UiText.Health_FilesDeleted, result.CompletedPaths.Count);
            }
            if (ReferenceEquals(health, healthSession)) ShowHealthSelectionFailures(UiText.Health_DeleteVerb, failures);
        }
        catch (Exception)
        {
            if (ReferenceEquals(health, healthSession)) ShowHealthActionError(UiText.Health_DeleteFailed);
        }
        finally
        {
            IsBusy = false;
            RefreshResultProperties();
            RefreshConflictResults();
            RefreshHealthResults();
        }
    }

    private async Task DisableSelectedHealthFilesAsync()
    {
        if (!CanRunHealthSelectionAction) return;
        var health = healthSession;
        ShowHealthActionError("");
        var failures = new List<FileActionFailure>();
        var candidates = HealthSelectionCandidates(disable: true, failures);
        if (candidates.Count == 0) { ShowHealthSelectionFailures(UiText.Health_DisableVerb, failures); return; }
        if (!fileActionDialogs.ConfirmFiles(UiText.Health_DisableFilesTitle, ConflictConfirmation(UiText.Health_DisableVerb, candidates.Count, closeGame: true))) return;
        var stamps = candidates.ToDictionary(candidate => candidate.Path,
            candidate => new FileStamp(candidate.ExpectedSize, candidate.ExpectedLastWriteTimeUtc, candidate.ExpectedIdentity), StringComparer.OrdinalIgnoreCase);
        await DisableFilesAsync(candidates.Select(candidate => candidate.Path).ToArray(), stamps, confirmed: true, showProblems: false);
        if (!ReferenceEquals(health, healthSession)) return;
        health.ActionStatus = FileManagementFeedback;
        health.DeselectPaths(candidates.Where(candidate => FindSieveDisabledRecord(candidate.Path,
            candidate.ExpectedSize, candidate.ExpectedLastWriteTimeUtc, candidate.ExpectedIdentity) is not null).Select(candidate => candidate.Path));
        ShowHealthSelectionFailures(UiText.Health_DisableVerb, failures, HealthActionErrorText);
        RefreshHealthResults();
    }

    private void IgnoreSelectedHealthFiles()
    {
        if (!CanRunHealthSelectionAction) return;
        var issues = healthSession.SelectedIssues;
        var allIgnored = issues.All(issue => ignoredRecords.Any(record => PathRulesEqual(record.Path, issue.Path)));
        var action = allIgnored ? UiText.Health_StopIgnoringVerb : UiText.Health_IgnoreVerb;
        if (issues.Count > 1 && !fileActionDialogs.ConfirmFiles(UiText.Health_IgnoreFilesTitle, ConflictConfirmation(action, issues.Count, closeGame: false))) return;
        var paths = issues.Select(issue => issue.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!ChangeManagementData(data => data with
            {
                Ignored = allIgnored ? data.Ignored.Where(record => !paths.Contains(record.Path)).ToArray()
                    : data.Ignored.Concat(issues.Select(issue => new IgnoredFileRecord(issue.Path, issue.Stamp?.Length ?? 0, DateTime.UtcNow)))
                        .DistinctBy(record => record.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            }))
        { ShowHealthActionError(UiText.Health_SaveIgnoredFailed); return; }
        healthSession.DeselectPaths(paths);
        healthSession.ActionStatus = string.Format(UiText.Health_FilesActionDone, action, paths.Count);
        RefreshHealthResults();
    }
}
