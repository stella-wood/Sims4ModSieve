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
        // 调用方不读 DialogResult；直接关闭，非模态打开（测试）时也不会抛异常。
        if (DataContext is HealthScopeDraft draft && model.ApplyHealthScope(draft)) Close();
    }
}
