using System.Text.Json;

namespace CFPublish.Core;

/// <summary>Bucket'ın herkese açık adresi. S3 adresi imza istediği için tarayıcıda açılmaz, bu yüzden hiç kullanılmaz.</summary>
/// <param name="IsDevelopment">Cloudflare'in hız sınırlı r2.dev adresi mi?</param>
public sealed record PublicAddress(string Host, bool IsDevelopment)
{
    public string UrlOf(string key) => $"https://{Host}/" + SigV4.EncodePath(key);

    /// <summary>Çalışan bir özel alan adı varsa onu, yoksa açıksa r2.dev adresini verir. Bucket herkese açık değilse null.</summary>
    public static async Task<PublicAddress?> FindAsync(CloudflareApi api, string bucket, string jurisdiction, CancellationToken ct)
    {
        var custom = await api.GetBucketAsync(bucket, "/domains/custom", jurisdiction, ct);
        if (custom.ValueKind == JsonValueKind.Object && custom.TryGetProperty("domains", out var domains) && domains.ValueKind == JsonValueKind.Array
            && domains.EnumerateArray().Where(Works).Select(d => CloudflareApi.Text(d, "domain")).FirstOrDefault(d => d.Length > 0) is { } host)
            return new(host, false);
        var managed = await api.GetBucketAsync(bucket, "/domains/managed", jurisdiction, ct);
        return IsOn(managed) && CloudflareApi.Text(managed, "domain") is { Length: > 0 } dev ? new(dev, true) : null;
    }

    // Doğrulaması ya da sertifikası tamamlanmamış alan adı henüz açılmaz.
    private static bool Works(JsonElement d) => IsOn(d) && d.TryGetProperty("status", out var s) && CloudflareApi.Text(s, "ownership") == "active" && CloudflareApi.Text(s, "ssl") == "active";
    private static bool IsOn(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("enabled", out var on) && on.ValueKind == JsonValueKind.True;
}
