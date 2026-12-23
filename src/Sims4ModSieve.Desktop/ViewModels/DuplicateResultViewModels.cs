using System.ComponentModel;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Desktop.Infrastructure;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed class DuplicateFileViewModel(DuplicateFile file, bool isSuggestedKeep) : ObservableObject
{
    private bool isSelected;

    public string Path { get; } = file.Path;

    public string FileName { get; } = System.IO.Path.GetFileName(file.Path);

    public long Size { get; } = file.Size;

    public DateTime LastWriteTimeUtc { get; } = file.LastWriteTimeUtc;

    public FileIdentity? Identity { get; } = file.Identity;

    public bool IsSuggestedKeep { get; } = isSuggestedKeep;

    public bool IsSelected
    {
        get => isSelected;
        set => SetProperty(ref isSelected, value);
    }
}

public sealed class DuplicateGroupViewModel : ObservableObject
{
    private readonly HashSet<string> suggestedDeletePaths;
    private bool isExpanded;

    public DuplicateGroupViewModel(DuplicateGroup group, int index)
    {
        Model = group;
        Index = index;
        suggestedDeletePaths = group.SuggestedDeletePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Files = group.Files
            .OrderByDescending(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, group.SuggestedKeepPath))
            .Select(file => new DuplicateFileViewModel(
                file,
                StringComparer.OrdinalIgnoreCase.Equals(file.Path, group.SuggestedKeepPath)))
            .ToArray();
        isExpanded = index == 1;

        foreach (var file in Files)
        {
            file.PropertyChanged += OnFilePropertyChanged;
        }
    }

    public DuplicateGroup Model { get; }

    public int Index { get; }

    public IReadOnlyList<DuplicateFileViewModel> Files { get; }

    public bool IsExpanded
    {
        get => isExpanded;
        set => SetProperty(ref isExpanded, value);
    }

    public bool IsSuggestionSelected
    {
        get => Files.All(file => file.IsSelected)
            || Files.All(file => file.IsSelected == suggestedDeletePaths.Contains(file.Path));
        set
        {
            if (value)
            {
                ApplySuggestion();
            }
            else
            {
                ClearSelection();
            }

            OnPropertyChanged();
        }
    }

    public string GroupLabel => string.Format(UiText.Duplicate_GroupLabel, Index);

    public string Title => System.IO.Path.GetFileName(Model.SuggestedKeepPath);

    public string CopyCountText => string.Format(UiText.Duplicate_CopyCount, Files.Count);

    public string Detail => string.Format(UiText.Duplicate_GroupSize, FormatBytes(Model.FileSize), FormatBytes(Model.ReclaimableBytes));

    public string SectionTitle => Model.Section switch
    {
        DuplicateSection.FocusCrossScope => UiText.Duplicate_SectionFocusCrossScope,
        DuplicateSection.FocusInternal => UiText.Duplicate_SectionFocusInternal,
        DuplicateSection.ReferenceInternal => UiText.Duplicate_SectionReferenceInternal,
        _ => UiText.Duplicate_SectionOrdinary,
    };

    public bool HasSectionLabel => Model.Section is DuplicateSection.FocusInternal or DuplicateSection.ReferenceInternal;

    public int SelectedCount => Files.Count(file => file.IsSelected);

    public long SelectedBytes => Files.Where(file => file.IsSelected).Sum(file => file.Size);

    public void ApplySuggestion()
    {
        foreach (var file in Files)
        {
            file.IsSelected = suggestedDeletePaths.Contains(file.Path);
        }
    }

    public void ClearSelection()
    {
        foreach (var file in Files)
        {
            file.IsSelected = false;
        }
    }

    private void OnFilePropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(DuplicateFileViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(SelectedBytes));
            OnPropertyChanged(nameof(IsSuggestionSelected));
        }
    }

    internal static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes:N0} B" : $"{size:0.##} {units[unit]}";
    }
}
