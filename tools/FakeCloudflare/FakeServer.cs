using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FakeCloudflare;

/// <summary>Gerçek hesaba dokunmadan deneme yapmak için Pages ve R2'nin bellekteki taklidi.</summary>
public sealed class FakeServer : IDisposable
{
    public const string Account = "0123456789abcdef0123456789abcdef", Token = "sahte-deneme-anahtari", TokenId = "fedcba9876543210fedcba9876543210";
    public const string Project = "ornek-site", Bucket = "ornek-dosyalar", Bucket2 = "yedek-dosyalar";
    public const string StaticWorker = "statik-worker", CodeWorker = "kodlu-worker";

    private readonly HttpListener _listener = new();
    public string Url { get; }
    public ConcurrentDictionary<string, byte[]> Assets { get; } = new();
    public ConcurrentDictionary<string, byte[]> Objects { get; } = new();
    public ConcurrentDictionary<string, byte[]> Objects2 { get; } = new();
    public ConcurrentDictionary<string, string> ObjectTypes { get; } = new();
    public ConcurrentDictionary<string, ConcurrentDictionary<int, byte[]>> Multiparts { get; } = new();
    public ConcurrentBag<string> Log { get; } = [];
    public List<Dictionary<string, byte[]>> Deployments { get; } = [];
    public int FailUploads, ExpireJwt, FailParts, PageSize = 1000, DelayMs;
    /// <summary>Bu kadar indirme, dosyanın yarısında kopar.</summary>
    public int CutDownloads;
    /// <summary>Kopyalamadan hemen sonra çalışır (hedef ad verilir); bozuk kopya ya da değişen asıl dosya denemesi için.</summary>
    public Action<string>? OnCopy;
    private static string Tag(byte[] body) => $"\"{Convert.ToHexStringLower(MD5.HashData(body))}\"";
    public string FinalStatus = "success";
    private int _jwt;

    /// <summary>Worker sürümleri (en yenisi sonda) ve yayınları (en yenisi başta).</summary>
    public Dictionary<string, List<JsonObject>> Versions { get; } = new()
    {
        [StaticWorker] = [Version("v1", """{"compatibility_date":"2026-01-01","compatibility_flags":["x"],"bindings":[{"type":"plain_text","name":"A","text":"1"}],"assets":{"config":{"not_found_handling":"404-page"}},"modules":[{"name":"_headers","content_type":"text/plain","content_base64":"L2EK"}]}""")],
        [CodeWorker] = [Version("k1", """{"main_module":"index.js","compatibility_date":"2026-01-01","assets":{"config":{}},"modules":[{"name":"index.js","content_type":"application/javascript+module","content_base64":"eA=="}]}""")],
    };
    public Dictionary<string, List<(string Id, string Version)>> WorkerDeployments { get; } = new() { [StaticWorker] = [("wd1", "v1")], [CodeWorker] = [("kd1", "k1")] };
    public ConcurrentDictionary<string, byte[]> WorkerAssets { get; } = new();
    public Dictionary<string, string> WorkerManifest { get; private set; } = [];
    /// <summary>Bucket'ın herkese açık adresleri: özel alan adları (ad, açık mı, durum) ve r2.dev.</summary>
    public List<(string Domain, bool Enabled, string Status)> CustomDomains { get; } = [];
    public bool DevAddress;
    public string LastJurisdiction = "";
    /// <summary>Özel alan adı olmayan Worker; workers.dev adresi açık.</summary>
    public const string DevWorker = "dev-worker";
    private int _pageViews;
    public bool WorkersForbidden;
    /// <summary>Sunucunun yeni sürümde bir ayarı beklenmedik biçimde değiştirmesini taklit eder.</summary>
    public Action<JsonObject>? OnPatch;
    private static JsonObject Version(string id, string json) { var o = JsonNode.Parse(json)!.AsObject(); o["id"] = id; return o; }

    private void Workers(HttpListenerContext c, string path, string method, byte[] body)
    {
        if (WorkersForbidden) { Fail(c, 403, 10000, "Authentication error"); return; }
        object Info(string n) => new { name = n, references = new { domains = n == DevWorker ? [] : new[] { new { hostname = n + ".ornek.test" } } } };
        if (path == "/workers/subdomain") { Ok(c, new { subdomain = "ornek-hesap" }); return; }
        if (path == "/workers/workers") { Ok(c, Versions.Keys.Order().Select(Info)); return; }
        if (path == "/workers/assets/upload")
        {
            foreach (var (hash, content) in Form(c.Request.ContentType!, body)) WorkerAssets[hash] = Convert.FromBase64String(Encoding.ASCII.GetString(content));
            Ok(c, new { jwt = WorkerManifest.Values.All(WorkerAssets.ContainsKey) ? "tamam" : null });
            return;
        }
        var parts = path.Split('/');
        var name = parts[3];
        if (!Versions.TryGetValue(name, out var versions)) { Fail(c, 404, 10007, "Not found"); return; }
        var rest = string.Join('/', parts.Skip(4));
        lock (versions) switch (parts[2], method, rest)
        {
            case ("workers", "GET", ""): Ok(c, Info(name)); break;
            case ("workers", "GET", _) when rest.StartsWith("versions/"):
                var v = rest == "versions/latest" ? versions[^1] : versions.First(x => (string)x["id"]! == parts[5]);
                Ok(c, v);
                break;
            case ("workers", "PATCH", "versions/latest"):
                var patch = JsonNode.Parse(body)!.AsObject();
                if ((string?)patch["assets"]?["jwt"] != "tamam") { Fail(c, 400, 10021, "Invalid assets jwt"); return; }
                var next = versions[^1].DeepClone().AsObject();
                next["id"] = "v" + (versions.Count + 1);
                next["assets"] = new JsonObject { ["config"] = patch["assets"]!["config"]?.DeepClone() ?? next["assets"]!["config"]!.DeepClone() };
                if (patch["modules"] is { } modules) next["modules"] = modules.DeepClone();
                OnPatch?.Invoke(next);
                versions.Add(next);
                Ok(c, next);
                break;
            case ("scripts", "POST", "assets-upload-session"):
                WorkerManifest = JsonNode.Parse(body)!["manifest"]!.AsObject().ToDictionary(x => x.Key, x => (string)x.Value!["hash"]!);
                var missing = WorkerManifest.Values.Distinct().Where(h => !WorkerAssets.ContainsKey(h)).ToArray();
                Ok(c, new { jwt = missing.Length == 0 ? "tamam" : "oturum", buckets = missing.Length == 0 ? [] : missing.Chunk(2) });
                break;
            case ("scripts", "GET", "subdomain"): Ok(c, new { enabled = true, previews_enabled = false }); break;
            case ("scripts", "GET", "deployments"):
                Ok(c, new { deployments = WorkerDeployments[name].Select((d, i) => new { id = d.Id, created_on = DateTimeOffset.UtcNow.AddHours(-i), versions = new[] { new { version_id = d.Version, percentage = 100 } } }) });
                break;
            case ("scripts", "POST", "deployments"):
                var id = "wd" + (WorkerDeployments[name].Count + 1);
                WorkerDeployments[name].Insert(0, (id, (string)JsonNode.Parse(body)!["versions"]![0]!["version_id"]!));
                Ok(c, new { id });
                break;
            default: Fail(c, 404, 7003, "Not found"); break;
        }
    }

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
            if (raw.StartsWith("/web/")) Page(c); else if (raw.StartsWith("/api/")) Api(c, raw[4..], ms.ToArray()); else S3(c, raw, ms.ToArray());
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { }
        catch (Exception ex) { Log.Add("HATA " + ex); try { Reply(c, 500, "{}"); } catch { } }
    }

    /// <summary>Tarayıcı denemesi: her istekte sayacı artan, bir yıl önbelleğe alınabilir bir sayfa.</summary>
    private void Page(HttpListenerContext c)
    {
        c.Response.Headers["Cache-Control"] = "public, max-age=31536000";
        var n = Interlocked.Increment(ref _pageViews);
        Reply(c, 200, $"<!doctype html><meta charset=utf-8><title>Deneme</title><body style='font:32px sans-serif;margin:60px'><h1>Sürüm {n}</h1><a href='/web/iki' target=_blank>Yeni pencere</a>", "text/html; charset=utf-8");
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
        if (path == $"/accounts/{Account}/workers/assets/upload" && auth == "Bearer oturum") { Workers(c, "/workers/assets/upload", method, body); return; }
        if (auth != "Bearer " + Token) { Fail(c, 401, 1000, "Invalid API Token"); return; }
        if (path.StartsWith($"/accounts/{Account}/workers/")) { Workers(c, path[$"/accounts/{Account}".Length..], method, body); return; }
        object Info() => new { name = Project, production_branch = "main", domains = new[] { Project + ".pages.dev", "ornek.test" }, canonical_deployment = new { id = "dep" + (Deployments.Count > 0 ? 0 : 1) } };
        object Deployment(int i, string status) => new { id = "dep" + i, url = $"https://{i}.{Project}.pages.dev", environment = "production", created_on = DateTimeOffset.UtcNow.AddHours(-i), latest_stage = new { name = "deploy", status } };
        if (path == $"/accounts/{Account}/tokens/verify") Ok(c, new { id = TokenId, status = "active" });
        else if (path == $"/accounts/{Account}/pages/projects") Ok(c, new[] { Info() });
        else if (path == $"/accounts/{Account}/r2/buckets") Ok(c, new { buckets = new[] { new { name = Bucket }, new { name = Bucket2 } } });
        else if (path == $"/accounts/{Account}/r2/buckets/{Bucket2}/domains/custom") Ok(c, new { domains = Array.Empty<object>() });
        else if (path == $"/accounts/{Account}/r2/buckets/{Bucket2}/domains/managed") Ok(c, new { bucketId = "y", domain = "pub-yedek.r2.dev", enabled = false });
        else if (path == $"/accounts/{Account}/r2/buckets/{Bucket}/domains/custom") { LastJurisdiction = c.Request.Headers["cf-r2-jurisdiction"] ?? ""; Ok(c, new { domains = CustomDomains.Select(d => new { domain = d.Domain, enabled = d.Enabled, status = new { ownership = d.Status, ssl = d.Status } }) }); }
        else if (path == $"/accounts/{Account}/r2/buckets/{Bucket}/domains/managed") Ok(c, new { bucketId = "x", domain = "pub-ornek.r2.dev", enabled = DevAddress });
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
        if (parts[1] is not (Bucket or Bucket2)) { Error(404, "NoSuchBucket"); return; }
        var key = parts.Length > 2 ? Uri.UnescapeDataString(parts[2]) : "";
        var method = c.Request.HttpMethod;
        var objects = parts[1] == Bucket ? Objects : Objects2;
        if (key == "") { List(c, q, objects); return; }
        switch (method)
        {
            case "HEAD" or "GET":
                if (!objects.TryGetValue(key, out var found)) { Error(404, "NoSuchKey"); return; }
                if (c.Request.Headers["If-Match"] is { } match && match != Tag(found)) { Error(412, "PreconditionFailed"); return; }
                var from = c.Request.Headers["Range"] is { } range ? int.Parse(Regex.Match(range, @"^bytes=(\d+)-$").Groups[1].Value) : 0;
                c.Response.StatusCode = from > 0 ? 206 : 200;
                c.Response.Headers["ETag"] = Tag(found);
                c.Response.ContentLength64 = found.Length - from;
                if (method == "GET")
                {
                    if (Interlocked.Decrement(ref CutDownloads) >= 0) { c.Response.OutputStream.Write(found, from, (found.Length - from) / 2); c.Response.OutputStream.Flush(); Thread.Sleep(50); c.Response.Abort(); return; }
                    c.Response.OutputStream.Write(found, from, found.Length - from);
                }
                c.Response.Close();
                break;
            case "PUT" when c.Request.Headers["x-amz-copy-source"] is { } copy:
                var source = Uri.UnescapeDataString(copy)[(parts[1].Length + 2)..];
                if (!objects.TryGetValue(source, out var original)) { Error(404, "NoSuchKey"); return; }
                if (c.Request.Headers["x-amz-copy-source-if-match"] != Tag(original) || (c.Request.Headers["cf-copy-destination-if-none-match"] == "*" && objects.ContainsKey(key))) { Error(412, "PreconditionFailed"); return; }
                objects[key] = original;
                ObjectTypes[key] = ObjectTypes.GetValueOrDefault(source, "");
                OnCopy?.Invoke(key);
                Reply(c, 200, $"<CopyObjectResult><ETag>{Tag(original)}</ETag></CopyObjectResult>", "application/xml");
                break;
            case "DELETE" when q.TryGetValue("uploadId", out var id): Multiparts.TryRemove(id, out _); Reply(c, 204, ""); break;
            case "DELETE": objects.TryRemove(key, out _); Reply(c, 204, ""); break;
            case "POST" when q.ContainsKey("uploads"):
                var created = Guid.NewGuid().ToString("N");
                Multiparts[created] = new();
                ObjectTypes[key] = c.Request.ContentType ?? "";
                Reply(c, 200, $"<InitiateMultipartUploadResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><UploadId>{created}</UploadId></InitiateMultipartUploadResult>", "application/xml");
                break;
            case "POST":
                Multiparts.TryRemove(q["uploadId"], out var all);
                objects[key] = [.. all!.OrderBy(p => p.Key).SelectMany(p => p.Value)];
                Reply(c, 200, "<CompleteMultipartUploadResult/>", "application/xml");
                break;
            case "PUT":
                if (Interlocked.Decrement(ref FailParts) >= 0) { Error(403, "AccessDenied"); return; }
                if (q.TryGetValue("uploadId", out var upload)) Multiparts[upload][int.Parse(q["partNumber"])] = body;
                else { objects[key] = body; ObjectTypes[key] = c.Request.ContentType ?? ""; }
                c.Response.Headers["ETag"] = $"\"{Convert.ToHexStringLower(MD5.HashData(body))}\"";
                Reply(c, 200, "");
                break;
        }
    }

    private void List(HttpListenerContext c, Dictionary<string, string> q, ConcurrentDictionary<string, byte[]> objects)
    {
        var prefix = q["prefix"];
        var delimited = q.ContainsKey("delimiter");
        var entries = objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
            .Select(k => delimited && k.IndexOf('/', prefix.Length) is >= 0 and var i ? k[..(i + 1)] : k).Distinct().Order(StringComparer.Ordinal).ToList();
        var skip = q.TryGetValue("continuation-token", out var t) ? int.Parse(t) : 0;
        var sb = new StringBuilder("<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
        foreach (var e in entries.Skip(skip).Take(PageSize))
        {
            var x = System.Security.SecurityElement.Escape(e);
            sb.Append(delimited && e.EndsWith('/') ? $"<CommonPrefixes><Prefix>{x}</Prefix></CommonPrefixes>"
                : $"<Contents><Key>{x}</Key><Size>{objects[e].Length}</Size><LastModified>2026-12-20T10:00:00.000Z</LastModified></Contents>");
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
        // S3 gibi: gelen her x-amz-* başlığı imzaya dahil olmalı.
        if (r.Headers.AllKeys.Any(h => h!.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) && !names.Split(';').Contains(h.ToLowerInvariant()))) return false;
        var canonical = string.Join("\n", r.HttpMethod, path, string.Join('&', query.Split('&').Order(StringComparer.Ordinal)),
            string.Concat(names.Split(';').Select(n => $"{n}:{(n == "host" ? r.UserHostName : r.Headers[n])}\n")), names, bodyHash);
        byte[] H(byte[] k, string s) => HMACSHA256.HashData(k, Encoding.UTF8.GetBytes(s));
        var secret = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Token)));
        var k = H(H(H(H(Encoding.UTF8.GetBytes("AWS4" + secret), m.Groups[2].Value), "auto"), "s3"), "aws4_request");
        var toSign = $"AWS4-HMAC-SHA256\n{r.Headers["x-amz-date"]}\n{m.Groups[2].Value}/auto/s3/aws4_request\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        return Convert.ToHexStringLower(H(k, toSign)) == m.Groups[4].Value;
    }
}
