using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CFPublish.Core;

public sealed class AppSettings
{
    public string AccountId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string SiteFolder { get; set; } = "";
    public string Bucket { get; set; } = "";
    public string Jurisdiction { get; set; } = "default";
    public List<string> Ignore { get; set; } = [".env*", ".dev.vars", "Thumbs.db", "desktop.ini"];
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
        catch (CryptographicException ex) { throw new UserException("Kayıtlı API anahtarı bu Windows kullanıcısıyla açılamadı. Ayarlardan yeniden gir.", ex); }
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
