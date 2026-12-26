using System.Windows;
using System.Windows.Controls;
using CFPublish.Core;
using static CFPublish.Core.Lang;

namespace CFPublish.Views;

public partial class PublishView : UserControl
{
    private sealed record HistoryRow(string Date, string Status, string Url) { public string OpenName => T($"{Date} yayınını aç", $"Open the deployment from {Date}"); public Visibility CanOpen => Url.Length > 0 ? Visibility.Visible : Visibility.Hidden; }

    private readonly AppState _state;
    private readonly Action _openSettings;
    private readonly Action<string> _browse;
    /// <summary>Yayın bitince, yayınlanan sitenin adresiyle çağrılır.</summary>
    internal event Action<string>? Published;
    private CancellationTokenSource? _cts;
    private string? _resultUrl;
    private string[] _archives = [];
    private int _refresh;
    private bool _filling;
    private string _shownSite = "";

    public PublishView(AppState state, Action openSettings, Action<string> browse)
    {
        InitializeComponent();
        (_state, _openSettings, _browse) = (state, openSettings, browse);
        state.Changed += Refresh;
        state.CatalogChanged += FillSites;
        state.BusyChanged += UpdateButtons;
        Loaded += (_, _) => Refresh();
    }

    private void FillSites()
    {
        _filling = true;
        var current = _state.CurrentSite;
        SitePicker.ItemsSource = _state.SiteChoices;
        SitePicker.SelectedItem = current;
        _filling = false;
        SiteNote.Text = current is { Blocked: { } reason } ? T($"Bu Worker {reason}. Üzerine yazılmaması için CFPublish ona yayın yapmaz.", $"This Worker {reason}. CFPublish won't publish to it, so that nothing is overwritten.") : _state.SitesNote;
        SiteNote.Visibility = SiteNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PublishButton.Content = current is null ? T("Yayınla", "Publish") : T($"Yayınla: {current.Domain ?? current.Name}", $"Publish: {current.Domain ?? current.Name}");
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var free = _state.BusyWith is null;
        SitePicker.IsEnabled = ReloadButton.IsEnabled = FolderButton.IsEnabled = Ignore.IsEnabled = ExcludeButton.IsEnabled = free;
        PublishButton.IsEnabled = _cts is null && _state.Settings.SiteFolder.Length > 0 && _state.CurrentSite is { CanPublish: true };
        ViewButton.Visibility = _state.CurrentSite?.Url is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Refresh() => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_cts is not null) return;
        var id = ++_refresh;
        var settings = _state.Settings;
        Ready.Visibility = _state.HasAccount ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = _state.HasAccount ? Visibility.Collapsed : Visibility.Visible;
        var chosen = _state.PagesReady;
        Details.Visibility = HistoryTitle.Visibility = HistoryText.Visibility = History.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
        if (_shownSite != settings.SiteKind + settings.ProjectName) { _shownSite = settings.SiteKind + settings.ProjectName; ResultPanel.Visibility = Visibility.Collapsed; }
        FillSites();
        if (!chosen) return;
        FolderText.Text = settings.SiteFolder;
        Ignore.Text = string.Join(Environment.NewLine, settings.Ignore);
        await Task.WhenAll(ScanAsync(), HistoryAsync());

        async Task ScanAsync()
        {
            Warning.Visibility = Visibility.Collapsed;
            if (settings.SiteFolder.Length == 0) { SummaryText.Text = T("Bu site için henüz klasör seçilmedi. Seçtiğin klasör yalnızca bu site için hatırlanır.", "No folder chosen for this site yet. The folder you choose is remembered only for this site."); return; }
            SummaryText.Text = T("Klasör inceleniyor…", "Checking the folder…");
            try
            {
                var scan = await Task.Run(() => SiteScanner.Scan(settings.SiteFolder, settings.Ignore));
                if (id != _refresh) return;
                SummaryText.Text = $"{FileCount(scan.Files.Count)}, {Format.Size(scan.TotalSize)}";
                _archives = [.. scan.RootArchives.Select(a => a.RelativePath)];
                if (_archives.Length > 0)
                    Warn(T($"Klasörde {string.Join(", ", scan.RootArchives.Select(a => $"{a.RelativePath} ({Format.Size(a.Size)})"))} var. Yayınlarsan bu arşivi herkes indirebilir.", $"The folder contains {string.Join(", ", scan.RootArchives.Select(a => $"{a.RelativePath} ({Format.Size(a.Size)})"))}. If you publish, anyone can download it."), true);
                else if (scan.SkippedLinks.Count > 0)
                    Warn(T($"Bağlantı (kısayol klasör) olduğu için atlanacak: {string.Join(", ", scan.SkippedLinks.Take(5))}", $"Will be skipped because it is a link (shortcut folder): {string.Join(", ", scan.SkippedLinks.Take(5))}"), false);
            }
            catch (Exception ex) { if (id == _refresh) SummaryText.Text = ErrorText.For(ex); }
        }

        async Task HistoryAsync()
        {
            HistoryText.Text = T("Yükleniyor…", "Loading…");
            HistoryText.Visibility = Visibility.Visible;
            History.ItemsSource = null;
            try
            {
                var list = await _state.Site().ListDeploymentsAsync(1, CancellationToken.None);
                if (id != _refresh) return;
                History.ItemsSource = list.Take(5).Select(d => new HistoryRow(Format.Date(d.CreatedOn), StatusText(d), d.Url)).ToList();
                HistoryText.Text = T("Bu projede henüz yayın yok.", "This project has no deployments yet.");
                HistoryText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { if (id == _refresh) HistoryText.Text = ErrorText.For(ex); }
        }
    }

    private static string StatusText(PagesDeployment d) => d switch
    {
        { Status: "failure" } => T("Başarısız", "Failed"),
        { Status: "canceled" } => T("İptal edildi", "Cancelled"),
        { Stage: "deploy", Status: "success" } => T("Tamamlandı", "Done"),
        _ => T("Sürüyor", "In progress"),
    };

    private void Warn(string text, bool canExclude)
    {
        WarningText.Text = text;
        ExcludeButton.Visibility = canExclude ? Visibility.Visible : Visibility.Collapsed;
        Warning.Visibility = Visibility.Visible;
    }

    private void Exclude(object sender, RoutedEventArgs e)
    {
        var s = _state.Settings;
        // "./" değil "/": yalnızca kökteki dosyayı hedefler, alt klasörlerdeki aynı adlı indirmeler yayında kalır.
        s.Ignore.AddRange(_archives.Select(a => "/" + a).Except(s.Ignore));
        _state.Save(s);
    }

    private void PickSite(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && SitePicker.SelectedItem is SiteTarget site) _state.SelectSite(site);
    }

    private async void Reload(object sender, RoutedEventArgs e) => await _state.LoadCatalogAsync();

    private void PickFolder(object sender, RoutedEventArgs e)
    {
        var s = _state.Settings;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = T($"{s.ProjectName} sitesinin klasörünü seç", $"Choose the folder for the site {s.ProjectName}"), InitialDirectory = Directory.Exists(s.SiteFolder) ? s.SiteFolder : "" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        s.SiteFolder = dialog.FolderName;
        _state.Save(s);
    }

    private void SaveIgnore(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        List<string> lines = [.. Ignore.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        if (_state.BusyWith is not null || lines.SequenceEqual(_state.Settings.Ignore)) return;
        _state.Settings.Ignore = lines;
        _state.Save(_state.Settings);
    }

    /// <summary>Bir klasör bir siteye ilk kez yayınlanırken hedefi açıkça onaylatır; sonrasında tek düğme yeterlidir.</summary>
    private bool ConfirmTarget(AppSettings s)
    {
        if (string.Equals(s.PublishedFolder, s.SiteFolder, StringComparison.OrdinalIgnoreCase)) return true;
        var site = _state.CurrentSite!;
        var other = s.FolderAlsoUsedBy(s.SiteFolder) is { } name ? T($" Dikkat: bu klasör \"{name}\" sitesinde de kullanılıyor.", $" Note: this folder is also used by the site \"{name}\".") : "";
        return ConfirmWindow.Ask(T($"{site.Domain ?? site.Name} güncellensin mi?", $"Update {site.Domain ?? site.Name}?"),
            T($"\"{s.SiteFolder}\" klasörü {site.Label} üzerine yayınlanacak. Sitede olup bu klasörde olmayan dosyalar yayından kalkar.{other} Bu soru, bu klasör ve site için yalnızca ilk yayında sorulur.", $"The folder \"{s.SiteFolder}\" will be published to {site.Label}. Files that are on the site but not in this folder will be taken offline.{other} You are asked this only the first time this folder is published to this site."),
            T("Yayınla", "Publish"), danger: other.Length > 0);
    }

    private async void Publish(object sender, RoutedEventArgs e)
    {
        var settings = _state.Settings;
        if (_cts is not null || _state.CurrentSite is not { CanPublish: true } || settings.SiteFolder.Length == 0 || !ConfirmTarget(settings)) return;
        _cts = new CancellationTokenSource();
        _refresh++;
        _state.Begin(T("Yayın", "Publishing"));
        CancelButton.Visibility = ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        ResultPanel.Visibility = Visibility.Collapsed;
        Bar.Value = 0;
        ProgressText.Text = T("Klasör inceleniyor", "Checking the folder");
        try
        {
            var ct = _cts.Token;
            var scan = await Task.Run(() => SiteScanner.Scan(settings.SiteFolder, settings.Ignore, ct), ct);
            if (scan.Files.Count > 0 && !scan.HasIndex && !ConfirmWindow.Ask(T("index.html bulunamadı", "index.html not found"),
                T($"\"{settings.SiteFolder}\" klasörünün kökünde index.html yok. Yanlış klasör seçilmiş olabilir; yayınlarsan ana sayfa açılmayabilir.", $"There is no index.html at the top level of \"{settings.SiteFolder}\". You may have chosen the wrong folder; if you publish, the home page may not open."), T("Yine de yayınla", "Publish anyway")))
                throw new OperationCanceledException();
            var progress = new Progress<PublishProgress>(p =>
            {
                if (_cts is null) return;
                Bar.Value = p.Fraction;
                ProgressText.Text = p.Message;
                if (p.Stage >= PublishStage.Deploying) CancelButton.IsEnabled = false;
            });
            var site = _state.Site();
            var result = await Task.Run(() => site.PublishAsync(scan, progress, ct), ct);
            // Kayıt yalnızca "Dosyalar > Pages" görünümü içindir; yazılamaması başarılı yayını hataya çevirmez.
            try { _state.Records.Save(new(result.Id, settings.AccountId, settings.ProjectName, DateTimeOffset.Now, result.RecordUrl ?? result.Url, [.. scan.Files.Select(f => new PublishedFile(f.RelativePath, f.Size))])); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            settings.PublishedFolder = settings.SiteFolder;
            try { _state.Store.Save(settings); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var url = result.Url.Length > 0 ? result.Url : null;
            Show(result.Finished
                ? T($"Site yayında. {(result.UploadedFiles == 0 ? "Yüklenecek yeni dosya yoktu." : $"{N(result.UploadedFiles)} yeni ya da değişmiş dosya yüklendi.")}", $"The site is live. {(result.UploadedFiles == 0 ? "There were no new files to upload." : $"{N(result.UploadedFiles)} new or changed {(result.UploadedFiles == 1 ? "file" : "files")} uploaded.")}")
                : T("Dosyalar yüklendi. Cloudflare yayını hâlâ işliyor; birkaç dakika sonra siteni kontrol et.", "The files were uploaded. Cloudflare is still processing the deployment; check your site in a few minutes."), url, false);
            if (url is not null) Published?.Invoke(url);
        }
        catch (OperationCanceledException) { Show(T("Yayın durduruldu. Canlı sitede hiçbir şey değişmedi.", "Publishing was stopped. Nothing changed on the live site."), null, false); }
        catch (Exception ex) { Show(ErrorText.For(ex), null, true); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _state.End(T("Yayın", "Publishing"));
            UpdateButtons();
            CancelButton.Visibility = ProgressPanel.Visibility = Visibility.Collapsed;
        }
        await RefreshAsync();
    }

    private void Show(string text, string? url, bool error)
    {
        ResultText.Text = text;
        ResultText.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerInk" : "Ink");
        _resultUrl = url;
        ResultLink.Content = url;
        ResultLink.Visibility = url is null ? Visibility.Collapsed : Visibility.Visible;
        ResultPanel.Visibility = Visibility.Visible;
    }

    private void Cancel(object sender, RoutedEventArgs e) { CancelButton.IsEnabled = false; _cts?.Cancel(); }
    private void OpenResult(object sender, RoutedEventArgs e) { if (_resultUrl is not null) _browse(_resultUrl); }
    private void OpenUrl(object sender, RoutedEventArgs e) => _browse((string)((Button)sender).Tag);
    private void ViewSite(object sender, RoutedEventArgs e) { if (_state.CurrentSite?.Url is { } url) _browse(url); }
    private void OpenSettings(object sender, RoutedEventArgs e) => _openSettings();
}
