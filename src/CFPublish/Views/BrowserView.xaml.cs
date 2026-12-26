using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CFPublish.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static CFPublish.Core.Lang;

namespace CFPublish.Views;

/// <summary>
/// Yayındaki siteyi programın içinde gösterir. Windows'un WebView2 bileşenini kullanır. Önbellek kapalıdır, böylece
/// yeni yayın hemen görünür; gizli modda çalışır, çerez ve geçmiş saklamaz.
/// </summary>
public partial class BrowserView : UserControl
{
    private readonly AppState _state;
    private WebView2? _web;
    private Task? _start;
    private string? _url;
    private string? _shownSite;
    private bool _filling, _released;

    public BrowserView(AppState state)
    {
        InitializeComponent();
        _state = state;
        state.CatalogChanged += FillPicker;
        state.Changed += OnSiteChanged;
        state.BusyChanged += FillPicker;
        FillPicker();
        Loaded += (_, _) => ShowSelected();
    }

    /// <summary>Verilen adresi açar; aynı adres açıksa sunucudan yeniden ister.</summary>
    internal async void Open(string url)
    {
        if (WebAddress.Parse(url) is not { } target) { Tell(T("Adres açılamadı", "Couldn't open the address"), T("Bir site adresi yaz, örneğin ornek.com.", "Type a site address, for example example.com."), false, false); return; }
        _url = target;
        _shownSite = SiteKey;
        Address.Text = target;
        try
        {
            await (_start ??= StartAsync());
            if (_released || _web?.CoreWebView2 is not { } core) return;
            Notice.Visibility = Visibility.Collapsed;
            Page.Visibility = Visibility.Visible;
            core.Navigate(_url);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Shut();
            Tell(T("Program içi tarayıcı için WebView2 gerekiyor", "The built-in browser needs WebView2"),
                T("Windows 11'de hazır gelir, bu bilgisayarda bulunamadı. Siteni varsayılan tarayıcında açabilir ya da Microsoft'un ücretsiz WebView2 Runtime bileşenini kurup yeniden deneyebilirsin.", "It comes with Windows 11, but wasn't found on this computer. You can open your site in your default browser, or install Microsoft's free WebView2 Runtime and try again."), true, true);
        }
        catch (Exception ex) when (!_released) { Shut(); Tell(T("Tarayıcı başlatılamadı", "The browser couldn't start"), ErrorText.For(ex), true, false); }
        catch (Exception) { }
    }

    /// <summary>Yeni yayın çıkınca, o site açıksa sayfayı tazeler.</summary>
    internal void Reload(string url)
    {
        if (_web?.CoreWebView2 is { } core && Uri.TryCreate(url, UriKind.Absolute, out var site) && Uri.TryCreate(core.Source, UriKind.Absolute, out var shown) && site.Host == shown.Host) core.Reload();
    }

    internal void Release() { _released = true; Shut(); }

    private void Shut()
    {
        var web = _web;
        (_web, _start) = (null, null);
        Page.Child = null;
        web?.Dispose();
        Busy(false);
    }

    private async Task StartAsync()
    {
        var web = _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.White };
        System.Windows.Automation.AutomationProperties.SetName(web, T("Site görünümü", "Site view"));
        Page.Child = web;
        Page.Visibility = Visibility.Visible;
        var environment = await CoreWebView2Environment.CreateAsync(null, AppState.BrowserDirectory);
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        await web.EnsureCoreWebView2Async(environment, options);
        if (web != _web) return;
        var core = web.CoreWebView2;
        // Açılan sayfanın programa erişmesi için hiçbir yol bırakılmaz.
        (core.Settings.AreHostObjectsAllowed, core.Settings.IsWebMessageEnabled) = (false, false);
        await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", """{"cacheDisabled":true}""");
        await core.CallDevToolsProtocolMethodAsync("Network.setBypassServiceWorker", """{"bypass":true}""");
        core.NavigationStarting += (_, _) => Busy(true);
        core.NavigationCompleted += (_, _) => Busy(false);
        core.SourceChanged += (_, _) => { _url = core.Source; if (!Address.IsKeyboardFocused) Address.Text = core.Source; };
        core.HistoryChanged += (_, _) => (BackButton.IsEnabled, ForwardButton.IsEnabled) = (core.CanGoBack, core.CanGoForward);
        // Yeni pencere isteyen bağlantılar aynı görünümde açılır.
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (WebAddress.Parse(e.Uri) is { } next) core.Navigate(next); };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) Dispatcher.BeginInvoke(() => { if (web == _web) core.Reload(); });
            else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                Dispatcher.BeginInvoke(() => { if (web != _web) return; Shut(); Tell(T("Tarayıcı beklenmedik şekilde kapandı", "The browser closed unexpectedly"), T("Yeniden deneyebilirsin.", "You can try again."), true, false); });
        };
    }

    private void Tell(string title, string text, bool buttons, bool runtime)
    {
        (NoticeTitle.Text, NoticeText.Text) = (title, text);
        NoticeButtons.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        RuntimeButton.Visibility = runtime ? Visibility.Visible : Visibility.Collapsed;
        Page.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Visible;
    }

    private void Busy(bool on) => (Loading.IsIndeterminate, Loading.Opacity) = (on, on ? 1 : 0);

    private string SiteKey => _state.Settings.SiteKind + "/" + _state.Settings.ProjectName;

    /// <summary>Ekran açılınca ya da seçili site değişince o sitenin adresini açar.</summary>
    private void ShowSelected()
    {
        if (_shownSite == SiteKey) return;
        if (_state.CurrentSite is not { } site) Tell(T("Henüz site seçilmedi", "No site chosen yet"), T("Yukarıdan bir site seç ya da bir adres yaz.", "Choose a site above or type an address."), false, false);
        else if (site.Url is { } url) Open(url);
        else if (_state.Sites.Contains(site)) Tell(T("Bu sitenin adresi bilinmiyor", "This site's address isn't known"), T("Cloudflare'de siteye bağlı bir alan adı ya da açık bir workers.dev adresi bulunamadı. Adresi biliyorsan yukarıya yaz.", "No domain or active workers.dev address was found for this site in Cloudflare. If you know the address, type it above."), false, false);
    }

    private void OnSiteChanged() { FillPicker(); if (IsLoaded) ShowSelected(); }

    private void FillPicker()
    {
        _filling = true;
        Picker.ItemsSource = _state.SiteChoices;
        Picker.SelectedItem = _state.CurrentSite;
        _filling = false;
        Picker.IsEnabled = _state.BusyWith is null;
        if (IsLoaded) ShowSelected();
    }

    private void PickSite(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && Picker.SelectedItem is SiteTarget site) _state.SelectSite(site);
    }

    private void AddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _url is not null) Address.Text = _url;
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Open(Address.Text);
        _web?.Focus();
    }

    private void AddressFocus(object sender, KeyboardFocusChangedEventArgs e) => Dispatcher.BeginInvoke(Address.SelectAll);

    private void OnKey(object sender, KeyEventArgs e)
    {
        var alt = Keyboard.Modifiers == ModifierKeys.Alt;
        if (e.Key == Key.F5) Refresh(sender, e);
        else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) Address.Focus();
        else if (alt && e.SystemKey == Key.Left) Back(sender, e);
        else if (alt && e.SystemKey == Key.Right) Forward(sender, e);
        else return;
        e.Handled = true;
    }

    private void Back(object sender, RoutedEventArgs e) { if (_web?.CoreWebView2 is { CanGoBack: true } core) core.GoBack(); }
    private void Forward(object sender, RoutedEventArgs e) { if (_web?.CoreWebView2 is { CanGoForward: true } core) core.GoForward(); }
    private void Refresh(object sender, RoutedEventArgs e)
    {
        if (_web?.CoreWebView2 is { } core && Page.Visibility == Visibility.Visible) core.Reload();
        else if (_url is not null) Open(_url);
    }
    private void OpenOutside(object sender, RoutedEventArgs e) { if (_url is not null) Shell.OpenUrl(_url); }
    private void GetRuntime(object sender, RoutedEventArgs e) => Shell.OpenUrl("https://developer.microsoft.com/microsoft-edge/webview2/");
}
