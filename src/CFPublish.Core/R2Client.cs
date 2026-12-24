using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

public sealed record R2Object(string Key, long Size, DateTimeOffset LastModified);
public sealed record R2Page(IReadOnlyList<string> Folders, IReadOnlyList<R2Object> Objects, string? Next);
/// <param name="ETag">Tırnaksız içerik etiketi.</param>
public sealed record R2Head(long Size, string ETag);
public sealed record UploadItem(string FilePath, string Key, long Size);

/// <summary>R2'nin S3 uyumlu arayüzü. Erişim kimliği anahtarın kimliği, gizli anahtar ise değerinin SHA-256 özetidir.</summary>
public sealed class R2Client(CloudflareApi api, string token, string bucket, string jurisdiction)
{
    /// <summary>Tek istekle kopyalanabilecek en büyük dosya (R2 sınırı 5 GB'ın biraz altı).</summary>
    public const long MaxCopy = 4_900_000_000;

    // Dosyalar bucket'ta durduğu gibi inmeli; sıkıştırılmış saklanan bir dosya kendiliğinden açılmasın.
    private static readonly HttpClient Raw = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(20),
    })
    { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "CFPublish" } } };

    private const int MinPart = 16 * 1024 * 1024;
    private readonly string _endpoint = api.Endpoints.S3(api.AccountId, jurisdiction);
    private readonly string _secret = SigV4.Hash(Encoding.UTF8.GetBytes(token));
    private readonly SemaphoreSlim _slots = new(4);

    public async Task<R2Page> ListAsync(string prefix, string? continuation, bool recursive, CancellationToken ct)
    {
        var query = new Dictionary<string, string> { ["list-type"] = "2", ["max-keys"] = "1000", ["prefix"] = prefix };
        if (!recursive) query["delimiter"] = "/";
        if (continuation is not null) query["continuation-token"] = continuation;
        using var response = await SendAsync(HttpMethod.Get, "", query, null, null, null, ct);
        var root = Parse(await response.Content.ReadAsStringAsync(ct));
        return new R2Page(
            [.. Children(root, "CommonPrefixes").Select(p => Value(p, "Prefix"))],
            [.. Children(root, "Contents").Select(o => new R2Object(Value(o, "Key"),
                long.Parse(Value(o, "Size"), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(Value(o, "LastModified"), CultureInfo.InvariantCulture)))],
            Value(root, "IsTruncated") == "true" ? Value(root, "NextContinuationToken") : null);
    }

    public async Task<IReadOnlyList<R2Object>> ListAllAsync(string prefix, CancellationToken ct)
    {
        var all = new List<R2Object>();
        string? next = null;
        do
        {
            var page = await ListAsync(prefix, next, true, ct);
            all.AddRange(page.Objects);
            next = page.Next;
        } while (next is not null);
        return all;
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken ct) => await HeadAsync(key, ct) is not null;

    /// <summary>Dosyanın boyutu ve etiketi; dosya yoksa null.</summary>
    public async Task<R2Head?> HeadAsync(string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        try
        {
            using var response = await SendAsync(HttpMethod.Head, key, [], null, null, null, ct);
            return new(response.Content.Headers.ContentLength ?? throw new UserException(T($"R2 dosyanın boyutunu bildirmedi: {key}", $"R2 didn't report the file's size: {key}")), Tag(response));
        }
        catch (CloudflareException ex) when (ex.Status == HttpStatusCode.NotFound) { return null; }
    }

    private static string Tag(HttpResponseMessage response) => response.Headers.TryGetValues("ETag", out var tag) ? Bare(tag.First()) : "";
    private static string Bare(string tag) => (tag.StartsWith("W/", StringComparison.Ordinal) ? tag[2..] : tag).Trim('"');

    /// <summary>Dosyanın "offset"ten sonrasını akış olarak açar. "etag" verilirse dosya değişmişse hata verir.</summary>
    internal async Task<(HttpResponseMessage Response, Stream Body, R2Head Head)> OpenAsync(string key, long offset, string? etag, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var headers = new Dictionary<string, string>();
        if (offset > 0) headers["range"] = $"bytes={offset}-";
        if (etag is { Length: > 0 }) headers["if-match"] = $"\"{etag}\"";
        var response = await SendAsync(HttpMethod.Get, key, [], null, null, null, ct, headers);
        try
        {
            if (offset > 0 && response.StatusCode != HttpStatusCode.PartialContent) throw new UserException(T($"R2 indirmeyi kaldığı yerden sürdürmedi: {key}", $"R2 didn't resume the download where it stopped: {key}"));
            var rest = response.Content.Headers.ContentLength ?? throw new UserException(T($"R2 dosyanın boyutunu bildirmedi: {key}", $"R2 didn't report the file's size: {key}"));
            return (response, await response.Content.ReadAsStreamAsync(ct), new(offset + rest, Tag(response)));
        }
        catch { response.Dispose(); throw; }
    }

    /// <summary>
    /// Önce geçici bir dosyaya indirir; asıl ad ancak dosya eksiksiz inince oluşur. "overwrite" değilse var olan dosyaya dokunmaz.
    /// </summary>
    public async Task DownloadAsync(string key, string target, bool overwrite, DateTimeOffset? modified, Action<long> received, CancellationToken ct)
    {
        var temp = $"{target}.{Guid.NewGuid().ToString("N")[..8]}.indiriliyor";
        long total = 0;
        try
        {
            await using (var reader = new R2Reader(this, key))
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 17, FileOptions.Asynchronous))
            {
                var buffer = new byte[1 << 17];
                for (int n; (n = await reader.ReadAsync(buffer, ct)) > 0;)
                {
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                    total += n;
                    received(n);
                }
            }
            if (modified is { } date) File.SetLastWriteTimeUtc(temp, date.UtcDateTime);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite);
        }
        catch
        {
            if (total > 0) received(-total);
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Sunucuda kopyalar ve kopyanın eksiksiz olduğunu doğrular. "overwrite" değilse hedefteki dosyaya dokunmaz.</summary>
    /// <returns>Kopyalanan kaynağın o anki hâli.</returns>
    public async Task<R2Head> CopyAsync(string source, string target, bool overwrite, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        if (source == target) throw new UserException(T("Dosya zaten burada.", "The file is already here."));
        if (Encoding.UTF8.GetByteCount(target) > 1024) throw new UserException(T($"Dosya yolu R2 için çok uzun: {target}", $"The file path is too long for R2: {target}"));
        var head = await HeadAsync(source, ct) ?? throw new UserException(T($"Dosya artık yok: {source}", $"The file no longer exists: {source}"));
        if (head.Size > MaxCopy) throw new UserException(T($"5 GB'a yakın ya da daha büyük dosyalar R2 içinde kopyalanamaz ve taşınamaz: {source}", $"Files close to or over 5 GB can't be copied or moved inside R2: {source}"));
        var headers = new Dictionary<string, string>
        {
            ["x-amz-copy-source"] = "/" + SigV4.Encode(bucket) + "/" + SigV4.EncodePath(source),
            ["x-amz-copy-source-if-match"] = $"\"{head.ETag}\"",
            ["x-amz-metadata-directive"] = "COPY",
        };
        if (!overwrite) headers["cf-copy-destination-if-none-match"] = "*";
        string tag;
        using (var response = await SendAsync(HttpMethod.Put, target, [], [], null, null, ct, headers))
        {
            // S3, kopyalama hatasını 200 koduyla da bildirebilir.
            var answer = Parse(await response.Content.ReadAsStringAsync(ct));
            if (answer.Name.LocalName == "Error") throw ToError(HttpStatusCode.InternalServerError, answer);
            tag = Bare(Value(answer, "ETag"));
        }
        var copy = await HeadAsync(target, ct);
        if (copy is null || copy.Size != head.Size || tag.Length == 0 || copy.ETag != tag)
            throw new UserException(T($"Kopya doğrulanamadı: {target}. Asıl dosya yerinde duruyor.", $"The copy couldn't be verified: {target}. The original file is still in place."));
        return head;
    }

    /// <summary>R2'de taşıma yoktur: kopyalar, kopyayı doğrular, asıl dosya bu sırada değişmediyse siler.</summary>
    public async Task MoveAsync(string source, string target, bool overwrite, CancellationToken ct)
    {
        var copied = await CopyAsync(source, target, overwrite, ct);
        if (await HeadAsync(source, ct) != copied) throw new UserException(T($"Dosya taşınırken değişti, asıl dosya silinmedi: {source}", $"The file changed while it was being moved, so the original was not deleted: {source}"));
        await DeleteAsync(source, ct);
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        // Boş anahtar bucket'ın kendisine istek göndermek olurdu.
        ArgumentException.ThrowIfNullOrEmpty(key);
        using var _ = await SendAsync(HttpMethod.Delete, key, [], null, null, null, ct);
    }

    public async Task UploadAsync(UploadItem item, Action<long> sent, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(item.Key);
        if (Encoding.UTF8.GetByteCount(item.Key) > 1024) throw new UserException(T($"Dosya yolu R2 için çok uzun: {item.Key}", $"The file path is too long for R2: {item.Key}"));
        // Yükleme bitene kadar dosyaya yazılmasını engeller; parçalar tutarlı kalır.
        await using var file = new FileStream(item.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous);
        var size = file.Length;
        var type = MimeTypes.For(item.Key);
        if (size <= MinPart)
        {
            await PutChunk(0, (int)size, [], type);
            return;
        }

        var partSize = (int)Math.Max(MinPart, (size / 10_000 / 1048576 + 1) * 1048576);
        var count = (int)((size + partSize - 1) / partSize);
        string uploadId;
        using (var created = await SendAsync(HttpMethod.Post, item.Key, new() { ["uploads"] = "" }, [], type, null, ct))
            uploadId = Value(Parse(await created.Content.ReadAsStringAsync(ct)), "UploadId");
        try
        {
            var tags = new string[count];
            await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (i, _) =>
                tags[i] = await PutChunk((long)i * partSize, (int)Math.Min(partSize, size - (long)i * partSize),
                    new() { ["partNumber"] = (i + 1).ToString(CultureInfo.InvariantCulture), ["uploadId"] = uploadId }, null));
            var xml = new XElement("CompleteMultipartUpload", tags.Select((t, i) =>
                new XElement("Part", new XElement("PartNumber", i + 1), new XElement("ETag", t)))).ToString(SaveOptions.DisableFormatting);
            using var done = await SendAsync(HttpMethod.Post, item.Key, new() { ["uploadId"] = uploadId }, Encoding.UTF8.GetBytes(xml), "application/xml", null, ct);
            // S3, birleştirme hatasını 200 koduyla da bildirebilir.
            var answer = Parse(await done.Content.ReadAsStringAsync(ct));
            if (answer.Name.LocalName == "Error") throw ToError(HttpStatusCode.InternalServerError, answer);
        }
        catch
        {
            try { using var _ = await SendAsync(HttpMethod.Delete, item.Key, new() { ["uploadId"] = uploadId }, null, null, null, CancellationToken.None); }
            catch (Exception ex) when (ex is UserException or HttpRequestException or TimeoutException) { }
            throw;
        }

        async Task<string> PutChunk(long offset, int length, Dictionary<string, string> query, string? contentType)
        {
            await _slots.WaitAsync(ct);
            try
            {
                var buffer = new byte[length];
                for (var read = 0; read < length;)
                {
                    var n = await RandomAccess.ReadAsync(file.SafeFileHandle, buffer.AsMemory(read), offset + read, ct);
                    if (n == 0) throw new EndOfStreamException(item.FilePath);
                    read += n;
                }
                using var response = await SendAsync(HttpMethod.Put, item.Key, query, buffer, contentType, sent, ct);
                return response.Headers.TryGetValues("ETag", out var tag) ? tag.First() : "";
            }
            finally { _slots.Release(); }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string key, Dictionary<string, string> query, byte[]? body, string? contentType, Action<long>? sent, CancellationToken ct, Dictionary<string, string>? extra = null)
    {
        var accessKey = await api.VerifyTokenAsync(ct);
        var path = "/" + SigV4.Encode(bucket) + (key.Length > 0 ? "/" + SigV4.EncodePath(key) : "");
        var queryText = SigV4.Query(query);
        var payloadHash = SigV4.Hash(body ?? []);

        return await Retry.RunAsync(4, async () =>
        {
            // Yol imzalandığı gibi gitmeli; ".." içeren bir ad başka bir nesneye dönüşmemeli.
            var uri = new Uri(_endpoint + path + (queryText.Length > 0 ? "?" + queryText : ""), new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            var now = DateTimeOffset.UtcNow;
            var headers = new Dictionary<string, string>
            {
                ["host"] = uri.Authority, ["x-amz-content-sha256"] = payloadHash, ["x-amz-date"] = SigV4.Stamp(now),
            };
            if (contentType is not null) headers["content-type"] = contentType;
            using var request = new HttpRequestMessage(method, uri);
            foreach (var (name, value) in extra ?? []) { headers[name] = value; request.Headers.TryAddWithoutValidation(name, value); }
            request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
            request.Headers.TryAddWithoutValidation("x-amz-date", headers["x-amz-date"]);
            request.Headers.TryAddWithoutValidation("Authorization",
                SigV4.Authorization(method.Method, path, queryText, headers, payloadHash, accessKey, _secret, "auto", now));
            long reported = 0;
            if (body is not null)
            {
                request.Content = new ProgressContent(body, n => { reported += n; sent?.Invoke(n); });
                if (contentType is not null) request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(body is { Length: > 0 } ? TimeSpan.FromMinutes(30) : method == HttpMethod.Put ? TimeSpan.FromMinutes(15) : TimeSpan.FromSeconds(60));
            try
            {
                var response = await Raw.SendAsync(request, method == HttpMethod.Get && key.Length > 0 ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, timeout.Token);
                if (response.IsSuccessStatusCode) return response;
                using (response)
                {
                    XElement? error = null;
                    try { error = Parse(await response.Content.ReadAsStringAsync(timeout.Token)); } catch (UserException) { }
                    throw ToError(response.StatusCode, error);
                }
            }
            catch (Exception ex)
            {
                if (reported > 0) sent?.Invoke(-reported);
                if (ex is OperationCanceledException && !ct.IsCancellationRequested) throw new TimeoutException();
                throw;
            }
        }, ct);
    }

    private static CloudflareException ToError(HttpStatusCode status, XElement? error)
    {
        var code = error is null ? "" : Value(error, "Code");
        var message = error is null ? "" : Value(error, "Message");
        return new CloudflareException(status, code, code switch
        {
            "RequestTimeTooSkewed" => T("Bilgisayarının saati yanlış görünüyor. Windows saatini eşitleyip yeniden dene.", "Your computer's clock looks wrong. Sync the Windows clock and try again."),
            "PreconditionFailed" => T("Dosya bu sırada değişti ya da hedefte aynı adlı bir dosya oluştu. Bu dosyaya dokunulmadı.", "The file changed in the meantime, or a file with the same name appeared at the destination. This file was not touched."),
            _ when status == HttpStatusCode.PreconditionFailed => T("Dosya bu sırada değişti. Listeyi yenileyip yeniden dene.", "The file changed in the meantime. Refresh the list and try again."),
            "NoSuchKey" => T("Dosya artık R2'de yok. Listeyi yenile.", "The file is no longer in R2. Refresh the list."),
            "NoSuchBucket" => T("Bu bucket bulunamadı. Ayarlardaki bucket adını ve veri bölgesini kontrol et.", "This bucket wasn't found. Check the bucket name and the data location in Settings."),
            "AccessDenied" or "SignatureDoesNotMatch" or "InvalidAccessKeyId" or "Unauthorized" => T("Anahtarın bu bucket için izni yok. Anahtarda Workers R2 Storage: Edit izni olmalı.", "The token doesn't have permission for this bucket. It needs the Workers R2 Storage: Edit permission."),
            _ when status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => T("Anahtarın bu bucket için izni yok. Anahtarda Workers R2 Storage: Edit izni olmalı.", "The token doesn't have permission for this bucket. It needs the Workers R2 Storage: Edit permission."),
            _ => T($"R2 işlemi kabul etmedi (HTTP {(int)status}).", $"R2 rejected the request (HTTP {(int)status}).") + (message.Length > 0 ? T($" R2'nin açıklaması: {message} ({code})", $" R2's explanation: {message} ({code})") : ""),
        });
    }

    private static XElement Parse(string xml)
    {
        try { return XElement.Parse(xml); }
        catch (XmlException ex) { throw new UserException(T("R2 beklenmeyen bir yanıt verdi.", "R2 returned an unexpected response."), ex); }
    }

    private static IEnumerable<XElement> Children(XElement e, string name) => e.Elements().Where(x => x.Name.LocalName == name);
    private static string Value(XElement e, string name) => Children(e, name).FirstOrDefault()?.Value ?? "";

    private sealed class ProgressContent(byte[] data, Action<long> sent) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = data.Length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            for (var i = 0; i < data.Length; i += 65536)
            {
                var n = Math.Min(65536, data.Length - i);
                await stream.WriteAsync(data.AsMemory(i, n), ct);
                sent(n);
            }
        }
    }
}

public static class UploadPlanner
{
    /// <summary>Bırakılan dosya ve klasörleri, hedef klasör altındaki R2 adlarına çevirir.</summary>
    public static IReadOnlyList<UploadItem> Plan(IEnumerable<string> paths, string prefix)
    {
        var items = new List<UploadItem>();
        foreach (var path in paths)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (File.Exists(full)) { items.Add(new(full, prefix + Path.GetFileName(full), new FileInfo(full).Length)); continue; }
            if (!Directory.Exists(full)) throw new UserException(T($"Bulunamadı: {full}", $"Not found: {full}"));
            var name = Path.GetFileName(full);
            if (name.Length == 0) throw new UserException(T("Bir sürücünün tamamı yüklenemez. İçinden dosya ya da klasör seç.", "A whole drive can't be uploaded. Choose files or folders inside it."));
            Walk(new DirectoryInfo(full), prefix + name + "/");
        }
        return items;

        void Walk(DirectoryInfo dir, string at)
        {
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is not null) continue;
                if (entry is DirectoryInfo d) Walk(d, at + d.Name + "/");
                else items.Add(new(entry.FullName, at + entry.Name, ((FileInfo)entry).Length));
            }
        }
    }
}
