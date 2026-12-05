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
    public string HealthSelectionText => $"已勾选 {HealthSelectedCount} 份文件";
    public string HealthMultiSelectText => IsHealthMultiSelect ? "取消多选" : "多选";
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
            _ => ShowHealthActionError("删除没有完成，请重新检查后重试"), () => CanRunHealthSelectionAction);
        DisableSelectedHealthFilesCommand = new(DisableSelectedHealthFilesAsync,
            _ => ShowHealthActionError("禁用没有完成，请重新检查后重试"), () => CanRunHealthSelectionAction);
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
            { failures.Add(new(issue.Path, "这种文件不能禁用，只有 package 和 ts4script 支持禁用")); continue; }
            if (issue.Stamp is not { Identity: not null } stamp)
            { failures.Add(new(issue.Path, "检查时未能取得可靠的文件身份，请重新检查")); continue; }
            var disabled = FindSieveDisabledRecord(issue.Path, stamp.Length, stamp.LastWriteTimeUtc, stamp.Identity);
            if (disable && disabled is not null)
            { failures.Add(new(issue.Path, "这个文件已经禁用")); continue; }
            candidates.Add(new(disabled?.DisabledPath ?? issue.Path, stamp.Length, stamp.LastWriteTimeUtc,
                "健康检查", disabled, stamp.Identity));
        }
        return candidates;
    }

    private void ShowHealthSelectionFailures(string action, IReadOnlyList<FileActionFailure> failures, string additionalErrors = "")
    {
        if (failures.Count > 0)
            ShowHealthActionError(string.Join("\n", new[] { additionalErrors,
                $"{failures.Select(failure => failure.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()} 个文件未能{action}：\n{DistinctFailureMessages(failures)}" }.Where(text => text.Length > 0)));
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
            if (candidates.Length == 0) { ShowHealthSelectionFailures("删除", failures); return; }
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
                health.ActionStatus = $"本次删除 {result.CompletedPaths.Count} 个文件，已移入回收站";
            }
            if (ReferenceEquals(health, healthSession)) ShowHealthSelectionFailures("删除", failures);
        }
        catch (Exception)
        {
            if (ReferenceEquals(health, healthSession)) ShowHealthActionError("删除没有完成，请确认文件仍存在且没有被其他程序占用");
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
        if (candidates.Count == 0) { ShowHealthSelectionFailures("禁用", failures); return; }
        if (!fileActionDialogs.ConfirmFiles("禁用文件", ConflictConfirmation("禁用", candidates.Count, closeGame: true))) return;
        var stamps = candidates.ToDictionary(candidate => candidate.Path,
            candidate => new FileStamp(candidate.ExpectedSize, candidate.ExpectedLastWriteTimeUtc, candidate.ExpectedIdentity), StringComparer.OrdinalIgnoreCase);
        await DisableFilesAsync(candidates.Select(candidate => candidate.Path).ToArray(), stamps, confirmed: true, showProblems: false);
        if (!ReferenceEquals(health, healthSession)) return;
        health.ActionStatus = FileManagementFeedback;
        health.DeselectPaths(candidates.Where(candidate => FindSieveDisabledRecord(candidate.Path,
            candidate.ExpectedSize, candidate.ExpectedLastWriteTimeUtc, candidate.ExpectedIdentity) is not null).Select(candidate => candidate.Path));
        ShowHealthSelectionFailures("禁用", failures, HealthActionErrorText);
        RefreshHealthResults();
    }

    private void IgnoreSelectedHealthFiles()
    {
        if (!CanRunHealthSelectionAction) return;
        var issues = healthSession.SelectedIssues;
        var allIgnored = issues.All(issue => ignoredRecords.Any(record => PathRulesEqual(record.Path, issue.Path)));
        var action = allIgnored ? "取消忽略" : "忽略";
        if (issues.Count > 1 && !fileActionDialogs.ConfirmFiles("忽略文件", ConflictConfirmation(action, issues.Count, closeGame: false))) return;
        var paths = issues.Select(issue => issue.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!ChangeManagementData(data => data with
            {
                Ignored = allIgnored ? data.Ignored.Where(record => !paths.Contains(record.Path)).ToArray()
                    : data.Ignored.Concat(issues.Select(issue => new IgnoredFileRecord(issue.Path, issue.Stamp?.Length ?? 0, DateTime.UtcNow)))
                        .DistinctBy(record => record.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            }))
        { ShowHealthActionError("无法保存忽略名单，请检查工具数据目录是否可以写入"); return; }
        healthSession.DeselectPaths(paths);
        healthSession.ActionStatus = $"已{action} {paths.Count} 个文件";
        RefreshHealthResults();
    }
}
