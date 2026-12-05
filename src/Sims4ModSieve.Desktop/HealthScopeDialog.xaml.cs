using System.Windows;
using Sims4ModSieve.Desktop.ViewModels;

namespace Sims4ModSieve.Desktop;

public partial class HealthScopeDialog : Window
{
    private readonly MainWindowViewModel model;

    public HealthScopeDialog(MainWindowViewModel model)
    {
        this.model = model;
        InitializeComponent();
        DataContext = model.CreateHealthScopeDraft();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is HealthScopeDraft draft && model.ApplyHealthScope(draft)) DialogResult = true;
    }
}
