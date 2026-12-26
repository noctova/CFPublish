using System.ComponentModel;
using System.Windows;
using CFPublish.Views;
using static CFPublish.Core.Lang;

namespace CFPublish;

public partial class MainWindow : Window
{
    private readonly AppState _state;
    private readonly PublishView _publish;
    private readonly FilesView _files;
    private readonly BrowserView _browser;
    private readonly SettingsView _settings;

    public MainWindow(AppState state)
    {
        InitializeComponent();
        _state = state;
        _publish = new PublishView(state, ShowSettings, Browse);
        _files = new FilesView(state, ShowSettings);
        _browser = new BrowserView(state);
        _publish.Published += _browser.Reload;
        _settings = new SettingsView(state);
        VersionText.Text = T("Sürüm ", "Version ") + typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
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

    /// <summary>Dil değişince pencereyi yeni dille, aynı yerde ve Ayarlar ekranında yeniden açar.</summary>
    internal void Reopen()
    {
        _state.Retire();
        var next = new MainWindow(AppState.Create());
        if (WindowState == WindowState.Normal) (next.Left, next.Top, next.Width, next.Height) = (Left, Top, Width, Height);
        next.WindowState = WindowState;
        next._settings.TakeOver(_settings);
        next.ShowSettings();
        Application.Current.MainWindow = next;
        next.Show();
        Close();
    }

    /// <summary>Süren iş; Gezgin'e kopyalama da sayılır.</summary>
    internal static string? WorkOf(AppState state) => state.BusyWith ?? (ShellDrag.Running > 0 ? T("Windows Gezgini'ne kopyalama", "Copying to File Explorer") : null);

    public void ShowSettings() => NavSettings.IsChecked = true;

    private void Navigate(object sender, RoutedEventArgs e) =>
        Host.Content = sender == NavPublish ? _publish : sender == NavFiles ? _files : sender == NavBrowser ? _browser : _settings;

    private void Browse(string url)
    {
        _browser.Open(url);
        NavBrowser.IsChecked = true;
    }

    protected override void OnClosed(EventArgs e) { _browser.Release(); base.OnClosed(e); }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (WorkOf(_state) is { } work && !ConfirmWindow.Ask(T("Program kapatılsın mı?", "Close the program?"), T($"{work} sürüyor. Şimdi kapatırsan yarıda kalır.", $"{work} is in progress. If you close now, it will be left unfinished."), T("Kapat", "Close"), danger: true, owner: this)) e.Cancel = true;
        base.OnClosing(e);
    }
}
