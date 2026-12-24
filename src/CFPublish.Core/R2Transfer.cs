using static CFPublish.Core.Lang;

namespace CFPublish.Core;

/// <summary>Bir R2 dosyasını baştan sona okur. Bağlantı koparsa kaldığı yerden sürdürür; dosya bu sırada değişirse durur.</summary>
public sealed class R2Reader(R2Client client, string key) : IAsyncDisposable, IDisposable
{
    private HttpResponseMessage? _response;
    private Stream? _body;
    private R2Head? _head;
    private long _opened = -1;

    public long Position { get; private set; }

    public void Seek(long position) => Position = position;

    /// <returns>Okunan bayt sayısı; dosya eksiksiz bittiyse 0.</returns>
    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (buffer.Length == 0) return 0;
        for (var attempt = 1; ; attempt++)
        {
            if (_head is not null && Position >= _head.Size) { Dispose(); return 0; }
            try
            {
                if (_body is null || _opened != Position)
                {
                    Dispose();
                    (_response, _body, var head) = await client.OpenAsync(key, Position, _head?.ETag, ct);
                    _head ??= head;
                    if (head.Size != _head.Size) throw new UserException(T($"Dosya indirilirken değişti: {key}", $"The file changed while it was being downloaded: {key}"));
                    _opened = Position;
                    if (Position >= _head.Size) continue;
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                int n;
                try { n = await _body.ReadAsync(buffer, timeout.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(); }
                if (n == 0) throw new HttpRequestException(T("Bağlantı erken kapandı.", "The connection closed early."));
                _opened = Position += n;
                return n;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && attempt < 5 && ex is HttpRequestException or TimeoutException or IOException)
            {
                Dispose();
            }
            catch (IOException ex) when (!ct.IsCancellationRequested) { Dispose(); throw new HttpRequestException(T("Bağlantı koptu.", "The connection was lost."), ex); }
            await Task.Delay(Retry.BaseDelay * Math.Pow(2, attempt - 1), ct);
        }
    }

    public void Dispose() { _body?.Dispose(); _response?.Dispose(); (_body, _response, _opened) = (null, null, -1); }
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

/// <param name="RelativePath">Hedef klasöre göre, Windows'ta geçerli hâle getirilmiş yol.</param>
public sealed record DownloadItem(string Key, string RelativePath, long Size, DateTimeOffset? Modified, bool IsFolder);

public static class DownloadPlanner
{
    /// <summary>
    /// Seçilen dosya ve klasörleri (sonu / olanlar) indirilecek yollara çevirir. Klasörler içindekilerden önce gelir.
    /// R2 adları her şeyi içerebilir; ".." gibi parçalar hedef klasörün dışına çıkamaz, aynı ada düşenler numaralanır.
    /// </summary>
    public static async Task<IReadOnlyList<DownloadItem>> PlanAsync(R2Client client, IEnumerable<R2Object> files, IEnumerable<string> folders, string prefix, CancellationToken ct)
    {
        var objects = files.ToList();
        var chosen = folders.ToList();
        foreach (var folder in chosen) objects.AddRange(await client.ListAllAsync(folder, ct));
        return Plan(objects, chosen, prefix);
    }

    internal static IReadOnlyList<DownloadItem> Plan(IEnumerable<R2Object> objects, IEnumerable<string> folders, string prefix)
    {
        var items = new List<DownloadItem>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var made = new Dictionary<string, string>(StringComparer.Ordinal) { [prefix] = "" };
        foreach (var folder in folders) Folder(folder);
        foreach (var o in objects.DistinctBy(o => o.Key))
        {
            if (!o.Key.StartsWith(prefix, StringComparison.Ordinal) || o.Key.Length == prefix.Length) continue;
            // Sonu / olan nesneler, boş klasörleri göstermek için konan işaretlerdir.
            if (o.Key.EndsWith('/') && o.Size == 0) { Folder(o.Key); continue; }
            var cut = o.Key.TrimEnd('/').LastIndexOf('/') + 1;
            if (cut < prefix.Length) cut = prefix.Length;
            items.Add(new(o.Key, Unique(Folder(o.Key[..cut]), o.Key[cut..].TrimEnd('/')), o.Size, o.LastModified, false));
        }
        return items;

        string Folder(string key)
        {
            if (made.TryGetValue(key, out var path)) return path;
            var cut = key[..^1].LastIndexOf('/') + 1;
            var parent = cut <= prefix.Length ? "" : Folder(key[..cut]);
            path = Unique(parent, key[Math.Max(cut, prefix.Length)..^1]);
            items.Add(new(key, path, 0, null, true));
            return made[key] = path;
        }

        string Unique(string parent, string name)
        {
            name = SafeName(name);
            var (stem, extension) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
            var path = Path.Combine(parent, name);
            for (var i = 2; !used.Add(path); i++) path = Path.Combine(parent, $"{stem} ({i}){extension}");
            return path;
        }
    }

    private static readonly HashSet<char> Invalid = [.. Path.GetInvalidFileNameChars()];

    internal static string SafeName(string name)
    {
        name = string.Concat(name.Select(c => Invalid.Contains(c) ? '_' : c));
        // Windows sondaki nokta ve boşlukları sessizce atar.
        var trimmed = name.TrimEnd('.', ' ');
        name = trimmed + new string('_', name.Length - trimmed.Length);
        if (name.Length == 0) return "_";
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && stem.Length == 4 && "0123456789¹²³".Contains(stem[3]));
        return reserved ? "_" + name : name;
    }
}

public sealed record MoveItem(string Source, string Target, long Size);

public static class MovePlanner
{
    /// <summary>Seçilenlerin "target" klasöründeki yeni adları. Zaten orada olanlar atlanır.</summary>
    public static async Task<IReadOnlyList<MoveItem>> PlanAsync(R2Client client, IEnumerable<R2Object> files, IEnumerable<string> folders, string target, CancellationToken ct)
    {
        var chosen = folders.ToList();
        if (chosen.FirstOrDefault(f => target.StartsWith(f, StringComparison.Ordinal)) is { } self) throw new UserException(T($"\"{self.TrimEnd('/')}\" klasörü kendi içine taşınamaz.", $"The folder \"{self.TrimEnd('/')}\" can't be moved into itself."));
        var items = files.Select(f => new MoveItem(f.Key, target + f.Key[(f.Key.TrimEnd('/').LastIndexOf('/') + 1)..], f.Size)).ToList();
        foreach (var folder in chosen)
        {
            var parent = folder[..^1].LastIndexOf('/') + 1;
            items.AddRange((await client.ListAllAsync(folder, ct)).Select(o => new MoveItem(o.Key, target + o.Key[parent..], o.Size)));
        }
        items = [.. items.DistinctBy(i => i.Source).Where(i => i.Source != i.Target)];
        if (items.GroupBy(i => i.Target).FirstOrDefault(g => g.Count() > 1) is { } same) throw new UserException(T($"İki dosya aynı ada taşınırdı: {same.Key}", $"Two files would end up with the same name: {same.Key}"));
        return items;
    }
}
