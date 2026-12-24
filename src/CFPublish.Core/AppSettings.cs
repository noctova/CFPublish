using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

public sealed class AppSettings
{
    /// <summary>"tr", "en" ya da boş: Windows'un dili.</summary>
    public string Language { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    /// <summary>SiteTarget.Pages ya da SiteTarget.Worker.</summary>
    public string SiteKind { get; set; } = SiteTarget.Pages;
    public string SiteFolder { get; set; } = "";
    public string Bucket { get; set; } = "";
    public string Jurisdiction { get; set; } = "default";
    public List<string> Ignore { get; set; } = DefaultIgnore();

    /// <summary>Seçili sitenin en son başarıyla yayınlanan klasörü; farklı bir klasör ilk kez yayınlanırken onay istenir.</summary>
    public string PublishedFolder { get; set; } = "";

    /// <summary>R2 sekmesinde bilgisayar paneli de gösterilsin mi?</summary>
    public bool TwoPanes { get; set; } = true;

    /// <summary>Şu an seçili olmayan sitelerin klasör ve ayarları. Anahtar: hesap/tür/ad.</summary>
    public Dictionary<string, SiteSetup> OtherSites { get; set; } = [];

    public sealed record SiteSetup(string Folder, List<string> Ignore, string PublishedFolder);

    private static List<string> DefaultIgnore() => [".env*", ".dev.vars", "Thumbs.db", "desktop.ini"];
    private string Key(string kind, string name) => $"{AccountId}/{kind}/{name}";

    /// <summary>
    /// Başka bir siteye geçer. Her sitenin klasörü ayrı hatırlanır; ilk kez seçilen sitenin klasörü boş gelir,
    /// böylece bir sitenin klasörü yanlışlıkla başka bir siteye yayınlanmaz. Henüz site yokken seçilmiş klasör ilk siteye kalır.
    /// </summary>
    public void SelectSite(string kind, string name)
    {
        if (kind == SiteKind && name == ProjectName) return;
        if (ProjectName.Length > 0) OtherSites[Key(SiteKind, ProjectName)] = new(SiteFolder, Ignore, PublishedFolder);
        var known = OtherSites.Remove(Key(kind, name), out var setup);
        if (known) (SiteFolder, Ignore, PublishedFolder) = (setup!.Folder, setup.Ignore, setup.PublishedFolder);
        else if (ProjectName.Length > 0) (SiteFolder, Ignore, PublishedFolder) = ("", DefaultIgnore(), "");
        (SiteKind, ProjectName) = (kind, name);
    }

    /// <summary>Bu hesapta klasörü bilinen siteler; seçili olan başta.</summary>
    public IReadOnlyList<(string Name, string Folder)> SiteFolders() =>
        [.. new[] { (Name: ProjectName.Length > 0 ? ProjectName : "Site", Folder: SiteFolder) }
            .Concat(OtherSites.Where(o => o.Key.StartsWith(AccountId + "/", StringComparison.Ordinal)).OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => (Name: o.Key[(o.Key.LastIndexOf('/') + 1)..], o.Value.Folder)))
            .Where(s => s.Folder.Length > 0)];

    /// <summary>Aynı klasörü kullanan başka bir sitenin adı.</summary>
    public string? FolderAlsoUsedBy(string folder) => OtherSites
        .Where(o => o.Key.StartsWith(AccountId + "/", StringComparison.Ordinal) && o.Value.Folder.Length > 0
            && string.Equals(Path.TrimEndingDirectorySeparator(o.Value.Folder), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase))
        .Select(o => o.Key[(o.Key.LastIndexOf('/') + 1)..]).FirstOrDefault();
}

/// <summary>
/// Ayarları düz JSON olarak, API anahtarını ise Windows'un veri korumasıyla (DPAPI) şifreli ayrı bir dosyada tutar.
/// Şifreli dosya yalnızca aynı Windows kullanıcısıyla açılabilir.
/// </summary>
public sealed class SettingsStore(string directory)
{
    private static readonly byte[] Purpose = "CFPublish/api-token/v1"u8.ToArray();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CFPublish");

    public string Directory { get; } = directory;
    private string SettingsPath => Path.Combine(Directory, "settings.json");
    private string TokenPath => Path.Combine(Directory, "token.bin");

    public bool HasToken => File.Exists(TokenPath);

    public AppSettings Load()
    {
        if (!File.Exists(SettingsPath)) return new();
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public void Save(AppSettings settings) => Write(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(settings, Options));

    public string? LoadToken()
    {
        if (!HasToken) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), Purpose, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException ex) { throw new UserException(T("Kayıtlı API anahtarı bu Windows kullanıcısıyla açılamadı. Ayarlardan yeniden gir.", "The saved API token can't be opened with this Windows account. Enter it again in Settings."), ex); }
    }

    public void SaveToken(string token) =>
        Write(TokenPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Purpose, DataProtectionScope.CurrentUser));

    public void DeleteToken() => File.Delete(TokenPath);

    private void Write(string path, byte[] data)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }
}
