using System.Windows;

namespace Sims4ModSieve.Desktop;

public partial class MultiFileConfirmationWindow : Window
{
    public MultiFileConfirmationWindow(string title, string message)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
    }

    public static string ConfirmationMessage(string action, int count, bool closeGame) =>
        (closeGame ? UiText.MultiFile_CloseGameFirst : string.Empty) +
        (count == 1 ? string.Format(UiText.MultiFile_ConfirmSelectedFile, action) : string.Format(UiText.MultiFile_ConfirmFiles, action, count));

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    public static string EmptyDirectoryConfirmationMessage(int count) => UiText.MultiFile_CloseGameFirstEmptyFolders +
        (count == 1 ? UiText.MultiFile_ConfirmRecycleEmptyFolder : string.Format(UiText.MultiFile_ConfirmRecycleEmptyFolders, count));

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
