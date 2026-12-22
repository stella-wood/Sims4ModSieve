using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Sims4ModSieve.Desktop.Infrastructure;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed class ManagedFileRow : ObservableObject
{
    private bool isLoading;
    public bool IsLoading { get => isLoading; internal set => SetProperty(ref isLoading, value); }
    private bool isSelected;
    public required string Id { get; init; }
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public required string SizeText { get; init; }
    public required string TimeText { get; init; }
    public string TimeTooltip { get; init; } = string.Empty;
    public bool IsExternalDisabled { get; init; }
    public bool CanRestore { get; init; }
    public bool CanRemove { get; init; }
    public bool CanDelete { get; init; }
    public string RestoreText { get; init; } = UiText.Settings_Restore;
    public string RemoveText { get; init; } = UiText.Settings_StopIgnoring;
    public AsyncRelayCommand? RestoreCommand { get; init; }
    public AsyncRelayCommand? RemoveCommand { get; init; }
    public AsyncRelayCommand? DeleteCommand { get; init; }
    public bool IsSelected { get => isSelected; set => SetProperty(ref isSelected, value); }
}

public sealed class FileManagementSectionViewModel : ObservableObject
{
    private int feedbackVersion;
    private string feedback = "";
    private bool isError;
    private bool fading;
    private CancellationTokenSource? loading;
    private string feedbackTooltip = "";
    public string FeedbackTooltip { get => feedbackTooltip; private set => SetProperty(ref feedbackTooltip, value); }
    public string Feedback { get => feedback; private set => SetProperty(ref feedback, value); }
    public bool IsError { get => isError; private set => SetProperty(ref isError, value); }
    public bool Fading { get => fading; private set => SetProperty(ref fading, value); }

    internal void ClearFeedback()
    {
        feedbackVersion++;
        FeedbackTooltip = Feedback = "";
        Fading = IsError = false;
    }

    internal void Error(string message)
    {
        ClearFeedback();
        IsError = true;
        FeedbackTooltip = message;
        Feedback = message.ReplaceLineEndings(" ");
    }

    internal void Report(string action, int completed, int failed, string detail = "", bool nameTaken = false)
    {
        var result = string.Format(UiText.Settings_FilesActionDone, action, completed);
        if (failed > 0 || detail.Length > 0 || IsError)
        {
            var previous = Feedback;
            if (completed == 0)
                result = nameTaken ? UiText.Settings_EnableNameTaken :
                    failed > 1 ? string.Format(UiText.Settings_FilesActionFailed, failed, action) : string.Format(UiText.Settings_FileActionFailed, action);
            else if (failed > 0)
                result += string.Format(UiText.Settings_FailedCountSuffix, failed);
            else
                result += UiText.Settings_RecordNotUpdatedSuffix;
            Error(result);
            FeedbackTooltip = string.Join("\n", new[] { result, detail, previous }.Where(text => text.Length > 0).Distinct());
            return;
        }
        ClearFeedback();
        FeedbackTooltip = Feedback = result;
        _ = FadeAsync(feedbackVersion);
    }

    private async Task FadeAsync(int version)
    {
        await Task.Delay(2000);
        if (version != feedbackVersion) return;
        Fading = true;
        await Task.Delay(250);
        if (version == feedbackVersion) ClearFeedback();
    }

    internal void BeginLoading(IReadOnlyList<string>? ids = null)
    {
        ClearFeedback();
        loading = new();
        _ = ShowRowsAsync(ids?.ToHashSet(StringComparer.OrdinalIgnoreCase), loading.Token);
    }

    private async Task ShowRowsAsync(HashSet<string>? ids, CancellationToken token)
    {
        try { await Task.Delay(150, token); }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested) return;
        foreach (var row in Files) row.IsLoading = ids is null || ids.Contains(row.Id);
    }

    internal void EndLoading()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        foreach (var row in Files) row.IsLoading = false;
    }

    private bool isMultiSelect;
    public required string Title { get; init; }
    public required string TimeHeader { get; init; }
    public string EmptyText { get; init; } = UiText.Settings_NoFiles;
    public bool HasFolder { get; init; }
    public bool HasAdd { get; init; }
    public bool IsIgnored { get; init; }
    public bool IsDisabled { get; init; }
    public bool HasRestore => !IsIgnored;
    public bool HasDelete => IsDisabled || IsIgnored;
    public string BulkActionText => IsDisabled ? UiText.Settings_EnableSelected : IsIgnored ? UiText.Settings_StopIgnoring : UiText.Settings_RestoreSelected;
    public ObservableCollection<ManagedFileRow> Files { get; } = [];
    public bool HasFiles => Files.Count > 0;
    public bool HasMultiSelect => HasFiles;
    public bool IsEmpty => !HasFiles;
    public bool HasSelection => Files.Any(row => row.IsSelected);
    public string SelectionText => string.Format(UiText.Settings_SelectedCount, Files.Count(row => row.IsSelected));
    public string MultiSelectText => IsMultiSelect ? UiText.Settings_ExitMultiSelect : UiText.Settings_MultiSelect;
    public bool IsMultiSelect
    {
        get => isMultiSelect;
        private set
        {
            if (!SetProperty(ref isMultiSelect, value)) return;
            if (!value) foreach (var row in Files) row.IsSelected = false;
            OnPropertyChanged(nameof(MultiSelectText));
        }
    }
    public RelayCommand ToggleMultiSelectCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand? OpenFolderCommand { get; init; }
    public ICommand? AddCommand { get; init; }
    public AsyncRelayCommand? BulkRestoreCommand { get; set; }
    public AsyncRelayCommand? BulkDeleteCommand { get; set; }
    public AsyncRelayCommand? BulkRemoveCommand { get; set; }

    public FileManagementSectionViewModel(Func<bool> canEdit)
    {
        ToggleMultiSelectCommand = new(_ => { if (canEdit()) IsMultiSelect = !IsMultiSelect; }, _ => canEdit() && HasMultiSelect);
        SelectAllCommand = new(_ => SetSelection(true), _ => canEdit());
        ClearSelectionCommand = new(_ => SetSelection(false), _ => canEdit());

        void SetSelection(bool selected)
        {
            if (!canEdit()) return;
            foreach (var row in Files) row.IsSelected = selected;
        }
    }

    public void Replace(IEnumerable<ManagedFileRow> rows)
    {
        var selected = Files.Where(row => row.IsSelected).Select(row => row.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Files)
        {
            row.PropertyChanged -= OnRowPropertyChanged;
            row.IsLoading = false;
        }
        Files.Clear();
        foreach (var row in rows)
        {
            row.IsSelected = selected.Contains(row.Id);
            row.PropertyChanged += OnRowPropertyChanged;
            Files.Add(row);
        }
        if (!HasFiles) IsMultiSelect = false;
        ToggleMultiSelectCommand.RaiseCanExecuteChanged();
        OnPropertiesChanged(nameof(HasFiles), nameof(HasMultiSelect), nameof(IsEmpty));
        NotifySelectionChanged();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ManagedFileRow.IsSelected)) NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        OnPropertiesChanged(nameof(HasSelection), nameof(SelectionText));
        BulkRestoreCommand?.RaiseCanExecuteChanged();
        BulkDeleteCommand?.RaiseCanExecuteChanged();
        BulkRemoveCommand?.RaiseCanExecuteChanged();
    }
}
