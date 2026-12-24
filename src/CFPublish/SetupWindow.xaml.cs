using System.Windows;
using CFPublish.Core;

namespace CFPublish;

public partial class SetupWindow : Window
{
    public SetupWindow() => InitializeComponent();

    private async void Install(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = RunButton.IsEnabled = false;
        InstallButton.Content = "Kuruluyor…";
        var desktop = Desktop.IsChecked == true;
        try
        {
            await Task.Run(() => Installer.CopyProgram());
            Installer.Register(desktop);
            Installer.StartInstalled();
            Close();
        }
        catch (Exception ex)
        {
            Info.Text = ex is IOException or UnauthorizedAccessException
                ? "Kurulamadı. CFPublish açıksa kapatıp yeniden dene. (" + ex.Message + ")" : ErrorText.For(ex);
            Info.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DangerInk");
            InstallButton.IsEnabled = RunButton.IsEnabled = true;
            InstallButton.Content = "Yeniden dene";
        }
    }

    private void Run(object sender, RoutedEventArgs e) { App.ShowMain(); Close(); }
}
