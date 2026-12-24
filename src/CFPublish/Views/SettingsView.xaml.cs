using System.Windows;
using System.Windows.Controls;
using CFPublish.Core;
using Microsoft.Win32;

namespace CFPublish.Views;

public partial class SettingsView : UserControl
{
    private readonly AppState _state;

    public SettingsView(AppState state)
    {
        InitializeComponent();
        _state = state;
        Fill();
        // Yayınla ekranı da ayar değiştirebilir (arşivi dışarıda bırakma).
        state.Changed += Fill;
    }

    private void Fill()
    {
        var s = _state.Settings;
        Account.Text = s.AccountId;
        Folder.Text = s.SiteFolder;
        Project.Text = s.ProjectName;
        Bucket.Text = s.Bucket;
        Ignore.Text = string.Join(Environment.NewLine, s.Ignore);
        Jurisdiction.SelectedValue = s.Jurisdiction;
        Jurisdiction.SelectedIndex = Math.Max(0, Jurisdiction.SelectedIndex);
        ShowTokenState();
    }

    private void ShowTokenState()
    {
        TokenHint.Text = _state.Store.HasToken
            ? "Bu bilgisayarda şifreli bir anahtar kayıtlı. Değiştirmek için yenisini yaz."
            : "Anahtar yalnızca bu bilgisayarda, Windows hesabına bağlı olarak şifreli saklanır.";
        ForgetButton.Visibility = _state.Store.HasToken ? Visibility.Visible : Visibility.Collapsed;
    }

    private string? NewToken => Token.Password.Trim() is { Length: > 0 } t ? t : null;

    private string ReadAccount()
    {
        var id = Account.Text.Trim().ToLowerInvariant();
        if (id.Length != 32 || !id.All(char.IsAsciiHexDigit)) throw new UserException("Hesap Kimliği 32 karakterlik bir kod olmalı (0-9 ve a-f).");
        return id;
    }

    private string ReadToken()
    {
        var token = NewToken ?? _state.Store.LoadToken() ?? throw new UserException("Önce API anahtarını gir.");
        return token.All(c => c is > ' ' and < (char)127) ? token : throw new UserException("API anahtarında geçersiz karakter var. Anahtarı yeniden kopyala.");
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_state.BusyWith is { } work) throw new UserException($"{work} sürerken ayarlar değiştirilemez. Bitmesini bekle.");
            var folder = Folder.Text.Trim().Trim('"');
            if (folder.Length > 0 && !Directory.Exists(folder)) throw new UserException("Sitenin klasörü bulunamadı. Klasörü yeniden seç.");
            var settings = new AppSettings
            {
                AccountId = Account.Text.Trim().Length == 0 ? "" : ReadAccount(),
                SiteFolder = folder,
                ProjectName = Project.Text.Trim(),
                Bucket = Bucket.Text.Trim(),
                Jurisdiction = Jurisdiction.SelectedValue as string ?? "default",
                Ignore = [.. Ignore.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)],
            };
            var token = NewToken;
            if (token is not null) ReadToken();
            _state.Save(settings, token);
            Token.Clear();
            ShowTokenState();
            Say(!_state.PagesReady && !_state.FilesReady ? "Kaydedildi. Yayınlamak ya da dosyaları görmek için eksik alanları tamamla." : "Ayarlar kaydedildi.", false);
        }
        catch (Exception ex) { Say(ErrorText.For(ex), true); }
    }

    private async void Test(object sender, RoutedEventArgs e)
    {
        TestButton.IsEnabled = false;
        Say("Cloudflare'e bağlanılıyor…", false);
        try
        {
            var api = new CloudflareApi(ReadToken(), ReadAccount(), _state.Endpoints);
            await api.VerifyTokenAsync(CancellationToken.None);
            var problems = new List<string>();
            await Fetch(Project, async () => [.. (await api.ListProjectsAsync(CancellationToken.None)).Select(p => p.Name)], "Pages projeleri", problems);
            await Fetch(Bucket, () => api.ListBucketsAsync(Jurisdiction.SelectedValue as string ?? "default", CancellationToken.None), "R2 bucket listesi", problems);
            Say(problems.Count == 0 ? "Bağlantı tamam. Projeni ve bucket'ını listeden seçip kaydet." : "Anahtar geçerli ama eksik var. " + string.Join(" ", problems), problems.Count > 0);
        }
        catch (Exception ex) { Say(ErrorText.For(ex), true); }
        finally { TestButton.IsEnabled = true; }

        static async Task Fetch(ComboBox box, Func<Task<IReadOnlyList<string>>> load, string what, List<string> problems)
        {
            try
            {
                var names = await load();
                var current = box.Text;
                box.ItemsSource = names;
                box.Text = current.Length > 0 ? current : names.Count == 1 ? names[0] : "";
            }
            catch (UserException ex) { problems.Add($"{what} alınamadı: {ex.Message}"); }
        }
    }

    private void PickFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Sitenin klasörünü seç", InitialDirectory = Directory.Exists(Folder.Text) ? Folder.Text : "" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Folder.Text = dialog.FolderName;
    }

    private void Forget(object sender, RoutedEventArgs e)
    {
        if (_state.BusyWith is not null) { Say("Süren işlem bitmeden anahtar silinemez.", true); return; }
        if (!ConfirmWindow.Ask("Kayıtlı anahtar silinsin mi?", "Anahtar bu bilgisayardan silinir. Cloudflare'deki anahtar etkin kalır; istersen onu Cloudflare panelinden ayrıca iptal et.", "Anahtarı sil", danger: true)) return;
        _state.ForgetToken();
        Say("Anahtar bu bilgisayardan silindi.", false);
    }

    private void OpenTokens(object sender, RoutedEventArgs e) => Shell.OpenUrl("https://dash.cloudflare.com/?to=/:account/settings/api-tokens");

    private void Say(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerInk" : "Ink");
    }
}
