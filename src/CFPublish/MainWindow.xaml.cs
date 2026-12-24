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
        FitToScreen();
        Loaded += async (_, _) => await state.LoadCatalogAsync();
        (state.PagesReady ? NavPublish : state.FilesReady ? NavFiles : NavSettings).IsChecked = true;
    }

    /// <summary>1920x1080 piksel açılır; ekranın görev çubuğu dışındaki alanı daha küçükse ona sığar.</summary>
    private void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, area.Width), Math.Min(MinHeight, area.Height));
        Width = Math.Min(Math.Max(1920 / scale, MinWidth), area.Width);
        Height = Math.Min(Math.Max(1080 / scale, MinHeight), area.Height);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
    }

    public void ShowSettings() => NavSettings.IsChecked = true;

    private void Navigate(object sender, RoutedEventArgs e) =>
        Host.Content = sender == NavPublish ? _publish : sender == NavFiles ? _files : _settings;

    protected override void OnClosing(CancelEventArgs e)
    {
        if ((_state.BusyWith ?? (ShellDrag.Running > 0 ? "Windows Gezgini'ne kopyalama" : null)) is { } work && !ConfirmWindow.Ask("Program kapatılsın mı?", $"{work} sürüyor. Şimdi kapatırsan yarıda kalır.", "Kapat", danger: true, owner: this)) e.Cancel = true;
        base.OnClosing(e);
    }
}
