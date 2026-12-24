using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FakeCloudflare;

/// <summary>Gerçek hesaba dokunmadan deneme yapmak için Pages ve R2'nin bellekteki taklidi.</summary>
public sealed class FakeServer : IDisposable
{
    public const string Account = "0123456789abcdef0123456789abcdef", Token = "sahte-deneme-anahtari", TokenId = "fedcba9876543210fedcba9876543210";
    public const string Project = "ornek-site", Bucket = "ornek-dosyalar";

    private readonly HttpListener _listener = new();
    public string Url { get; }
    public ConcurrentDictionary<string, byte[]> Assets { get; } = new();
    public ConcurrentDictionary<string, byte[]> Objects { get; } = new();
    public ConcurrentDictionary<string, string> ObjectTypes { get; } = new();
    public ConcurrentDictionary<string, ConcurrentDictionary<int, byte[]>> Multiparts { get; } = new();
    public ConcurrentBag<string> Log { get; } = [];
    public List<Dictionary<string, byte[]>> Deployments { get; } = [];
    public int FailUploads, ExpireJwt, FailParts, PageSize = 1000, DelayMs;
    public string FinalStatus = "success";
    private int _jwt;

    public FakeServer(int port = 0)
    {
        if (port == 0) { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; }
        Url = $"http://localhost:{port}";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); } catch { return; }
                _ = Task.Run(() => Handle(context));
            }
        });
    }

    public void Dispose() => _listener.Close();

    private async Task Handle(HttpListenerContext c)
    {
        try
        {
            using var ms = new MemoryStream();
            await c.Request.InputStream.CopyToAsync(ms);
            var raw = c.Request.RawUrl!;
            Log.Add(c.Request.HttpMethod + " " + raw);
            if (DelayMs > 0) await Task.Delay(DelayMs);
            if (raw.StartsWith("/api/")) Api(c, raw[4..], ms.ToArray()); else S3(c, raw, ms.ToArray());
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { }
        catch (Exception ex) { Log.Add("HATA " + ex); try { Reply(c, 500, "{}"); } catch { } }
    }

    private static void Reply(HttpListenerContext c, int status, string body, string type = "application/json")
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = type;
        var bytes = c.Request.HttpMethod == "HEAD" ? [] : Encoding.UTF8.GetBytes(body);
        c.Response.Close(bytes, true);
    }

    private static void Ok(HttpListenerContext c, object? result) => Reply(c, 200, JsonSerializer.Serialize(new { success = true, errors = Array.Empty<object>(), messages = Array.Empty<object>(), result }));
    private static void Fail(HttpListenerContext c, int status, int code, string message) =>
        Reply(c, status, JsonSerializer.Serialize(new { success = false, errors = new[] { new { code, message } }, messages = Array.Empty<object>(), result = (object?)null }));

    private string CurrentJwt() => "x." + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{{\"n\":{_jwt},\"max_file_count_allowed\":20000}}")).TrimEnd('=') + ".y";

    private void Api(HttpListenerContext c, string raw, byte[] body)
    {
        var path = raw.Split('?')[0];
        var auth = c.Request.Headers["Authorization"];
        var method = c.Request.HttpMethod;
        var project = $"/accounts/{Account}/pages/projects/{Project}";
        if (path.StartsWith("/pages/assets/"))
        {
            if (auth != "Bearer " + CurrentJwt()) { Fail(c, 401, 8000013, "Authorization failed"); return; }
            var json = JsonDocument.Parse(body).RootElement;
            if (path.EndsWith("check-missing")) Ok(c, json.GetProperty("hashes").EnumerateArray().Select(h => h.GetString()!).Where(h => !Assets.ContainsKey(h)));
            else if (path.EndsWith("upsert-hashes")) Ok(c, null);
            else
            {
                if (Interlocked.Decrement(ref ExpireJwt) >= 0) { Interlocked.Increment(ref _jwt); Fail(c, 401, 8000013, "Authorization failed"); return; }
                if (Interlocked.Decrement(ref FailUploads) >= 0) { Fail(c, 503, 1000, "Unavailable"); return; }
                foreach (var item in json.EnumerateArray()) Assets[item.GetProperty("key").GetString()!] = item.GetProperty("value").GetBytesFromBase64();
                Ok(c, null);
            }
            return;
        }
        if (auth != "Bearer " + Token) { Fail(c, 401, 1000, "Invalid API Token"); return; }
        object Info() => new { name = Project, production_branch = "main", domains = new[] { Project + ".pages.dev", "ornek.test" }, canonical_deployment = new { id = "dep" + (Deployments.Count > 0 ? 0 : 1) } };
        object Deployment(int i, string status) => new { id = "dep" + i, url = $"https://{i}.{Project}.pages.dev", environment = "production", created_on = DateTimeOffset.UtcNow.AddHours(-i), latest_stage = new { name = "deploy", status } };
        if (path == $"/accounts/{Account}/tokens/verify") Ok(c, new { id = TokenId, status = "active" });
        else if (path == $"/accounts/{Account}/pages/projects") Ok(c, new[] { Info() });
        else if (path == $"/accounts/{Account}/r2/buckets") Ok(c, new { buckets = new[] { new { name = Bucket } } });
        else if (path == project) Ok(c, Info());
        else if (path == project + "/upload-token") Ok(c, new { jwt = CurrentJwt() });
        else if (path == project + "/deployments" && method == "GET") Ok(c, Enumerable.Range(Deployments.Count > 0 ? 0 : 1, 3).Select(i => Deployment(i, "success")));
        else if (path == project + "/deployments")
        {
            var form = Form(c.Request.ContentType!, body);
            var missing = JsonSerializer.Deserialize<Dictionary<string, string>>(form["manifest"])!.Values.Any(h => !Assets.ContainsKey(h));
            if (missing) { Fail(c, 400, 8000096, "Invalid manifest"); return; }
            lock (Deployments) Deployments.Add(form);
            Ok(c, Deployment(0, "active"));
        }
        else if (path.StartsWith(project + "/deployments/")) Ok(c, Deployment(0, FinalStatus));
        else Fail(c, 404, 7003, "Not found");
    }

    private static Dictionary<string, byte[]> Form(string contentType, byte[] body)
    {
        var boundary = Regex.Match(contentType, "boundary=\"?([^\";]+)").Groups[1].Value;
        return Encoding.Latin1.GetString(body).Split("--" + boundary).Where(p => p.Contains("name=")).ToDictionary(
            p => Regex.Match(p, "name=\"([^\"]+)\"").Groups[1].Value,
            p => Encoding.Latin1.GetBytes(p[(p.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..^2]));
    }

    private void S3(HttpListenerContext c, string raw, byte[] body)
    {
        void Error(int status, string code) => Reply(c, status, $"<Error><Code>{code}</Code><Message>sahte</Message></Error>", "application/xml");
        var split = raw.Split('?', 2);
        if (!SignatureOk(c.Request, split[0], split.Length > 1 ? split[1] : "", body)) { Error(403, "SignatureDoesNotMatch"); return; }
        var q = (split.Length > 1 ? split[1] : "").Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        var parts = split[0].Split('/', 3);
        if (parts[1] != Bucket) { Error(404, "NoSuchBucket"); return; }
        var key = parts.Length > 2 ? Uri.UnescapeDataString(parts[2]) : "";
        var method = c.Request.HttpMethod;
        if (key == "") { List(c, q); return; }
        switch (method)
        {
            case "HEAD": Reply(c, Objects.ContainsKey(key) ? 200 : 404, ""); break;
            case "DELETE" when q.TryGetValue("uploadId", out var id): Multiparts.TryRemove(id, out _); Reply(c, 204, ""); break;
            case "DELETE": Objects.TryRemove(key, out _); Reply(c, 204, ""); break;
            case "POST" when q.ContainsKey("uploads"):
                var created = Guid.NewGuid().ToString("N");
                Multiparts[created] = new();
                ObjectTypes[key] = c.Request.ContentType ?? "";
                Reply(c, 200, $"<InitiateMultipartUploadResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><UploadId>{created}</UploadId></InitiateMultipartUploadResult>", "application/xml");
                break;
            case "POST":
                Multiparts.TryRemove(q["uploadId"], out var all);
                Objects[key] = [.. all!.OrderBy(p => p.Key).SelectMany(p => p.Value)];
                Reply(c, 200, "<CompleteMultipartUploadResult/>", "application/xml");
                break;
            case "PUT":
                if (Interlocked.Decrement(ref FailParts) >= 0) { Error(403, "AccessDenied"); return; }
                if (q.TryGetValue("uploadId", out var upload)) Multiparts[upload][int.Parse(q["partNumber"])] = body;
                else { Objects[key] = body; ObjectTypes[key] = c.Request.ContentType ?? ""; }
                c.Response.Headers["ETag"] = $"\"{Convert.ToHexStringLower(MD5.HashData(body))}\"";
                Reply(c, 200, "");
                break;
        }
    }

    private void List(HttpListenerContext c, Dictionary<string, string> q)
    {
        var prefix = q["prefix"];
        var delimited = q.ContainsKey("delimiter");
        var entries = Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
            .Select(k => delimited && k.IndexOf('/', prefix.Length) is >= 0 and var i ? k[..(i + 1)] : k).Distinct().Order(StringComparer.Ordinal).ToList();
        var skip = q.TryGetValue("continuation-token", out var t) ? int.Parse(t) : 0;
        var sb = new StringBuilder("<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
        foreach (var e in entries.Skip(skip).Take(PageSize))
        {
            var x = System.Security.SecurityElement.Escape(e);
            sb.Append(delimited && e.EndsWith('/') ? $"<CommonPrefixes><Prefix>{x}</Prefix></CommonPrefixes>"
                : $"<Contents><Key>{x}</Key><Size>{Objects[e].Length}</Size><LastModified>2026-12-20T10:00:00.000Z</LastModified></Contents>");
        }
        var more = skip + PageSize < entries.Count;
        sb.Append($"<IsTruncated>{(more ? "true" : "false")}</IsTruncated>").Append(more ? $"<NextContinuationToken>{skip + PageSize}</NextContinuationToken>" : "").Append("</ListBucketResult>");
        Reply(c, 200, sb.ToString(), "application/xml");
    }

    // İstemcinin imza kodunu kullanmadan, gelen isteğin kendisinden yeniden hesaplar.
    private static bool SignatureOk(HttpListenerRequest r, string path, string query, byte[] body)
    {
        var m = Regex.Match(r.Headers["Authorization"] ?? "", @"^AWS4-HMAC-SHA256 Credential=([^/]+)/(\d{8})/auto/s3/aws4_request,SignedHeaders=([^,]+),Signature=(\w+)$");
        var bodyHash = Convert.ToHexStringLower(SHA256.HashData(body));
        if (!m.Success || m.Groups[1].Value != TokenId || r.Headers["x-amz-content-sha256"] != bodyHash) return false;
        var names = m.Groups[3].Value;
        var canonical = string.Join("\n", r.HttpMethod, path, string.Join('&', query.Split('&').Order(StringComparer.Ordinal)),
            string.Concat(names.Split(';').Select(n => $"{n}:{(n == "host" ? r.UserHostName : r.Headers[n])}\n")), names, bodyHash);
        byte[] H(byte[] k, string s) => HMACSHA256.HashData(k, Encoding.UTF8.GetBytes(s));
        var secret = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Token)));
        var k = H(H(H(H(Encoding.UTF8.GetBytes("AWS4" + secret), m.Groups[2].Value), "auto"), "s3"), "aws4_request");
        var toSign = $"AWS4-HMAC-SHA256\n{r.Headers["x-amz-date"]}\n{m.Groups[2].Value}/auto/s3/aws4_request\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        return Convert.ToHexStringLower(H(k, toSign)) == m.Groups[4].Value;
    }
}
