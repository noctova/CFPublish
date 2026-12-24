using System.ComponentModel;
using System.Windows;
using CFPublish.Views;

namespace CFPublish;

public partial class MainWindow : Window
{
    private readonly AppState _state;
    private readonly PublishView _publish;
    private readonly FilesView _files;
    private readonly SettingsView _settings;

    public MainWindow(AppState state)
    {
        InitializeComponent();
        _state = state;
        _publish = new PublishView(state, ShowSettings);
        _files = new FilesView(state, ShowSettings);
        _settings = new SettingsView(state);
        VersionText.Text = "Sürüm " + typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        (state.PagesReady ? NavPublish : state.FilesReady ? NavFiles : NavSettings).IsChecked = true;
    }

    public void ShowSettings() => NavSettings.IsChecked = true;

    private void Navigate(object sender, RoutedEventArgs e) =>
        Host.Content = sender == NavPublish ? _publish : sender == NavFiles ? _files : _settings;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_state.BusyWith is { } work && !ConfirmWindow.Ask("Program kapatılsın mı?", $"{work} sürüyor. Şimdi kapatırsan yarıda kalır.", "Kapat", danger: true, owner: this)) e.Cancel = true;
        base.OnClosing(e);
    }
}
