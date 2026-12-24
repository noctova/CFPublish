using System.Globalization;
using System.Text.Json;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

/// <param name="Path">Kaynağın kendi içindeki yolu; klasörlerde ListAsync'e geri verilir.</param>
public sealed record BrowseEntry(string Name, string Path, bool IsFolder, long? Size, DateTimeOffset? Date, string? Note = null, bool CanOpen = true, string? Url = null);
public sealed record BrowsePage(IReadOnlyList<BrowseEntry> Entries, string? Next = null);

/// <summary>Gezginin gösterebildiği bir yer. Kök her zaman boş yoldur.</summary>
public interface IBrowseSource
{
    Task<BrowsePage> ListAsync(string path, string? continuation, CancellationToken ct);
    /// <summary>Bir üst klasör; kökteyken null.</summary>
    string? Parent(string path);
    IReadOnlyList<(string Text, string Path)> Crumbs(string path);
    /// <summary>Elle yazılan adresi yola çevirir; desteklenmiyorsa null.</summary>
    string? Resolve(string typed);
}

/// <summary>Geri ve ileri için gezinti geçmişi.</summary>
public sealed class NavHistory(string start)
{
    private readonly List<string> _items = [start];
    private int _at;
    public string Current => _items[_at];
    public bool CanBack => _at > 0;
    public bool CanForward => _at < _items.Count - 1;
    public void Go(string path)
    {
        if (path == Current) return;
        _items.RemoveRange(_at + 1, _items.Count - _at - 1);
        _items.Add(path);
        _at++;
    }
    public void Back() { if (CanBack) _at--; }
    public void Forward() { if (CanForward) _at++; }
}

internal static class BrowseOrder
{
    // "2" < "10": Windows Gezgini gibi sayıya göre sıralar.
    private static CompareInfo Compare => Lang.Culture.CompareInfo;
    public static List<BrowseEntry> Sort(IEnumerable<BrowseEntry> entries)
    {
        var list = entries.ToList();
        list.Sort((a, b) => a.IsFolder != b.IsFolder ? (a.IsFolder ? -1 : 1) : Compare.Compare(a.Name, b.Name, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering));
        return list;
    }

    public static IReadOnlyList<(string, string)> SlashCrumbs(string rootText, string rootPath, string rest)
    {
        var crumbs = new List<(string, string)> { (rootText, rootPath) };
        var at = rootPath;
        foreach (var part in rest.Split('/').SkipLast(1)) { at += part + "/"; crumbs.Add((part.Length == 0 ? T("(adsız)", "(unnamed)") : part, at)); }
        return crumbs;
    }
}

public sealed class LocalSource : IBrowseSource
{
    public Task<BrowsePage> ListAsync(string path, string? continuation, CancellationToken ct) => Task.Run(() =>
    {
        if (path.Length == 0)
            return new BrowsePage([.. DriveInfo.GetDrives().Select(Drive).OfType<BrowseEntry>()]);
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) throw new UserException(T($"Klasör bulunamadı: {path}", $"Folder not found: {path}"));
        var entries = new List<BrowseEntry>();
        try
        {
            foreach (var e in dir.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (e.Attributes.HasFlag(FileAttributes.Hidden | FileAttributes.System)) continue;
                entries.Add(new(e.Name, e.FullName, e is DirectoryInfo, e is FileInfo f && f.Exists ? f.Length : null, e.LastWriteTime));
            }
        }
        catch (UnauthorizedAccessException ex) { throw new UserException(T("Bu klasörü açma iznin yok.", "You don't have permission to open this folder."), ex); }
        return new BrowsePage(BrowseOrder.Sort(entries));
    }, ct);

    private static BrowseEntry? Drive(DriveInfo d)
    {
        try
        {
            if (!d.IsReady) return null;
            var letter = d.Name.TrimEnd('\\');
            return new(d.VolumeLabel.Length > 0 ? $"{d.VolumeLabel} ({letter})" : T($"Yerel disk ({letter})", $"Local disk ({letter})"), d.Name, true, null, null, T($"{N((long)(d.AvailableFreeSpace / 1073741824.0))} GB boş", $"{N((long)(d.AvailableFreeSpace / 1073741824.0))} GB free"));
        }
        // Sürücü tam bu sırada çıkarılmış ya da kilitli olabilir.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public string? Parent(string path) => path.Length == 0 ? null : Path.GetDirectoryName(path) ?? "";

    public IReadOnlyList<(string Text, string Path)> Crumbs(string path)
    {
        var crumbs = new List<(string, string)>();
        for (string? p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            crumbs.Insert(0, (Path.GetFileName(p) is { Length: > 0 } n ? n : p.TrimEnd('\\'), p));
        crumbs.Insert(0, (T("Bu bilgisayar", "This PC"), ""));
        return crumbs;
    }

    public string? Resolve(string typed)
    {
        typed = Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"'));
        if (typed.Length == 0) return "";
        if (typed.Length == 2 && typed[1] == ':') typed += "\\";
        if (!Path.IsPathFullyQualified(typed)) throw new UserException(T("Tam bir klasör yolu yaz, örneğin D:\\Belgeler.", "Type a full folder path, for example D:\\Documents."));
        var full = Path.GetFullPath(typed);
        if (File.Exists(full)) return Path.GetDirectoryName(full);
        if (!Directory.Exists(full)) throw new UserException(T($"Klasör bulunamadı: {full}", $"Folder not found: {full}"));
        return Path.GetPathRoot(full) == full ? full : Path.TrimEndingDirectorySeparator(full);
    }
}

public sealed class R2Source(Func<R2Client> client, string bucket) : IBrowseSource
{
    public async Task<BrowsePage> ListAsync(string path, string? continuation, CancellationToken ct)
    {
        var page = await client().ListAsync(path, continuation, false, ct);
        return new([
            .. page.Folders.Select(f => new BrowseEntry(f[path.Length..^1] is { Length: > 0 } n ? n : T("(adsız)", "(unnamed)"), f, true, null, null)),
            .. page.Objects.Select(o => new BrowseEntry(o.Key.Length == path.Length ? T("(klasör işareti)", "(folder marker)") : o.Key[path.Length..], o.Key, false, o.Size, o.LastModified, CanOpen: false))], page.Next);
    }

    public string? Parent(string path) => path.Length == 0 ? null : path[..(path[..^1].LastIndexOf('/') + 1)];
    public IReadOnlyList<(string Text, string Path)> Crumbs(string path) => BrowseOrder.SlashCrumbs(bucket, "", path);
    public string? Resolve(string typed) => typed.Trim().Replace('\\', '/').Trim('/') is { Length: > 0 } p ? p + "/" : "";
}

public sealed record PublishedFile(string Path, long Size);
public sealed record PublishRecord(string DeploymentId, string AccountId, string Project, DateTimeOffset Date, string Url, IReadOnlyList<PublishedFile> Files);

/// <summary>
/// Cloudflare'in belgelenmiş API'si bir yayının dosyalarını listelemez. Bu yüzden CFPublish,
/// kendi yaptığı her yayının dosya adlarını ve boyutlarını bu bilgisayarda saklar.
/// </summary>
public sealed class PublishRecords(string directory)
{
    private const int Keep = 50;
    private string FileFor(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
        ? Path.Combine(directory, id + ".json") : throw new ArgumentException("Geçersiz yayın kimliği", nameof(id));

    public void Save(PublishRecord record)
    {
        Directory.CreateDirectory(directory);
        var path = FileFor(record.DeploymentId);
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(record));
        File.Move(path + ".tmp", path, true);
        foreach (var old in new DirectoryInfo(directory).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(Keep)) old.Delete();
    }

    public PublishRecord? Load(string id)
    {
        try { return JsonSerializer.Deserialize<PublishRecord>(File.ReadAllBytes(FileFor(id))); }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException) { return null; }
    }
}

/// <summary>Kökte yayınları, bir yayının içinde ise CFPublish'in o yayın için tuttuğu dosya kaydını gösterir.</summary>
public sealed class SiteSource(Func<ISite> getSite, string project, PublishRecords records) : IBrowseSource
{
    private readonly Dictionary<string, string> _titles = [];
    private string _live = "";
    private bool _keepsOldUrls;

    public async Task<BrowsePage> ListAsync(string path, string? continuation, CancellationToken ct)
    {
        if (path.Length > 0) return new(await Task.Run(() => Files(path), ct));
        var page = continuation is null ? 1 : int.Parse(continuation, CultureInfo.InvariantCulture);
        var site = getSite();
        _keepsOldUrls = site.KeepsOldUrls;
        var live = _live = await site.LiveDeploymentIdAsync(ct);
        var list = await site.ListDeploymentsAsync(page, ct);
        var entries = list.Select(d =>
        {
            var title = d.CreatedOn.ToLocalTime().ToString("d MMMM yyyy HH:mm", Culture);
            _titles[d.Id] = title;
            var has = records.Load(d.Id) is not null;
            var state = d.Id == live ? T("Şu an yayında", "Live now") : d.Status is "failure" ? T("Başarısız", "Failed") : null;
            var note = string.Join(", ", new[] { state, has ? null : T("dosya listesi yok", "no file list") }.Where(x => x is not null));
            return new BrowseEntry(title, d.Id + "/", true, null, null, note, has, d.Url);
        }).ToList();
        return new(entries, list.Count == 10 ? (page + 1).ToString(CultureInfo.InvariantCulture) : null);
    }

    private List<BrowseEntry> Files(string path)
    {
        var slash = path.IndexOf('/');
        var record = records.Load(path[..slash]) ?? throw new UserException(T("Bu yayının dosya listesi bu bilgisayarda yok.", "The file list for this deployment isn't on this computer."));
        var prefix = path[(slash + 1)..];
        var inside = record.Files.Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal)).Select(f => (f, Tail: f.Path[prefix.Length..])).ToList();
        return BrowseOrder.Sort([
            .. inside.Where(x => x.Tail.Contains('/')).GroupBy(x => x.Tail[..x.Tail.IndexOf('/')])
                .Select(g => new BrowseEntry(g.Key, path + g.Key + "/", true, g.Sum(x => x.f.Size), null)),
            .. inside.Where(x => !x.Tail.Contains('/')).Select(x => new BrowseEntry(x.Tail, path + x.Tail, false, x.f.Size, null,
                Url: record.Url.Length == 0 || (!_keepsOldUrls && record.DeploymentId != _live) ? null : record.Url.TrimEnd('/') + "/" + string.Join('/', x.f.Path.Split('/').Select(Uri.EscapeDataString))))]);
    }

    public string? Parent(string path) => path.Length == 0 ? null : path[..(path[..^1].LastIndexOf('/') + 1)];

    public IReadOnlyList<(string Text, string Path)> Crumbs(string path)
    {
        if (path.Length == 0) return [(project, "")];
        var slash = path.IndexOf('/') + 1;
        var id = path[..(slash - 1)];
        return [(project, ""), .. BrowseOrder.SlashCrumbs(_titles.GetValueOrDefault(id, id), path[..slash], path[slash..])];
    }

    public string? Resolve(string typed) => null;
}
