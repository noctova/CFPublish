using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

/// <summary>
/// Yalnızca statik dosya sunan bir Worker'ın dosyalarını yeniler. Worker'ın geri kalanı (uyumluluk tarihi, bağlamalar,
/// adres kuralları) canlı sürümden devralınır. Yeni sürüm önce yayına alınmadan oluşturulur, ayarları canlı sürümle
/// karşılaştırılır; fark varsa canlı siteye dokunulmaz.
/// </summary>
public sealed class WorkerSite(CloudflareApi api, string name) : ISite
{
    // Bir sürümün dosyalar dışındaki, yayından yayına aynı kalması gereken alanları.
    private static readonly string[] Preserved = ["main_module", "compatibility_date", "compatibility_flags", "bindings", "placement", "limits", "exports", "cache_options", "containers"];

    private string Worker => $"/accounts/{api.AccountId}/workers/workers/{Uri.EscapeDataString(name)}";
    private string Script => $"/accounts/{api.AccountId}/workers/scripts/{Uri.EscapeDataString(name)}";

    public bool KeepsOldUrls => false;

    /// <summary>Hesaptaki Worker'ları, kod içerenleri engellenmiş olarak listeler.</summary>
    public static async Task<IReadOnlyList<SiteTarget>> ListAsync(CloudflareApi api, CancellationToken ct)
    {
        var workers = new List<JsonElement>();
        for (var page = 1; page <= 50; page++)
        {
            var batch = (await api.GetAsync($"/accounts/{api.AccountId}/workers/workers?page={page}&per_page=100&order_by=name&order=asc", ct)).EnumerateArray().ToList();
            workers.AddRange(batch);
            if (batch.Count < 100) break;
        }
        var targets = new SiteTarget[workers.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, workers.Count), new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = ct }, async (i, token) =>
        {
            var workerName = CloudflareApi.Text(workers[i], "name");
            string? blocked;
            try { blocked = Problem(await api.GetAsync($"/accounts/{api.AccountId}/workers/workers/{Uri.EscapeDataString(workerName)}/versions/latest", token)); }
            catch (CloudflareException ex) when (ex.Status == HttpStatusCode.NotFound) { blocked = T("henüz yayını yok", "has no deployment yet"); }
            targets[i] = new(SiteTarget.Worker, workerName, await HostAsync(api, workers[i], token), blocked);
        });
        return targets;
    }

    private static string? Problem(JsonElement version) =>
        CloudflareApi.Text(version, "main_module").Length > 0 ? T("kod içeriyor, yayınlanamaz", "contains code")
        : !version.TryGetProperty("assets", out var a) || a.ValueKind != JsonValueKind.Object ? T("statik dosyası yok", "has no static files") : null;

    /// <summary>Özel alan adı, yoksa açıksa workers.dev adresi. Adres yalnızca gösterim içindir; öğrenilememesi hiçbir işlemi durdurmaz.</summary>
    private static async Task<string?> HostAsync(CloudflareApi api, JsonElement worker, CancellationToken ct)
    {
        if (Domain(worker) is { } domain) return domain;
        try
        {
            var name = CloudflareApi.Text(worker, "name");
            var own = await api.GetAsync($"/accounts/{api.AccountId}/workers/scripts/{Uri.EscapeDataString(name)}/subdomain", ct);
            if (!own.TryGetProperty("enabled", out var on) || on.ValueKind != JsonValueKind.True) return null;
            return CloudflareApi.Text(await api.GetAsync($"/accounts/{api.AccountId}/workers/subdomain", ct), "subdomain") is { Length: > 0 } account ? $"{name}.{account}.workers.dev" : null;
        }
        catch (Exception ex) when (ex is CloudflareException or HttpRequestException or TimeoutException) { return null; }
    }

    private static string? Domain(JsonElement worker) =>
        worker.TryGetProperty("references", out var r) && r.ValueKind == JsonValueKind.Object && r.TryGetProperty("domains", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray().Select(x => CloudflareApi.Text(x, "hostname")).Where(h => h.Length > 0).OrderBy(h => h.Length).FirstOrDefault() : null;

    public async Task<PublishResult> PublishAsync(SiteScan scan, IProgress<PublishProgress> progress, CancellationToken ct)
    {
        PagesPublisher.CheckFiles(scan);
        progress.Report(new(PublishStage.Preparing, T("Worker denetleniyor", "Checking the Worker"), 0));
        var worker = await api.GetAsync(Worker, ct);
        var live = await LiveVersionAsync(ct);
        if (Problem(live) is { } problem) throw new UserException(T($"\"{name}\" Worker'ına statik site yayınlanamaz: {problem}. Hiçbir şey değiştirilmedi.", $"A static site can't be published to the Worker \"{name}\" because it {problem}. Nothing was changed."));
        if (OtherModules(live).Any()) throw new UserException(T($"\"{name}\" Worker'ı kod içeriyor. Üzerine statik site yayınlanmadı.", $"The Worker \"{name}\" contains code. The static site was not published over it."));
        // Yeni sürüm "en son" sürümden türetilir. O sürüm canlıdan farklı ayarlar taşıyorsa bunlar istemeden yayına çıkardı.
        var latest = await api.GetAsync(Worker + "/versions/latest?include=modules", ct);
        if (Differences(live, latest) is { Count: > 0 } pending)
            throw new UserException(T($"\"{name}\" Worker'ında henüz yayına alınmamış ayar değişiklikleri var ({string.Join(", ", pending)}). Önce Cloudflare panelinden o sürümü yayına al ya da canlı sürümü yeniden yayınla.", $"The Worker \"{name}\" has settings changes that haven't been deployed yet ({string.Join(", ", pending)}). First deploy that version in the Cloudflare dashboard, or redeploy the live version."));

        var assets = await PagesPublisher.HashAllAsync(scan, progress, ct);
        var byHash = assets.GroupBy(a => a.Hash).ToDictionary(g => g.Key, g => g.First());
        var manifest = assets.ToDictionary(a => "/" + a.File.RelativePath, a => new { hash = a.Hash, size = a.File.Size });
        var session = await Retry.RunAsync(3, () => api.SendJsonAsync(HttpMethod.Post, Script + "/assets-upload-session", new { manifest }, ct), ct);
        var uploadJwt = CloudflareApi.Text(session, "jwt");
        var buckets = session.TryGetProperty("buckets", out var b) && b.ValueKind == JsonValueKind.Array
            ? b.EnumerateArray().Select(x => x.EnumerateArray().Select(h => byHash[h.GetString()!]).ToList()).Where(x => x.Count > 0).ToList() : [];

        var missing = buckets.Sum(x => x.Count);
        long total = Math.Max(1, buckets.Sum(x => x.Sum(a => a.File.Size))), sent = 0;
        var uploaded = 0;
        // Gönderilecek dosya yoksa oturum anahtarı zaten tamamlanma anahtarıdır.
        var completion = buckets.Count == 0 ? uploadJwt : null;
        Report();
        await Parallel.ForEachAsync(buckets, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (bucket, token) =>
        {
            var result = await Retry.RunAsync(5, async () =>
            {
                long attempt = 0;
                try
                {
                    return await api.SendAsync(HttpMethod.Post, $"/accounts/{api.AccountId}/workers/assets/upload?base64=true", uploadJwt, () =>
                    {
                        var form = new MultipartFormDataContent();
                        foreach (var asset in bucket)
                            form.Add(new Base64FileContent(asset, n => { attempt += n; Interlocked.Add(ref sent, n); Report(); }), $"\"{asset.Hash}\"", $"\"{asset.Hash}\"");
                        return form;
                    }, token);
                }
                catch { Interlocked.Add(ref sent, -attempt); throw; }
            }, token);
            if (CloudflareApi.Text(result, "jwt") is { Length: > 0 } jwt) Volatile.Write(ref completion, jwt);
            Interlocked.Add(ref uploaded, bucket.Count);
            Report();
        });
        if (string.IsNullOrEmpty(completion)) throw new UserException(T("Cloudflare dosyaların tamamlandığını bildirmedi. Canlı site değişmedi; yeniden dene.", "Cloudflare didn't confirm that all files arrived. The live site hasn't changed; try again."));

        progress.Report(new(PublishStage.Uploading, T("Yeni sürüm hazırlanıyor", "Preparing the new version"), 0.92));
        var patch = new JsonObject { ["annotations"] = new JsonObject { ["workers/message"] = "CFPublish" } };
        var newAssets = new JsonObject { ["jwt"] = completion };
        if (AssetConfig(live) is { ValueKind: JsonValueKind.Object } config) newAssets["config"] = JsonNode.Parse(config.GetRawText());
        patch["assets"] = newAssets;
        if (await ModulesAsync(scan, live, ct) is { } modules) patch["modules"] = modules;
        var body = patch.ToJsonString();
        var created = await Retry.RunAsync(3, () => api.SendAsync(HttpMethod.Patch, Worker + "/versions/latest", null, () => new StringContent(body, Encoding.UTF8, "application/merge-patch+json"), ct), ct);
        var versionId = CloudflareApi.Text(created, "id");

        var check = await api.GetAsync(Worker + "/versions/latest?include=modules", ct);
        if (versionId.Length == 0 || CloudflareApi.Text(check, "id") != versionId)
            throw new UserException(T("Bu sırada Worker'da başka bir sürüm oluşturuldu. Canlı site değiştirilmedi; yeniden dene.", "Another version of the Worker was created in the meantime. The live site wasn't changed; try again."));
        if (Differences(live, check, exceptAddressRules: true) is { Count: > 0 } changed)
            throw new UserException(T($"Yeni sürümün ayarları canlı sürümle aynı çıkmadı ({string.Join(", ", changed)}). Güvenlik için yayına alınmadı, canlı site değişmedi.", $"The new version's settings don't match the live version ({string.Join(", ", changed)}). To be safe it was not put live, and the live site hasn't changed."));

        ct.ThrowIfCancellationRequested();
        // Buradan sonrası canlı siteyi değiştirir, bu yüzden iptal edilmez.
        progress.Report(new(PublishStage.Deploying, T("Site yayına alınıyor", "Putting the site live"), 0.96));
        var deployment = await Retry.RunAsync(3, () => api.SendJsonAsync(HttpMethod.Post, Script + "/deployments", new
        {
            strategy = "percentage",
            versions = new[] { new { version_id = versionId, percentage = 100 } },
        }, CancellationToken.None), CancellationToken.None);
        progress.Report(new(PublishStage.Done, T("Tamamlandı", "Done"), 1));
        return new(CloudflareApi.Text(deployment, "id"), await HostAsync(api, worker, CancellationToken.None) is { } domain ? "https://" + domain : "", scan.Files.Count, uploaded, true);

        void Report() => progress.Report(new(PublishStage.Uploading,
            missing == 0 ? T("Yeni ya da değişmiş dosya yok", "No new or changed files") : T($"Yükleniyor ({Volatile.Read(ref uploaded)}/{missing} dosya)", $"Uploading ({Volatile.Read(ref uploaded)}/{missing} files)"),
            0.15 + 0.75 * Math.Clamp((double)Interlocked.Read(ref sent) / total, 0, 1)));
    }

    private async Task<JsonElement> LiveVersionAsync(CancellationToken ct)
    {
        var versions = (await DeploymentsAsync(1, ct)).Select(d => d.GetProperty("versions").EnumerateArray().ToList()).FirstOrDefault();
        if (versions is null) throw new UserException(T($"\"{name}\" Worker'ının canlı bir yayını yok. İlk yayını Cloudflare panelinden yap.", $"The Worker \"{name}\" has no live deployment. Make the first deployment in the Cloudflare dashboard."));
        if (versions.Count != 1) throw new UserException(T($"\"{name}\" Worker'ında kademeli bir yayın sürüyor. Cloudflare panelinden tamamlanınca yeniden dene.", $"A gradual deployment is in progress on the Worker \"{name}\". Finish it in the Cloudflare dashboard, then try again."));
        return await api.GetAsync($"{Worker}/versions/{Uri.EscapeDataString(CloudflareApi.Text(versions[0], "version_id"))}?include=modules", ct);
    }

    private async Task<List<JsonElement>> DeploymentsAsync(int page, CancellationToken ct) =>
        [.. (await api.GetAsync($"{Script}/deployments?page={page}&per_page=10", ct)).GetProperty("deployments").EnumerateArray()];

    public async Task<IReadOnlyList<PagesDeployment>> ListDeploymentsAsync(int page, CancellationToken ct)
    {
        var list = await DeploymentsAsync(page, ct);
        var domain = page == 1 && list.Count > 0 ? await HostAsync(api, await api.GetAsync(Worker, ct), ct) : null;
        return [.. list.Select((d, i) => new PagesDeployment(CloudflareApi.Text(d, "id"), i == 0 && domain is not null ? "https://" + domain : "", "production",
            DateTimeOffset.Parse(CloudflareApi.Text(d, "created_on"), System.Globalization.CultureInfo.InvariantCulture), "deploy", "success"))];
    }

    // Belgeye göre listedeki ilk yayın, trafiği alan yayındır.
    public async Task<string> LiveDeploymentIdAsync(CancellationToken ct) => (await DeploymentsAsync(1, ct)) is [var first, ..] ? CloudflareApi.Text(first, "id") : "";

    private static bool IsRules(string module) => module is "_headers" or "_redirects";
    private static IEnumerable<JsonElement> Modules(JsonElement version) =>
        version.TryGetProperty("modules", out var m) && m.ValueKind == JsonValueKind.Array ? m.EnumerateArray() : [];
    private static IEnumerable<JsonElement> OtherModules(JsonElement version) => Modules(version).Where(m => !IsRules(CloudflareApi.Text(m, "name")));
    private static JsonElement AssetConfig(JsonElement version) =>
        version.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Object && a.TryGetProperty("config", out var c) ? c : default;

    /// <summary>Klasördeki _headers ve _redirects dosyalarını ekler; klasörde olmayanın canlıdaki hâli korunur.</summary>
    private static async Task<JsonArray?> ModulesAsync(SiteScan scan, JsonElement live, CancellationToken ct)
    {
        if (scan.HeadersFile is null && scan.RedirectsFile is null) return null;
        var modules = new JsonArray();
        foreach (var (file, module) in new[] { (scan.HeadersFile, "_headers"), (scan.RedirectsFile, "_redirects") })
        {
            var content = file is not null ? Convert.ToBase64String(await File.ReadAllBytesAsync(file, ct))
                : Modules(live).Where(m => CloudflareApi.Text(m, "name") == module).Select(m => CloudflareApi.Text(m, "content_base64")).FirstOrDefault();
            if (content is not null) modules.Add(new JsonObject { ["name"] = module, ["content_type"] = "text/plain", ["content_base64"] = content });
        }
        return modules;
    }

    private static List<string> Differences(JsonElement a, JsonElement b, bool exceptAddressRules = false)
    {
        var list = Preserved.Where(f => Normal(Get(a, f)) != Normal(Get(b, f))).ToList();
        if (Normal(AssetConfig(a)) != Normal(AssetConfig(b))) list.Add("assets.config");
        var (before, after) = (ModuleMap(a), ModuleMap(b));
        // Adres kuralları bu yayında bilerek değişmiş olabilir, ama canlıda olan biri kaybolamaz.
        if (exceptAddressRules ? before.Keys.Except(after.Keys).Any() || after.Keys.Any(k => !IsRules(k)) : !before.OrderBy(x => x.Key).SequenceEqual(after.OrderBy(x => x.Key))) list.Add("modules");
        return list;

        static JsonElement Get(JsonElement e, string f) => e.TryGetProperty(f, out var v) ? v : default;
        static Dictionary<string, string> ModuleMap(JsonElement v) => Modules(v).ToDictionary(m => CloudflareApi.Text(m, "name"), m => CloudflareApi.Text(m, "content_base64"));
    }

    /// <summary>Alan sırasından ve "yok / null / boş" ayrımından bağımsız karşılaştırma metni.</summary>
    private static string Normal(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => "",
        JsonValueKind.Object => Wrap('{', e.EnumerateObject().Select(p => (p.Name, Value: Normal(p.Value))).Where(p => p.Value.Length > 0).OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => JsonSerializer.Serialize(p.Name) + ":" + p.Value), '}'),
        JsonValueKind.Array => Wrap('[', e.EnumerateArray().Select(Normal), ']'),
        _ => e.GetRawText(),
    };
    private static string Wrap(char open, IEnumerable<string> items, char close) => string.Join(",", items) is { Length: > 0 } s ? open + s + close : "";
}
