using System.Windows;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Desktop.Components;

namespace Sims4ModSieve.Desktop.Services;

public interface IFileActionDialogService
{
    bool ConfirmDeletion(FileDeletionPreflight preflight);

    bool ConfirmFiles(string title, string message);

    void ShowProblems(string title, IReadOnlyList<FileActionFailure> failures);

    void ShowFileActionResultProblems(string title, IReadOnlyList<FileActionFailure> failures) =>
        ShowProblems(title, failures);

    void ShowResultRefreshNotice(int changedGroupCount) { }

    bool ShowConflictGroupingWarning(ConflictGroupingSize size) => false;
}

public sealed class FileActionDialogService : IFileActionDialogService
{
    public void ShowResultRefreshNotice(int changedGroupCount)
    {
        new WarningDialog(UiText.Dialog_NoticeTitle, UiText.Dialog_ResultsChanged, closeLabel: UiText.Common_Refresh, primaryCloseButton: true)
        {
            Owner = Application.Current?.MainWindow,
        }.ShowDialog();
    }

    public bool ShowConflictGroupingWarning(ConflictGroupingSize size)
    {
        var duplicateCopies = size.Reason == "duplicate-copies";
        var message = size.WarningMessage.TrimStart('\u26A0', '\uFE0F');
        if (duplicateCopies)
        {
            // 保持括号内的副本数量在同一行，同时允许正文自然换行。
            message = message.Replace("份）", "\u2060份）", StringComparison.Ordinal);
        }

        var dialog = new WarningDialog(UiText.Dialog_ScanIncompleteTitle, message, duplicateCopies ? UiText.Dialog_OpenDuplicateCheck : null)
        {
            Owner = Application.Current?.MainWindow,
        };
        return dialog.ShowDialog() == true;
    }

    public bool ConfirmDeletion(FileDeletionPreflight preflight)
    {
        if (preflight.Candidates.All(candidate => candidate.TargetKind == FileActionTargetKind.EmptyDirectory))
            return ConfirmFiles(UiText.Dialog_DeleteEmptyFoldersTitle, MultiFileConfirmationWindow.EmptyDirectoryConfirmationMessage(preflight.Candidates.Count));
        return ConfirmFiles(UiText.Dialog_DeleteFilesTitle, MultiFileConfirmationWindow.ConfirmationMessage(
            UiText.Common_Delete, preflight.Candidates.Count, closeGame: true));
    }

    public bool ConfirmFiles(string title, string message)
    {
        var dialog = new MultiFileConfirmationWindow(title, message)
        {
            Owner = Application.Current?.MainWindow,
        };
        return dialog.ShowDialog() == true;
    }

    public void ShowFileActionResultProblems(string title, IReadOnlyList<FileActionFailure> failures)
    {
        if (failures.Count == 0) return;
        new WarningDialog(title, failures) { Owner = Application.Current?.MainWindow }.ShowDialog();
    }

    public void ShowProblems(string title, IReadOnlyList<FileActionFailure> failures)
    {
        if (failures.Count == 0)
        {
            return;
        }

        var details = string.Join(
            Environment.NewLine,
            failures.Take(8).Select(failure =>
                string.IsNullOrWhiteSpace(failure.Path)
                    ? $"• {failure.Message}"
                    : $"• {failure.Path}{Environment.NewLine}  {failure.Message}"));
        if (failures.Count > 8)
        {
            details += string.Format(UiText.Dialog_MoreFailures, Environment.NewLine, failures.Count - 8);
        }

        MessageBox.Show(
            Application.Current?.MainWindow,
            details,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }
}
