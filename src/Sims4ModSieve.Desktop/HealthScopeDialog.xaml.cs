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

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!IsEnabled) e.Cancel = true;
    }

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        // 调用方不读 DialogResult；直接关闭，非模态打开（测试）时也不会抛异常。
        if (!IsEnabled || DataContext is not HealthScopeDraft draft) return;
        IsEnabled = false;
        bool saved;
        try { saved = await model.ApplyHealthScopeAsync(draft); }
        finally { IsEnabled = true; }
        if (saved) Close();
    }
}
