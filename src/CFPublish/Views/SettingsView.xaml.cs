using System.Windows;
using System.Windows.Controls;
using CFPublish.Core;

namespace CFPublish.Views;

public partial class SettingsView : UserControl
{
    private readonly AppState _state;

    public SettingsView(AppState state)
    {
        InitializeComponent();
        _state = state;
        Fill();
    }

    private void Fill()
    {
        Account.Text = _state.Settings.AccountId;
        Jurisdiction.SelectedValue = _state.Settings.Jurisdiction;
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

    private async void Save(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        try
        {
            if (_state.BusyWith is { } work) throw new UserException($"{work} sürerken ayarlar değiştirilemez. Bitmesini bekle.");
            var (token, account) = (ReadToken(), ReadAccount());
            Say("Cloudflare'e bağlanılıyor…", false);
            // Geçersiz bir anahtar, çalışan kayıtlı anahtarın yerine geçmesin diye önce doğrulanır.
            await new CloudflareApi(token, account, _state.Endpoints).VerifyTokenAsync(CancellationToken.None);
            if (_state.BusyWith is not null) throw new UserException("Bu sırada bir işlem başladı. Bitince yeniden kaydet.");
            var s = _state.Settings;
            // Başka hesaba geçilince eski hesabın seçimleri taşınmaz.
            if (s.AccountId.Length > 0 && s.AccountId != account) s = new AppSettings { AccountId = account, OtherSites = s.OtherSites, TwoPanes = s.TwoPanes };
            s.AccountId = account;
            var region = Jurisdiction.SelectedValue as string ?? "default";
            if (s.Jurisdiction != region) (s.Jurisdiction, s.Bucket) = (region, "");
            _state.Save(s, NewToken);
            Token.Clear();
            ShowTokenState();
            await _state.LoadCatalogAsync();
            var notes = string.Join(" ", new[] { _state.SitesNote, _state.BucketsNote }.Where(n => n.Length > 0));
            Say($"Kaydedildi. {_state.Sites.Count} site, {_state.Buckets.Count} bucket bulundu." + (notes.Length > 0 ? " " + notes : ""), notes.Length > 0);
        }
        catch (Exception ex) { Say(ErrorText.For(ex), true); }
        finally { SaveButton.IsEnabled = true; }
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
