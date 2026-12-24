using System.Windows;
using System.Windows.Controls;
using CFPublish.Core;

namespace CFPublish.Views;

public partial class PublishView : UserControl
{
    private sealed record HistoryRow(string Date, string Status, string Url) { public string OpenName => $"{Date} yayınını aç"; public Visibility CanOpen => Url.Length > 0 ? Visibility.Visible : Visibility.Hidden; }

    private readonly AppState _state;
    private readonly Action _openSettings;
    private CancellationTokenSource? _cts;
    private string? _resultUrl;
    private string[] _archives = [];
    private int _refresh;
    private bool _filling;
    private string _shownSite = "";

    public PublishView(AppState state, Action openSettings)
    {
        InitializeComponent();
        (_state, _openSettings) = (state, openSettings);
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
        SiteNote.Text = current is { Blocked: { } reason } ? $"Bu Worker {reason}. Üzerine yazılmaması için CFPublish ona yayın yapmaz." : _state.SitesNote;
        SiteNote.Visibility = SiteNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PublishButton.Content = current is null ? "Yayınla" : $"Yayınla: {current.Domain ?? current.Name}";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var free = _state.BusyWith is null;
        SitePicker.IsEnabled = ReloadButton.IsEnabled = FolderButton.IsEnabled = Ignore.IsEnabled = ExcludeButton.IsEnabled = free;
        PublishButton.IsEnabled = _cts is null && _state.Settings.SiteFolder.Length > 0 && _state.CurrentSite is { CanPublish: true };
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
            if (settings.SiteFolder.Length == 0) { SummaryText.Text = "Bu site için henüz klasör seçilmedi. Seçtiğin klasör yalnızca bu site için hatırlanır."; return; }
            SummaryText.Text = "Klasör inceleniyor…";
            try
            {
                var scan = await Task.Run(() => SiteScanner.Scan(settings.SiteFolder, settings.Ignore));
                if (id != _refresh) return;
                SummaryText.Text = $"{scan.Files.Count:N0} dosya, {Format.Size(scan.TotalSize)}";
                _archives = [.. scan.RootArchives.Select(a => a.RelativePath)];
                if (_archives.Length > 0)
                    Warn($"Klasörde {string.Join(", ", scan.RootArchives.Select(a => $"{a.RelativePath} ({Format.Size(a.Size)})"))} var. Yayınlarsan bu arşivi herkes indirebilir.", true);
                else if (scan.SkippedLinks.Count > 0)
                    Warn($"Bağlantı (kısayol klasör) olduğu için atlanacak: {string.Join(", ", scan.SkippedLinks.Take(5))}", false);
            }
            catch (Exception ex) { if (id == _refresh) SummaryText.Text = ErrorText.For(ex); }
        }

        async Task HistoryAsync()
        {
            HistoryText.Text = "Yükleniyor…";
            HistoryText.Visibility = Visibility.Visible;
            History.ItemsSource = null;
            try
            {
                var list = await _state.Site().ListDeploymentsAsync(1, CancellationToken.None);
                if (id != _refresh) return;
                History.ItemsSource = list.Take(5).Select(d => new HistoryRow(Format.Date(d.CreatedOn), StatusText(d), d.Url)).ToList();
                HistoryText.Text = "Bu projede henüz yayın yok.";
                HistoryText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { if (id == _refresh) HistoryText.Text = ErrorText.For(ex); }
        }
    }

    private static string StatusText(PagesDeployment d) => d switch
    {
        { Status: "failure" } => "Başarısız",
        { Status: "canceled" } => "İptal edildi",
        { Stage: "deploy", Status: "success" } => "Tamamlandı",
        _ => "Sürüyor",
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
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"{s.ProjectName} sitesinin klasörünü seç", InitialDirectory = Directory.Exists(s.SiteFolder) ? s.SiteFolder : "" };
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
        var other = s.FolderAlsoUsedBy(s.SiteFolder) is { } name ? $" Dikkat: bu klasör \"{name}\" sitesinde de kullanılıyor." : "";
        return ConfirmWindow.Ask($"{site.Domain ?? site.Name} güncellensin mi?",
            $"\"{s.SiteFolder}\" klasörü {site.Label} üzerine yayınlanacak. Sitede olup bu klasörde olmayan dosyalar yayından kalkar.{other} Bu soru, bu klasör ve site için yalnızca ilk yayında sorulur.",
            "Yayınla", danger: other.Length > 0);
    }

    private async void Publish(object sender, RoutedEventArgs e)
    {
        var settings = _state.Settings;
        if (_cts is not null || _state.CurrentSite is not { CanPublish: true } || settings.SiteFolder.Length == 0 || !ConfirmTarget(settings)) return;
        _cts = new CancellationTokenSource();
        _refresh++;
        _state.Begin("Yayın");
        CancelButton.Visibility = ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        ResultPanel.Visibility = Visibility.Collapsed;
        Bar.Value = 0;
        ProgressText.Text = "Klasör inceleniyor";
        try
        {
            var ct = _cts.Token;
            var scan = await Task.Run(() => SiteScanner.Scan(settings.SiteFolder, settings.Ignore, ct), ct);
            if (scan.Files.Count > 0 && !scan.HasIndex && !ConfirmWindow.Ask("index.html bulunamadı",
                $"\"{settings.SiteFolder}\" klasörünün kökünde index.html yok. Yanlış klasör seçilmiş olabilir; yayınlarsan ana sayfa açılmayabilir.", "Yine de yayınla"))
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
                ? $"Site yayında. {(result.UploadedFiles == 0 ? "Yüklenecek yeni dosya yoktu." : $"{result.UploadedFiles:N0} yeni ya da değişmiş dosya yüklendi.")}"
                : "Dosyalar yüklendi. Cloudflare yayını hâlâ işliyor; birkaç dakika sonra siteni kontrol et.", url, false);
        }
        catch (OperationCanceledException) { Show("Yayın durduruldu. Canlı sitede hiçbir şey değişmedi.", null, false); }
        catch (Exception ex) { Show(ErrorText.For(ex), null, true); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _state.End("Yayın");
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
    private void OpenResult(object sender, RoutedEventArgs e) { if (_resultUrl is not null) Shell.OpenUrl(_resultUrl); }
    private void OpenUrl(object sender, RoutedEventArgs e) => Shell.OpenUrl((string)((Button)sender).Tag);
    private void OpenSettings(object sender, RoutedEventArgs e) => _openSettings();
}
