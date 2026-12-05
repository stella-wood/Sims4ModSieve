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
            OnPropertiesChanged(nameof(DisplayPath), nameof(AvailabilityText));
        }
    }
    public string DisplayPath => Path ?? "未设置";
    public bool IsEnabled { get => enabled; set => SetProperty(ref enabled, value); }
    public bool CanRemove => Kind == "其他文件夹";
    public string AvailabilityText => Path is not null && !Directory.Exists(Path) ? "不可访问" : "";
}

internal sealed class HealthScopeDraft
{
    public ObservableCollection<HealthScopeSource> Sources { get; }
    public RelayCommand ChangePathCommand { get; }
    public RelayCommand AddCommand { get; }
    public RelayCommand RemoveCommand { get; }

    public HealthScopeDraft(IEnumerable<HealthScopeSource> sources, IFolderPickerService picker)
    {
        Sources = new(sources);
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
        AddCommand = new(_ =>
        {
            var path = picker.PickFolder("选择要检查的文件夹", Sources[0].Path);
            if (path is not null && !Sources.Any(source => StringComparer.OrdinalIgnoreCase.Equals(source.Path, path)))
                Sources.Add(new("其他文件夹", path, true));
        });
        RemoveCommand = new(value => { if (value is HealthScopeSource { CanRemove: true } source) Sources.Remove(source); });
    }
}
