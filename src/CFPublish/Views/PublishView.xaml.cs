using System.Windows;
using System.Windows.Controls;
using CFPublish.Core;

namespace CFPublish.Views;

public partial class PublishView : UserControl
{
    private sealed record HistoryRow(string Date, string Status, string Url) { public string OpenName => $"{Date} yayınını aç"; }

    private readonly AppState _state;
    private readonly Action _openSettings;
    private CancellationTokenSource? _cts;
    private string? _resultUrl;
    private string[] _archives = [];
    private int _refresh;

    public PublishView(AppState state, Action openSettings)
    {
        InitializeComponent();
        (_state, _openSettings) = (state, openSettings);
        state.Changed += () => { if (_cts is null) ResultPanel.Visibility = ProgressPanel.Visibility = Visibility.Collapsed; };
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var id = ++_refresh;
        var ready = _state.PagesReady;
        Ready.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        if (!ready || _cts is not null) return;
        var settings = _state.Settings;
        ProjectText.Text = settings.ProjectName;
        FolderText.Text = settings.SiteFolder;
        await Task.WhenAll(ScanAsync(), HistoryAsync());

        async Task ScanAsync()
        {
            SummaryText.Text = "Klasör inceleniyor…";
            Warning.Visibility = Visibility.Collapsed;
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
                var list = await _state.Api().ListDeploymentsAsync(settings.ProjectName, CancellationToken.None);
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

    private async void Exclude(object sender, RoutedEventArgs e)
    {
        var s = _state.Settings;
        // "./" değil "/": yalnızca kökteki dosyayı hedefler, alt klasörlerdeki aynı adlı indirmeler yayında kalır.
        s.Ignore.AddRange(_archives.Select(a => "/" + a).Except(s.Ignore));
        _state.Save(s);
        await RefreshAsync();
    }

    private async void Publish(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) return;
        var settings = _state.Settings;
        _cts = new CancellationTokenSource();
        _refresh++;
        _state.Begin("Yayın");
        PublishButton.IsEnabled = false;
        CancelButton.Visibility = ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        ResultPanel.Visibility = Visibility.Collapsed;
        ExcludeButton.IsEnabled = false;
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
            var api = _state.Api();
            var result = await Task.Run(() => new PagesPublisher(api).PublishAsync(settings.ProjectName, scan, progress, ct), ct);
            // Kayıt yalnızca "Dosyalar > Pages" görünümü içindir; yazılamaması başarılı yayını hataya çevirmez.
            try { _state.Records.Save(new(result.Deployment.Id, settings.AccountId, settings.ProjectName, DateTimeOffset.Now, result.Deployment.Url, [.. scan.Files.Select(f => new PublishedFile(f.RelativePath, f.Size))])); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            var url = result.Project.PrimaryDomain is { } domain ? "https://" + domain : result.Deployment.Url;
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
            PublishButton.IsEnabled = ExcludeButton.IsEnabled = true;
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
