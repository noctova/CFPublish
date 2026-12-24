using System.Windows;
using System.Windows.Controls;
using CFPublish.Core;
using static CFPublish.Core.Lang;

namespace CFPublish.Views;

public partial class SettingsView : UserControl
{
    private readonly AppState _state;
    private bool _filling;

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
        ShowLanguage();
        ShowTokenState();
    }

    private void ShowLanguage()
    {
        _filling = true;
        LanguagePicker.SelectedValue = _state.Settings.Language;
        LanguagePicker.SelectedIndex = Math.Max(0, LanguagePicker.SelectedIndex);
        _filling = false;
    }

    /// <summary>Dil hemen değişir; diğer ayarların kaydedilmesini beklemez.</summary>
    private void PickLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || LanguagePicker.SelectedValue is not string language || language == _state.Settings.Language) return;
        var old = _state.Settings.Language;
        try
        {
            if (MainWindow.WorkOf(_state) is { } work) throw new UserException(T($"{work} sürerken dil değiştirilemez. Bitmesini bekle.", $"The language can't be changed while work is in progress ({work}). Wait for it to finish."));
            _state.Settings.Language = language;
            _state.Store.Save(_state.Settings);
        }
        catch (Exception ex) when (ex is UserException or IOException or UnauthorizedAccessException)
        {
            _state.Settings.Language = old;
            Say(ErrorText.For(ex), true);
            Dispatcher.BeginInvoke(ShowLanguage);
            return;
        }
        Lang.Use(language);
        // Açılır liste kapanmadan pencere değiştirilmez.
        Dispatcher.BeginInvoke(() => (Window.GetWindow(this) as MainWindow)?.Reopen());
    }

    /// <summary>Yazılmış ama kaydedilmemiş alanlar dil değişince kaybolmaz.</summary>
    internal void TakeOver(SettingsView old)
    {
        Token.Password = old.Token.Password;
        Account.Text = old.Account.Text;
        Jurisdiction.SelectedIndex = old.Jurisdiction.SelectedIndex;
    }

    private void ShowTokenState()
    {
        TokenHint.Text = _state.Store.HasToken
            ? T("Bu bilgisayarda şifreli bir anahtar kayıtlı. Değiştirmek için yenisini yaz.", "An encrypted token is saved on this computer. Type a new one to replace it.")
            : T("Anahtar yalnızca bu bilgisayarda, Windows hesabına bağlı olarak şifreli saklanır.", "The token is stored encrypted, only on this computer and tied to your Windows account.");
        ForgetButton.Visibility = _state.Store.HasToken ? Visibility.Visible : Visibility.Collapsed;
    }

    private string? NewToken => Token.Password.Trim() is { Length: > 0 } t ? t : null;

    private string ReadAccount()
    {
        var id = Account.Text.Trim().ToLowerInvariant();
        if (id.Length != 32 || !id.All(char.IsAsciiHexDigit)) throw new UserException(T("Hesap Kimliği 32 karakterlik bir kod olmalı (0-9 ve a-f).", "The Account ID must be a 32-character code (0-9 and a-f)."));
        return id;
    }

    private string ReadToken()
    {
        var token = NewToken ?? _state.Store.LoadToken() ?? throw new UserException(T("Önce API anahtarını gir.", "Enter the API token first."));
        return token.All(c => c is > ' ' and < (char)127) ? token : throw new UserException(T("API anahtarında geçersiz karakter var. Anahtarı yeniden kopyala.", "The API token contains an invalid character. Copy the token again."));
    }

    private async void Save(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = LanguagePicker.IsEnabled = false;
        try
        {
            if (_state.BusyWith is { } work) throw new UserException(T($"{work} sürerken ayarlar değiştirilemez. Bitmesini bekle.", $"Settings can't be changed while work is in progress ({work}). Wait for it to finish."));
            var (token, account) = (ReadToken(), ReadAccount());
            Say(T("Cloudflare'e bağlanılıyor…", "Connecting to Cloudflare…"), false);
            // Geçersiz bir anahtar, çalışan kayıtlı anahtarın yerine geçmesin diye önce doğrulanır.
            await new CloudflareApi(token, account, _state.Endpoints).VerifyTokenAsync(CancellationToken.None);
            if (_state.BusyWith is not null) throw new UserException(T("Bu sırada bir işlem başladı. Bitince yeniden kaydet.", "Something else started in the meantime. Save again when it finishes."));
            var s = _state.Settings;
            // Başka hesaba geçilince eski hesabın seçimleri taşınmaz.
            if (s.AccountId.Length > 0 && s.AccountId != account) s = new AppSettings { AccountId = account, Language = s.Language, OtherSites = s.OtherSites, TwoPanes = s.TwoPanes };
            s.AccountId = account;
            var region = Jurisdiction.SelectedValue as string ?? "default";
            if (s.Jurisdiction != region) (s.Jurisdiction, s.Bucket) = (region, "");
            _state.Save(s, NewToken);
            Token.Clear();
            ShowTokenState();
            await _state.LoadCatalogAsync();
            var notes = string.Join(" ", new[] { _state.SitesNote, _state.BucketsNote }.Where(n => n.Length > 0));
            Say(T($"Kaydedildi. {_state.Sites.Count} site, {_state.Buckets.Count} bucket bulundu.", $"Saved. Found {_state.Sites.Count} {(_state.Sites.Count == 1 ? "site" : "sites")} and {_state.Buckets.Count} {(_state.Buckets.Count == 1 ? "bucket" : "buckets")}.") + (notes.Length > 0 ? " " + notes : ""), notes.Length > 0);
        }
        catch (Exception ex) { Say(ErrorText.For(ex), true); }
        finally { SaveButton.IsEnabled = LanguagePicker.IsEnabled = true; }
    }

    private void Forget(object sender, RoutedEventArgs e)
    {
        if (_state.BusyWith is not null) { Say(T("Süren işlem bitmeden anahtar silinemez.", "The token can't be deleted until the current work finishes."), true); return; }
        if (!ConfirmWindow.Ask(T("Kayıtlı anahtar silinsin mi?", "Delete the saved token?"), T("Anahtar bu bilgisayardan silinir. Cloudflare'deki anahtar etkin kalır; istersen onu Cloudflare panelinden ayrıca iptal et.", "The token will be deleted from this computer. It stays active on Cloudflare; if you want, revoke it separately in the Cloudflare dashboard."), T("Anahtarı sil", "Delete token"), danger: true)) return;
        _state.ForgetToken();
        Say(T("Anahtar bu bilgisayardan silindi.", "The token was deleted from this computer."), false);
    }

    private void OpenTokens(object sender, RoutedEventArgs e) => Shell.OpenUrl("https://dash.cloudflare.com/?to=/:account/settings/api-tokens");

    private void Say(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerInk" : "Ink");
    }
}
