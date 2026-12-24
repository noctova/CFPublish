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
    public event Action? BusyChanged;
    public void Begin(string work) { _busy.Add(work); BusyChanged?.Invoke(); }
    public void End(string work) { _busy.Remove(work); BusyChanged?.Invoke(); }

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

    public bool PagesReady => HasAccount && Settings.ProjectName.Length > 0;
    public bool FilesReady => HasAccount && Settings.Bucket.Length > 0;
    public bool HasAccount => Store.HasToken && Settings.AccountId.Length > 0;

    public CloudflareApi Api()
    {
        _token ??= Store.LoadToken() ?? throw new UserException("Önce ayarlardan API anahtarını gir.");
        return _api ??= new CloudflareApi(_token, Settings.AccountId, Endpoints);
    }

    public ISite Site() => Settings.SiteKind == SiteTarget.Worker ? new WorkerSite(Api(), Settings.ProjectName) : new PagesSite(Api(), Settings.ProjectName);

    public R2Client R2() { var api = Api(); return new R2Client(api, _token!, Settings.Bucket, Settings.Jurisdiction); }

    /// <summary>Hesaptaki siteler ve bucket'lar; seçim kutuları bunlardan dolar.</summary>
    public IReadOnlyList<SiteTarget> Sites { get; private set; } = [];
    public IReadOnlyList<string> Buckets { get; private set; } = [];
    /// <summary>Listeler alınamadıysa ya da boşsa nedeni.</summary>
    public string SitesNote { get; private set; } = "";
    public string BucketsNote { get; private set; } = "";
    public event Action? CatalogChanged;
    private int _catalog;

    /// <summary>Seçili site; liste alınamasa da kayıtlı seçim kaybolmaz.</summary>
    public SiteTarget? CurrentSite => Settings.ProjectName.Length == 0 ? null
        : Sites.FirstOrDefault(s => s.Kind == Settings.SiteKind && s.Name == Settings.ProjectName) ?? new SiteTarget(Settings.SiteKind, Settings.ProjectName);
    public IReadOnlyList<SiteTarget> SiteChoices => CurrentSite is { } c && !Sites.Contains(c) ? [c, .. Sites] : Sites;
    public IReadOnlyList<string> BucketChoices => Settings.Bucket.Length > 0 && !Buckets.Contains(Settings.Bucket) ? [Settings.Bucket, .. Buckets] : Buckets;

    public async Task LoadCatalogAsync()
    {
        if (!HasAccount) return;
        var id = ++_catalog;
        SitesNote = BucketsNote = "Liste alınıyor…";
        CatalogChanged?.Invoke();
        var sites = new List<SiteTarget>();
        var notes = new List<string>();
        IReadOnlyList<string> buckets = [];
        var bucketsNote = "";
        async Task Try(Func<Task> load, Action<Exception> failed) { try { await load(); } catch (Exception ex) { failed(ex); } }
        CloudflareApi api;
        try { api = Api(); } catch (UserException ex) { SitesNote = BucketsNote = ex.Message; CatalogChanged?.Invoke(); return; }
        IReadOnlyList<SiteTarget> workers = [];
        await Task.WhenAll(
            Try(async () => sites.AddRange((await api.ListProjectsAsync(CancellationToken.None)).Select(p => new SiteTarget(SiteTarget.Pages, p.Name, p.PrimaryDomain))), ex => notes.Add("Pages projeleri alınamadı: " + ErrorText.For(ex))),
            Try(async () => workers = await WorkerSite.ListAsync(api, CancellationToken.None), ex => notes.Add(ex is CloudflareException { IsAuth: true }
                ? "Worker siteleri görülemedi. Cloudflare'de API anahtarına Workers Scripts Write iznini ekle, sonra listeyi yenile." : "Worker siteleri alınamadı: " + ErrorText.For(ex))),
            Try(async () => buckets = await api.ListBucketsAsync(Settings.Jurisdiction, CancellationToken.None), ex => bucketsNote = "Bucket listesi alınamadı: " + ErrorText.For(ex)));
        if (id != _catalog) return;
        sites.AddRange(workers);
        if (sites.Count == 0) notes.Insert(0, "Bu hesapta Pages projesi ya da Worker görünmüyor.");
        (Sites, Buckets) = (sites, buckets);
        SitesNote = string.Join(" ", notes);
        BucketsNote = bucketsNote.Length > 0 ? bucketsNote : buckets.Count == 0 ? "Bu veri bölgesinde bucket yok." : "";
        // Tek seçenek varsa kullanıcıya sormaya gerek yok.
        if (Settings.ProjectName.Length == 0 && sites.Where(s => s.CanPublish).ToList() is [var only]) { Settings.SelectSite(only.Kind, only.Name); Save(Settings); }
        if (Settings.Bucket.Length == 0 && buckets.Count == 1) SelectBucket(buckets[0]);
        CatalogChanged?.Invoke();
    }

    public void SelectSite(SiteTarget site)
    {
        if (BusyWith is not null) return;
        Settings.SelectSite(site.Kind, site.Name);
        Save(Settings);
    }

    public void SelectBucket(string bucket)
    {
        if (BusyWith is not null || bucket == Settings.Bucket) return;
        Settings.Bucket = bucket;
        Save(Settings);
    }

    public void Save(AppSettings settings, string? newToken = null)
    {
        Store.Save(settings);
        if (newToken is not null) Store.SaveToken(newToken);
        Settings = settings;
        Reset();
    }

    public void ForgetToken()
    {
        Store.DeleteToken();
        _catalog++;
        (Sites, Buckets, SitesNote, BucketsNote) = ([], [], "", "");
        Reset();
        CatalogChanged?.Invoke();
    }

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

    public static void OpenFile(string path) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    public static void ShowInExplorer(string path) => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
}
