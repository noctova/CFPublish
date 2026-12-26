using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

public sealed record PagesProject(string Name, string ProductionBranch, IReadOnlyList<string> Domains, string LiveDeploymentId)
{
    /// <summary>Varsa özel alan adı, yoksa pages.dev adresi.</summary>
    public string? PrimaryDomain => Domains.FirstOrDefault(d => !d.EndsWith(".pages.dev", StringComparison.OrdinalIgnoreCase)) ?? Domains.FirstOrDefault();
}

public sealed record PagesDeployment(string Id, string Url, string Environment, DateTimeOffset CreatedOn, string Stage, string Status);

public sealed record Endpoints(string Api, Func<string, string, string> S3)
{
    public static Endpoints Default { get; } = new("https://api.cloudflare.com/client/v4",
        (account, jurisdiction) => $"https://{account}{(jurisdiction is "" or "default" ? "" : "." + jurisdiction)}.r2.cloudflarestorage.com");
}

/// <summary>Cloudflare REST API istemcisi. Anahtar yalnızca bellekte ve Authorization başlığında bulunur.</summary>
public sealed class CloudflareApi(string token, string accountId, Endpoints endpoints)
{
    // Yönlendirme kapalı: anahtar başka bir adrese taşınamasın.
    internal static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(20),
    })
    { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "CFPublish" } } };

    private string? _tokenId;

    public string AccountId { get; } = accountId;
    public Endpoints Endpoints { get; } = endpoints;

    /// <summary>Anahtarı doğrular ve kimliğini döndürür (R2'nin S3 erişim kimliği de budur).</summary>
    public async Task<string> VerifyTokenAsync(CancellationToken ct)
    {
        if (_tokenId is not null) return _tokenId;
        JsonElement result;
        try { result = await GetAsync($"/accounts/{AccountId}/tokens/verify", ct); }
        catch (CloudflareException ex) when (!ex.IsTransient)
        {
            // Hesap anahtarı değilse kullanıcı anahtarı olabilir.
            try { result = await GetAsync("/user/tokens/verify", ct); }
            catch (CloudflareException inner) when (!inner.IsTransient)
            {
                throw new UserException(T("Cloudflare bu API anahtarını kabul etmedi. Anahtarı ve Hesap Kimliği'ni kontrol et.", "Cloudflare didn't accept this API token. Check the token and the Account ID."), inner);
            }
        }
        if (Text(result, "status") != "active") throw new UserException(T("Bu API anahtarı etkin değil ya da süresi dolmuş.", "This API token is inactive or has expired."));
        return _tokenId = Text(result, "id");
    }

    public async Task<IReadOnlyList<PagesProject>> ListProjectsAsync(CancellationToken ct)
    {
        var all = new List<PagesProject>();
        for (var page = 1; page <= 100; page++)
        {
            var result = await GetAsync($"/accounts/{AccountId}/pages/projects?page={page}&per_page=10", ct);
            var batch = result.EnumerateArray().Select(ParseProject).ToList();
            all.AddRange(batch);
            if (batch.Count < 10) break;
        }
        return all;
    }

    public async Task<PagesProject> GetProjectAsync(string name, CancellationToken ct) =>
        ParseProject(await GetAsync(ProjectPath(name), ct));

    public async Task<IReadOnlyList<string>> ListBucketsAsync(string jurisdiction, CancellationToken ct)
    {
        var all = new List<string>();
        string? cursor = null;
        do
        {
            var (result, info) = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, Endpoints.Api + $"/accounts/{AccountId}/r2/buckets?per_page=1000" +
                    (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
                if (jurisdiction is not ("" or "default")) request.Headers.Add("cf-r2-jurisdiction", jurisdiction);
                return request;
            }, token, ct);
            all.AddRange(result.GetProperty("buckets").EnumerateArray().Select(b => Text(b, "name")));
            var next = info.ValueKind == JsonValueKind.Object ? Text(info, "cursor") : "";
            cursor = next.Length > 0 && next != cursor ? next : null;
        } while (cursor is not null);
        return all;
    }

    internal Task<JsonElement> GetBucketAsync(string bucket, string path, string jurisdiction, CancellationToken ct) => Retry.RunAsync(3, async () => (await SendAsync(() =>
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Endpoints.Api + $"/accounts/{AccountId}/r2/buckets/{Uri.EscapeDataString(bucket)}{path}");
        if (jurisdiction is not ("" or "default")) request.Headers.Add("cf-r2-jurisdiction", jurisdiction);
        return request;
    }, token, ct)).Result, ct);

    public async Task<IReadOnlyList<PagesDeployment>> ListDeploymentsAsync(string project, CancellationToken ct, int page = 1) =>
        [.. (await GetAsync($"{ProjectPath(project)}/deployments?env=production&page={page}&per_page=10", ct)).EnumerateArray().Select(ParseDeployment)];

    public async Task<PagesDeployment> GetDeploymentAsync(string project, string id, CancellationToken ct) =>
        ParseDeployment(await GetAsync($"{ProjectPath(project)}/deployments/{Uri.EscapeDataString(id)}", ct));

    public async Task<string> GetUploadTokenAsync(string project, CancellationToken ct) =>
        Text(await GetAsync($"{ProjectPath(project)}/upload-token", ct), "jwt");

    public async Task<PagesDeployment> CreateDeploymentAsync(string project, Func<HttpContent> form, CancellationToken ct) =>
        ParseDeployment((await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Endpoints.Api + $"{ProjectPath(project)}/deployments") { Content = form() }, token, ct)).Result);

    internal async Task<JsonElement> PostAssetsAsync(string action, string jwt, Func<HttpContent> body, CancellationToken ct) =>
        (await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Endpoints.Api + "/pages/assets/" + action) { Content = body() }, jwt, ct)).Result;

    /// <param name="bearer">Boşsa API anahtarı kullanılır.</param>
    internal async Task<JsonElement> SendAsync(HttpMethod method, string path, string? bearer, Func<HttpContent> body, CancellationToken ct) =>
        (await SendAsync(() => new HttpRequestMessage(method, Endpoints.Api + path) { Content = body() }, bearer ?? token, ct)).Result;

    internal Task<JsonElement> SendJsonAsync(HttpMethod method, string path, object body, CancellationToken ct) =>
        SendAsync(method, path, null, () => new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json"), ct);

    internal Task<JsonElement> GetAsync(string path, CancellationToken ct) =>
        Retry.RunAsync(3, async () => (await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Endpoints.Api + path), token, ct)).Result, ct);

    private static async Task<(JsonElement Result, JsonElement Info)> SendAsync(Func<HttpRequestMessage> make, string bearer, CancellationToken ct)
    {
        using var request = make();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        // Büyük yüklemeler uzun sürebilir; sınır yalnızca takılan istekleri yakalamak için.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(request.Content is null ? TimeSpan.FromSeconds(60) : TimeSpan.FromMinutes(30));
        try
        {
            using var response = await Http.SendAsync(request, timeout.Token);
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            JsonElement root = default;
            try { root = JsonDocument.Parse(text).RootElement; } catch (JsonException) { }
            if (root.ValueKind != JsonValueKind.Object)
                throw new CloudflareException(response.IsSuccessStatusCode ? HttpStatusCode.BadGateway : response.StatusCode, "",
                    T($"Cloudflare beklenmeyen bir yanıt verdi (HTTP {(int)response.StatusCode}).", $"Cloudflare returned an unexpected response (HTTP {(int)response.StatusCode})."));
            if (!response.IsSuccessStatusCode || !root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True)
                throw ToError(response.StatusCode, root);
            return (root.TryGetProperty("result", out var result) ? result : default,
                root.TryGetProperty("result_info", out var info) ? info : default);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(); }
    }

    private static CloudflareException ToError(HttpStatusCode status, JsonElement root)
    {
        string code = "", message = "";
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            code = Text(errors[0], "code");
            message = Text(errors[0], "message");
        }
        var detail = message.Length > 0 ? T($" Cloudflare'in açıklaması: {message}{(code.Length > 0 ? $" ({code})" : "")}", $" Cloudflare's explanation: {message}{(code.Length > 0 ? $" ({code})" : "")}") : "";
        return new CloudflareException(status, code, status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                T("Anahtarın bu işlem için izni yok. Gereken izinler: Pages Write, Workers Scripts Write ve Workers R2 Storage Write.", "The token doesn't have permission for this. It needs: Pages Write, Workers Scripts Write and Workers R2 Storage Write.") + detail,
            HttpStatusCode.NotFound => T("Cloudflare bunu bulamadı. Ayarlardaki Hesap Kimliği'ni ve adları kontrol et.", "Cloudflare couldn't find this. Check the Account ID in Settings and the names.") + detail,
            HttpStatusCode.TooManyRequests => T("Cloudflare istek sınırına ulaşıldı. Birkaç dakika sonra yeniden dene.", "Cloudflare's request limit was reached. Try again in a few minutes."),
            _ => T($"Cloudflare işlemi kabul etmedi (HTTP {(int)status}).", $"Cloudflare rejected the request (HTTP {(int)status}).") + detail,
        });
    }

    private string ProjectPath(string name) => $"/accounts/{AccountId}/pages/projects/{Uri.EscapeDataString(name)}";

    private static PagesProject ParseProject(JsonElement p) => new(Text(p, "name"),
        Text(p, "production_branch") is { Length: > 0 } b ? b : "main",
        p.TryGetProperty("domains", out var d) && d.ValueKind == JsonValueKind.Array ? [.. d.EnumerateArray().Select(x => x.GetString() ?? "")] : [],
        p.TryGetProperty("canonical_deployment", out var c) ? Text(c, "id") : "");

    private static PagesDeployment ParseDeployment(JsonElement d)
    {
        var stage = d.TryGetProperty("latest_stage", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        DateTimeOffset.TryParse(Text(d, "created_on"), System.Globalization.CultureInfo.InvariantCulture, out var created);
        return new(Text(d, "id"), Text(d, "url"), Text(d, "environment"), created,
            stage.ValueKind == JsonValueKind.Object ? Text(stage, "name") : "", stage.ValueKind == JsonValueKind.Object ? Text(stage, "status") : "");
    }

    internal static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Number => v.GetRawText(), _ => "" } : "";
}
