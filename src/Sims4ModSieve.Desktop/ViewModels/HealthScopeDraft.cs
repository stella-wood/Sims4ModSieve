using System.Collections.ObjectModel;
using System.IO;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.ViewModels;

internal sealed class HealthScopeSource(string kind, string? path, bool enabled) : ObservableObject
{
    private string? path = path;
    private bool enabled = enabled;
    public string Kind { get; } = kind;
    public string? OriginalPath { get; } = path;
    public string? Path
    {
        get => path;
        set
        {
            if (!SetProperty(ref path, value)) return;
            if (Kind == "Mods") IsEnabled = true;
            OnPropertiesChanged(nameof(Name), nameof(DisplayPath), nameof(AvailabilityText), nameof(HasAvailabilityWarning), nameof(CanRemove));
        }
    }
    public string DisplayPath => Path ?? "未设置";
    public bool IsEnabled { get => enabled; set => SetProperty(ref enabled, value); }
    public string Name => IsFixed ? Kind : GetFolderDisplayName(Path, Kind);
    public bool IsFixed => Kind is "Mods" or "Tray";
    public bool CanToggle => !IsFixed;
    public bool HasAvailabilityWarning => AvailabilityText.Length > 0;
    public bool CanRemove => !IsFixed && Path is not null;
    public string AvailabilityText => Path is not null && !Directory.Exists(Path) ? "不可访问" : "";

    private static string GetFolderDisplayName(string? folderPath, string fallback)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return fallback;
        var trimmed = folderPath.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        var leaf = System.IO.Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? (trimmed.Length > 0 ? trimmed : folderPath) : leaf;
    }
}

internal sealed class HealthScopeDraft : ObservableObject
{
    public ObservableCollection<HealthScopeSource> Sources { get; }
    public RelayCommand ChangePathCommand { get; }
    public RelayCommand ChangeRootCommand { get; }
    public string RootPath => Sources[0].DisplayPath;
    public bool RootWarning => Sources[0].HasAvailabilityWarning;
    public RelayCommand AddCommand { get; }
    public RelayCommand RemoveCommand { get; }

    public HealthScopeDraft(IEnumerable<HealthScopeSource> sources, IFolderPickerService picker)
    {
        Sources = new(sources);
        Sources[0].PropertyChanged += (_, _) => OnPropertiesChanged(nameof(RootPath), nameof(RootWarning));
        ChangePathCommand = new(value =>
        {
            if (value is not HealthScopeSource source) return;
            var path = picker.PickFolder("选择" + source.Kind, source.Path);
            if (path is not null)
            {
                source.Path = path;
                if (source.Kind == "Mods") source.IsEnabled = true;
            }
        });
        ChangeRootCommand = new(_ => ChangePathCommand.Execute(Sources[0]));
        AddCommand = new(_ =>
        {
            var path = picker.PickFolder("选择要检查的文件夹", Sources[0].Path);
            if (path is not null && !Sources.Any(source => StringComparer.OrdinalIgnoreCase.Equals(source.Path, path)))
                Sources.Add(new("其他文件夹", path, true));
        });
        RemoveCommand = new(value =>
        {
            if (value is not HealthScopeSource { CanRemove: true } source) return;
            if (source.Kind == "其他文件夹") Sources.Remove(source);
            else { source.Path = null; source.IsEnabled = false; }
        });
    }
}
