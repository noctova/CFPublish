using CFPublish.Core;

namespace CFPublish;

/// <summary>Ekranların paylaştığı ayarlar ve bağlantı.</summary>
public sealed class AppState(SettingsStore store, Endpoints endpoints)
{
    private CloudflareApi? _api;
    private string? _token;

    public SettingsStore Store { get; } = store;
    public Endpoints Endpoints { get; } = endpoints;
    public AppSettings Settings { get; private set; } = store.Load();
    public event Action? Changed;

    /// <summary>Süren bir yayın ya da yükleme varken pencere kapatılmadan önce sorulur.</summary>
    public string? BusyWith => _busy.Count == 0 ? null : string.Join(" ve ", _busy);
    private readonly List<string> _busy = [];
    public void Begin(string work) => _busy.Add(work);
    public void End(string work) => _busy.Remove(work);

    public static AppState Create()
    {
        var directory = SettingsStore.DefaultDirectory;
        var endpoints = Endpoints.Default;
#if DEBUG
        // Yalnızca geliştirme derlemesinde: sahte sunucu ve ayrı veri klasörü. Yayımlanan sürümde bulunmaz.
        directory = Environment.GetEnvironmentVariable("CFPUBLISH_DATA") ?? directory;
        if (Environment.GetEnvironmentVariable("CFPUBLISH_FAKE") is { } url) endpoints = new Endpoints(url + "/api", (_, _) => url);
#endif
        return new AppState(new SettingsStore(directory), endpoints);
    }

    public PublishRecords Records { get; } = new(Path.Combine(store.Directory, "yayinlar"));

    public bool PagesReady => HasAccount && Settings.ProjectName.Length > 0 && Settings.SiteFolder.Length > 0;
    public bool FilesReady => HasAccount && Settings.Bucket.Length > 0;
    private bool HasAccount => Store.HasToken && Settings.AccountId.Length > 0;

    public CloudflareApi Api()
    {
        _token ??= Store.LoadToken() ?? throw new UserException("Önce ayarlardan API anahtarını gir.");
        return _api ??= new CloudflareApi(_token, Settings.AccountId, Endpoints);
    }

    public R2Client R2() { var api = Api(); return new R2Client(api, _token!, Settings.Bucket, Settings.Jurisdiction); }

    public void Save(AppSettings settings, string? newToken = null)
    {
        Store.Save(settings);
        if (newToken is not null) Store.SaveToken(newToken);
        Settings = settings;
        Reset();
    }

    public void ForgetToken() { Store.DeleteToken(); Reset(); }

    private void Reset() { _api = null; _token = null; Changed?.Invoke(); }
}

internal static class Format
{
    private static readonly System.Globalization.CultureInfo Tr = new("tr-TR");
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(Tr, $"{bytes / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => string.Create(Tr, $"{bytes / 1048576.0:0.#} MB"),
        _ => string.Create(Tr, $"{bytes / 1073741824.0:0.##} GB"),
    };
    public static string Date(DateTimeOffset d) => d.ToLocalTime().ToString("d MMM yyyy HH:mm", Tr);
}

internal static class Shell
{
    public static void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }
}
