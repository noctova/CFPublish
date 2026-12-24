using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

public enum PublishStage { Preparing, Uploading, Deploying, Done }

public sealed record PublishProgress(PublishStage Stage, string Message, double Fraction);

/// <param name="Url">Canlı sitenin adresi; bilinmiyorsa boş.</param>
/// <param name="RecordUrl">Bu yayının dosyalarının açılacağı adres.</param>
public sealed record PublishResult(string Id, string Url, int TotalFiles, int UploadedFiles, bool Finished, string? RecordUrl = null);

internal sealed record Asset(SiteFile File, string Hash);

/// <summary>Bir klasörü Pages'e doğrudan yükler: özet, eksik dosyaları sorma, yükleme, yayın oluşturma.</summary>
public sealed class PagesPublisher(CloudflareApi api)
{
    private const long BucketSize = 40L * 1024 * 1024;
    private const int BucketFiles = 1000, Parallel = 3;

    internal TimeSpan PollDelay { get; init; } = TimeSpan.FromSeconds(2);

    public async Task<PublishResult> PublishAsync(string projectName, SiteScan scan, IProgress<PublishProgress> progress, CancellationToken ct)
    {
        CheckFiles(scan);
        progress.Report(new(PublishStage.Preparing, T("Proje denetleniyor", "Checking the project"), 0));
        var project = await api.GetProjectAsync(projectName, ct);
        var jwt = await api.GetUploadTokenAsync(projectName, ct);
        var limit = MaxFiles(jwt);
        if (scan.Files.Count > limit) throw new UserException(T($"Klasörde {FileCount(scan.Files.Count)} var; bu projede en çok {FileCount(limit)} yayınlanabilir.", $"The folder has {FileCount(scan.Files.Count)}; this project can publish at most {N(limit)}."));

        var assets = await HashAllAsync(scan, progress, ct);
        var unique = assets.GroupBy(a => a.Hash).ToDictionary(g => g.Key, g => g.First());
        var jwtLock = new SemaphoreSlim(1);

        var missing = (await PostHashes("check-missing")).EnumerateArray().Select(h => h.GetString()!)
            .Where(unique.ContainsKey).Select(h => unique[h]).ToList();

        long total = Math.Max(1, missing.Sum(a => a.File.Size)), sent = 0;
        var uploaded = 0;
        ReportUpload();
        await System.Threading.Tasks.Parallel.ForEachAsync(MakeBuckets(missing),
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Parallel },
            async (bucket, token) =>
            {
                await WithJwt(5, async currentJwt =>
                {
                    long attempt = 0;
                    try
                    {
                        return await api.PostAssetsAsync("upload", currentJwt, () => new AssetContent(bucket, n =>
                        {
                            attempt += n;
                            Interlocked.Add(ref sent, n);
                            ReportUpload();
                        }), token);
                    }
                    catch { Interlocked.Add(ref sent, -attempt); throw; }
                }, token);
                Interlocked.Add(ref uploaded, bucket.Count);
                ReportUpload();
            });

        // Bu kayıt yalnızca sonraki yayınları hızlandırır; başarısız olması yayını bozmaz.
        try { await PostHashes("upsert-hashes"); }
        catch (Exception ex) when (ex is UserException or HttpRequestException or TimeoutException) { }

        ct.ThrowIfCancellationRequested();
        progress.Report(new(PublishStage.Deploying, T("Yayın oluşturuluyor", "Creating the deployment"), 0.92));
        var manifest = JsonSerializer.Serialize(assets.OrderBy(a => a.File.RelativePath, StringComparer.Ordinal)
            .ToDictionary(a => "/" + a.File.RelativePath, a => a.Hash));
        var headers = scan.HeadersFile is null ? null : await File.ReadAllBytesAsync(scan.HeadersFile, ct);
        var redirects = scan.RedirectsFile is null ? null : await File.ReadAllBytesAsync(scan.RedirectsFile, ct);

        // Buradan sonrası canlı siteyi değiştirir, bu yüzden iptal edilmez.
        var deployment = await Retry.RunAsync(3, () => api.CreateDeploymentAsync(projectName, () =>
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent(manifest), "\"manifest\"" },
                { new StringContent(project.ProductionBranch), "\"branch\"" },
                { new StringContent("CFPublish"), "\"commit_message\"" },
            };
            if (headers is not null) form.Add(new ByteArrayContent(headers), "\"_headers\"", "\"_headers\"");
            if (redirects is not null) form.Add(new ByteArrayContent(redirects), "\"_redirects\"", "\"_redirects\"");
            return form;
        }, CancellationToken.None), CancellationToken.None);

        var finished = false;
        for (var i = 0; i < 60; i++)
        {
            if (deployment.Status is "failure" or "canceled")
                throw new UserException(T("Dosyalar yüklendi ama Cloudflare yayını tamamlayamadı. Sitenin önceki hâli yayında kalır. Ayrıntı Cloudflare panelindeki yayın kaydında.", "The files were uploaded, but Cloudflare couldn't finish the deployment. The previous version of the site stays live. See the deployment log in the Cloudflare dashboard for details."));
            if (deployment is { Stage: "deploy", Status: "success" }) { finished = true; break; }
            progress.Report(new(PublishStage.Deploying, T("Cloudflare siteyi yayına alıyor", "Cloudflare is putting the site live"), 0.95));
            await Task.Delay(PollDelay, CancellationToken.None);
            try { deployment = await api.GetDeploymentAsync(projectName, deployment.Id, CancellationToken.None); }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or CloudflareException { IsTransient: true }) { }
        }
        progress.Report(new(PublishStage.Done, T("Tamamlandı", "Done"), 1));
        return new PublishResult(deployment.Id, project.PrimaryDomain is { } domain ? "https://" + domain : deployment.Url, scan.Files.Count, uploaded, finished, deployment.Url);

        void ReportUpload() => progress.Report(new(PublishStage.Uploading,
            missing.Count == 0 ? T("Yeni ya da değişmiş dosya yok", "No new or changed files") : T($"Yükleniyor ({Volatile.Read(ref uploaded)}/{missing.Count} dosya)", $"Uploading ({Volatile.Read(ref uploaded)}/{missing.Count} files)"),
            0.15 + 0.75 * Math.Clamp((double)Interlocked.Read(ref sent) / total, 0, 1)));

        Task<JsonElement> PostHashes(string action) =>
            WithJwt(5, j => api.PostAssetsAsync(action, j, () => Json(new { hashes = unique.Keys }), ct), ct);

        Task<JsonElement> WithJwt(int attempts, Func<string, Task<JsonElement>> action, CancellationToken token)
        {
            var used = jwt;
            return Retry.RunAsync(attempts, () => action(used = Volatile.Read(ref jwt)), token, async error =>
            {
                if (!error.IsAuth && error.Code != "8000013") return false;
                await jwtLock.WaitAsync(token);
                try { if (jwt == used) jwt = await api.GetUploadTokenAsync(projectName, token); }
                finally { jwtLock.Release(); }
                return true;
            });
        }
    }

    internal static void CheckFiles(SiteScan scan)
    {
        if (scan.NeedsServerCode)
            throw new UserException(T("Bu klasörde \"functions\" klasörü ya da \"_worker.js\" var. CFPublish şimdilik yalnızca statik siteleri yayınlıyor; sunucu kodu eksik kalmasın diye yayın başlatılmadı.", "This folder contains a \"functions\" folder or a \"_worker.js\" file. CFPublish only publishes static sites for now. Publishing was not started, so that the server code isn't left out."));
        if (scan.Files.Count == 0) throw new UserException(T("Klasörde yayınlanacak dosya yok.", "There are no files to publish in this folder."));
        if (scan.Files.FirstOrDefault(f => f.Size > SiteScanner.MaxFileSize) is { } big)
            throw new UserException(T($"\"{big.RelativePath}\" 25 MiB sınırını aşıyor. Pages bu dosyayı kabul etmez; dosyayı R2'ye koyup oradan bağlantı verebilirsin.", $"\"{big.RelativePath}\" is over the 25 MiB limit. Pages won't accept this file; you can put it in R2 and link to it from there."));
    }

    internal static async Task<IReadOnlyCollection<Asset>> HashAllAsync(SiteScan scan, IProgress<PublishProgress> progress, CancellationToken ct)
    {
        var assets = new ConcurrentBag<Asset>();
        await System.Threading.Tasks.Parallel.ForEachAsync(scan.Files,
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8) },
            async (file, token) =>
            {
                assets.Add(new Asset(file, await SiteScanner.HashAsync(file.FullPath, token)));
                progress.Report(new(PublishStage.Preparing, T($"Dosyalar inceleniyor ({assets.Count}/{scan.Files.Count})", $"Checking files ({assets.Count}/{scan.Files.Count})"), 0.15 * assets.Count / scan.Files.Count));
            });
        return assets;
    }

    private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static List<List<Asset>> MakeBuckets(IEnumerable<Asset> assets)
    {
        var buckets = new List<(List<Asset> Items, long Size)>();
        foreach (var asset in assets.OrderByDescending(a => a.File.Size))
        {
            var i = buckets.FindIndex(b => b.Items.Count < BucketFiles && b.Size + asset.File.Size <= BucketSize);
            if (i < 0) { buckets.Add(([asset], asset.File.Size)); continue; }
            buckets[i].Items.Add(asset);
            buckets[i] = (buckets[i].Items, buckets[i].Size + asset.File.Size);
        }
        return [.. buckets.Select(b => b.Items)];
    }

    internal static int MaxFiles(string jwt)
    {
        try
        {
            var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            if (doc.RootElement.TryGetProperty("max_file_count_allowed", out var max) && max.TryGetInt32(out var n)) return n;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or IndexOutOfRangeException) { }
        return 20_000;
    }

    /// <summary>Dosyaları belleğe toplamadan base64 JSON olarak akıtır.</summary>
    private sealed class AssetContent : HttpContent
    {
        private readonly List<Asset> _assets;
        private readonly Action<long> _sent;

        public AssetContent(List<Asset> assets, Action<long> sent)
        {
            (_assets, _sent) = (assets, sent);
            Headers.ContentType = new("application/json");
        }

        private static byte[] Head(Asset a, bool first) => Encoding.UTF8.GetBytes((first ? "[" : ",") + $"{{\"key\":\"{a.Hash}\",\"value\":\"");
        private static byte[] Tail(Asset a) => Encoding.UTF8.GetBytes($"\",\"metadata\":{{\"contentType\":\"{MimeTypes.For(a.File.RelativePath)}\"}},\"base64\":true}}");

        protected override bool TryComputeLength(out long length)
        {
            length = 1;
            for (var i = 0; i < _assets.Count; i++)
                length += Head(_assets[i], i == 0).Length + (_assets[i].File.Size + 2) / 3 * 4 + Tail(_assets[i]).Length;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            for (var i = 0; i < _assets.Count; i++)
            {
                var asset = _assets[i];
                await stream.WriteAsync(Head(asset, i == 0), ct);
                await Base64FileContent.WriteAsync(asset, stream, _sent, ct);
                await stream.WriteAsync(Tail(asset), ct);
            }
            await stream.WriteAsync("]"u8.ToArray(), ct);
        }

    }
}

/// <summary>Tek dosyayı base64 olarak akıtır ve içeriğin özetle aynı kaldığını doğrular.</summary>
internal sealed class Base64FileContent : HttpContent
{
    private readonly Asset _asset;
    private readonly Action<long> _sent;

    public Base64FileContent(Asset asset, Action<long> sent)
    {
        (_asset, _sent) = (asset, sent);
        Headers.ContentType = new(MimeTypes.For(asset.File.RelativePath));
    }

    protected override bool TryComputeLength(out long length) { length = (_asset.File.Size + 2) / 3 * 4; return true; }
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => WriteAsync(_asset, stream, _sent, CancellationToken.None);
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) => WriteAsync(_asset, stream, _sent, ct);

    public static async Task WriteAsync(Asset asset, Stream stream, Action<long> sent, CancellationToken ct)
    {
        await using var file = SiteScanner.OpenRead(asset.File.FullPath);
        if (file.Length != asset.File.Size) throw Changed(asset);
        var hasher = new SiteScanner.AssetHasher(asset.File.FullPath);
        ReadOnlyMemory<byte> held = default;
        await SiteScanner.CopyAsBase64Async(file, async chunk =>
        {
            hasher.Append(chunk.Span);
            // Son parça, özet doğrulanana kadar bekletilir; değişmiş bir dosyanın isteği hiçbir zaman tamamlanmaz.
            if (!held.IsEmpty) await stream.WriteAsync(held, ct);
            held = chunk.ToArray();
            sent(chunk.Length / 4 * 3);
        }, ct);
        if (hasher.Finish() != asset.Hash) throw Changed(asset);
        if (!held.IsEmpty) await stream.WriteAsync(held, ct);
    }

    private static UserException Changed(Asset a) => new(T($"\"{a.File.RelativePath}\" yayın sırasında değişti. Kaydetme bitince yeniden yayınla.", $"\"{a.File.RelativePath}\" changed while publishing. Publish again once it has finished saving."));
}
