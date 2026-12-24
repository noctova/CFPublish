using System.Buffers.Text;
using System.IO.Enumeration;
using System.Text;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

public sealed record SiteFile(string RelativePath, string FullPath, long Size);

public sealed record SiteScan(
    string Root, IReadOnlyList<SiteFile> Files, string? HeadersFile, string? RedirectsFile,
    IReadOnlyList<string> SkippedLinks, bool NeedsServerCode)
{
    public long TotalSize => Files.Sum(f => f.Size);
    public bool HasIndex => Files.Any(f => f.RelativePath.Equals("index.html", StringComparison.OrdinalIgnoreCase));
    /// <summary>Kökte unutulmuş olabilecek arşivler; yayınlanırsa herkes indirebilir.</summary>
    public IEnumerable<SiteFile> RootArchives => Files.Where(f => !f.RelativePath.Contains('/') &&
        Path.GetExtension(f.RelativePath).ToLowerInvariant() is ".zip" or ".rar" or ".7z");
}

public static class SiteScanner
{
    public const long MaxFileSize = 25L * 1024 * 1024;

    private static readonly string[] RootOnly = ["_worker.js", "_redirects", "_headers", "_routes.json", "functions", ".wrangler"];
    private static readonly string[] Anywhere = [".DS_Store", "node_modules", ".git"];

    public static SiteScan Scan(string root, IEnumerable<string> ignorePatterns, CancellationToken ct = default)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new UserException(T($"Klasör bulunamadı: {root}", $"Folder not found: {root}"));
        var patterns = ignorePatterns.Select(p => p.Trim().Replace('\\', '/').TrimEnd('/')).Where(p => p.Length > 0).ToArray();
        var files = new List<SiteFile>();
        var links = new List<string>();
        Walk(new DirectoryInfo(root), "");
        files.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));

        return new SiteScan(root, files, Existing("_headers"), Existing("_redirects"), links,
            Directory.Exists(Path.Combine(root, "functions")) || Path.Exists(Path.Combine(root, "_worker.js")));

        string? Existing(string name)
        {
            var path = Path.Combine(root, name);
            return File.Exists(path) && new FileInfo(path).Length > 0 ? path : null;
        }

        void Walk(DirectoryInfo dir, string prefix)
        {
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                var rel = prefix + entry.Name;
                if (IsIgnored(rel, entry.Name, prefix.Length == 0, patterns)) continue;
                // Bağlantılar klasörün dışındaki dosyaları yayına taşıyabileceği için izlenmez.
                if (entry.LinkTarget is not null) { links.Add(rel); continue; }
                if (entry is DirectoryInfo d) Walk(d, rel + "/");
                else files.Add(new SiteFile(rel, entry.FullName, ((FileInfo)entry).Length));
            }
        }
    }

    private static bool IsIgnored(string rel, string name, bool atRoot, string[] patterns)
    {
        if (atRoot && RootOnly.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        if (Anywhere.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        return patterns.Any(p => FileSystemName.MatchesSimpleExpression(p.TrimStart('/'), p.Contains('/') ? rel : name));
    }

    /// <summary>Pages'in uzantı kuralı: ".htaccess" gibi adların uzantısı yoktur.</summary>
    internal static string AssetExtension(string path)
    {
        var name = Path.GetFileName(path);
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? "" : name[(dot + 1)..];
    }

    /// <summary>BLAKE3(base64(içerik) + uzantı), ilk 32 onaltılık karakter.</summary>
    public static async Task<string> HashAsync(string path, CancellationToken ct = default)
    {
        await using var stream = OpenRead(path);
        var hasher = new AssetHasher(path);
        await CopyAsBase64Async(stream, chunk => { hasher.Append(chunk.Span); return ValueTask.CompletedTask; }, ct);
        return hasher.Finish();
    }

    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal static async Task CopyAsBase64Async(Stream input, Func<ReadOnlyMemory<byte>, ValueTask> write, CancellationToken ct)
    {
        var raw = new byte[3 * 32 * 1024];
        var encoded = new byte[4 * 32 * 1024];
        int read;
        while ((read = await input.ReadAtLeastAsync(raw, raw.Length, throwOnEndOfStream: false, ct)) > 0)
        {
            Base64.EncodeToUtf8(raw.AsSpan(0, read), encoded, out _, out var written, isFinalBlock: true);
            await write(encoded.AsMemory(0, written));
            if (read < raw.Length) break;
        }
    }

    internal sealed class AssetHasher(string path)
    {
        private readonly Blake3 _blake = new();
        public void Append(ReadOnlySpan<byte> base64) => _blake.Update(base64);
        public string Finish()
        {
            _blake.Update(Encoding.UTF8.GetBytes(AssetExtension(path)));
            return Convert.ToHexStringLower(_blake.Finish())[..32];
        }
    }
}
