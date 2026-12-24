using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CFPublish.Core;

/// <summary>AWS Signature V4 (S3), R2'nin S3 uyumlu arayüzü için.</summary>
internal static class SigV4
{
    public static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Encode(string value)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
            if (b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~') sb.Append((char)b);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    public static string EncodePath(string path) => string.Join('/', path.Split('/').Select(Encode));

    public static string Query(IEnumerable<KeyValuePair<string, string>> query) =>
        string.Join('&', query.Select(q => (Key: Encode(q.Key), Value: Encode(q.Value)))
            .OrderBy(q => q.Key, StringComparer.Ordinal).ThenBy(q => q.Value, StringComparer.Ordinal).Select(q => q.Key + "=" + q.Value));

    public static string Authorization(string method, string encodedPath, string query, IReadOnlyDictionary<string, string> headers,
        string payloadHash, string accessKey, string secret, string region, DateTimeOffset now)
    {
        var stamp = Stamp(now);
        var scope = $"{stamp[..8]}/{region}/s3/aws4_request";
        var sorted = headers.Select(h => (Name: h.Key.ToLowerInvariant(), Value: h.Value.Trim())).OrderBy(h => h.Name, StringComparer.Ordinal).ToList();
        var signed = string.Join(';', sorted.Select(h => h.Name));
        var canonical = $"{method}\n{encodedPath}\n{query}\n{string.Concat(sorted.Select(h => $"{h.Name}:{h.Value}\n"))}\n{signed}\n{payloadHash}";
        var toSign = $"AWS4-HMAC-SHA256\n{stamp}\n{scope}\n{Hash(Encoding.UTF8.GetBytes(canonical))}";
        var key = Encoding.UTF8.GetBytes("AWS4" + secret);
        foreach (var part in new[] { stamp[..8], region, "s3", "aws4_request" }) key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        return $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope},SignedHeaders={signed},Signature={Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)))}";
    }

    public static string Stamp(DateTimeOffset now) => now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
}
