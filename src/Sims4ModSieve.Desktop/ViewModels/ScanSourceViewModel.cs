using System.IO;
using Sims4ModSieve.Desktop.Infrastructure;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed class ScanSourceViewModel(string path, bool isEnabled = true) : ObservableObject
{
    private bool isEnabled = isEnabled;
    private bool isAvailable = true;

    public string Path { get; } = path;
    public string DisplayPath => Path;
    public bool CanRemove => true;

    public string Name => System.IO.Path.GetFileName(Path.TrimEnd(
        System.IO.Path.DirectorySeparatorChar,
        System.IO.Path.AltDirectorySeparatorChar));

    public bool IsEnabled
    {
        get => isEnabled;
        set => SetProperty(ref isEnabled, value);
    }

    public bool IsAvailable
    {
        get => isAvailable;
        internal set
        {
            if (SetProperty(ref isAvailable, value))
            {
                OnPropertyChanged(nameof(HasAvailabilityWarning));
                OnPropertyChanged(nameof(AvailabilityText));
            }
        }
    }

    public bool HasAvailabilityWarning => !IsAvailable;

    public string AvailabilityText => IsAvailable ? string.Empty : UiText.CheckResults_Unavailable;

}
