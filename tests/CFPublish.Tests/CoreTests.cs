using System.Text;
using System.Text.Json;
using CFPublish.Core;
using FakeCloudflare;
using Microsoft.VisualStudio.TestTools.UnitTesting;

// Her test kendi sahte sunucusunu ve klasörünü kullanır.
[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace CFPublish.Tests;

[TestClass]
public class CoreTests
{
    private string _dir = "";
    private FakeServer _server = null!;
    private CloudflareApi _api = null!;
    private R2Client _r2 = null!;
    private readonly CancellationToken _ct = CancellationToken.None;

    [TestInitialize]
    public void Setup()
    {
        Retry.BaseDelay = TimeSpan.FromMilliseconds(5);
        _dir = Directory.CreateTempSubdirectory("cfpublish-test").FullName;
        _server = new FakeServer();
        _api = Api(FakeServer.Token);
        _r2 = new R2Client(_api, FakeServer.Token, FakeServer.Bucket, "default");
    }

    private CloudflareApi Api(string token) => new(token, FakeServer.Account, new Endpoints(_server.Url + "/api", (_, _) => _server.Url));

    [TestCleanup]
    public void Cleanup() { _server.Dispose(); Directory.Delete(_dir, true); }

    private string Put(string rel, string text = "x") => Put(rel, Encoding.UTF8.GetBytes(text));
    private string Put(string rel, byte[] data)
    {
        var path = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    private Task<PublishResult> Publish(CancellationToken ct = default, IProgress<PublishProgress>? p = null) =>
        new PagesPublisher(_api) { PollDelay = TimeSpan.FromMilliseconds(5) }.PublishAsync(FakeServer.Project, SiteScanner.Scan(_dir, new AppSettings().Ignore), p ?? new Progress<PublishProgress>(), ct);

    // Resmî BLAKE3 test vektörleri: girdi 0..250 bayt dizisinin tekrarı.
    [TestMethod]
    [DataRow(0, "af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262")]
    [DataRow(1, "2d3adedff11b61f14c886e35afa036736dcd87a74d27b5c1510225d0f592e213")]
    [DataRow(1024, "42214739f095a406f3fc83deb889744ac00df831c10daa55189b5d121c855af7")]
    [DataRow(1025, "d00278ae47eb27b34faecf67b4fe263f82d5412916c1ffd97c8cb7fb814b8444")]
    [DataRow(2048, "e776b6028c7cd22a4d0ba182a8bf62205d2ef576467e838ed6f2529b85fba24a")]
    [DataRow(2049, "5f4d72f40d7a5f82b15ca2b2e44b1de3c2ef86c426c95c1af0b6879522563030")]
    [DataRow(102400, "bc3e3d41a1146b069abffad3c0d44860cf664390afce4d9661f7902e7943e085")]
    public void Blake3_OfficialVectors(int length, string expected)
    {
        var data = Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();
        foreach (var step in new[] { Math.Max(1, length), 7, 1024 })
        {
            var h = new Blake3();
            for (var i = 0; i < length; i += step) h.Update(data.AsSpan(i, Math.Min(step, length - i)));
            Assert.AreEqual(expected, Convert.ToHexStringLower(h.Finish()));
        }
    }

    [TestMethod]
    public async Task AssetHash_MatchesCloudflareDocsExample() =>
        Assert.AreEqual("7d210d8a1c7bde2e87e5d0e0a8d701ba", await SiteScanner.HashAsync(Put("hello.txt", "Hello, World!"), _ct));

    // AWS'nin yayımladığı S3 SigV4 örnekleri.
    [TestMethod]
    public void SigV4_AwsExamples()
    {
        var now = new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);
        var empty = SigV4.Hash([]);
        string Sign(string method, string path, string query, string hash, params (string, string)[] extra)
        {
            var h = new Dictionary<string, string> { ["host"] = "examplebucket.s3.amazonaws.com", ["x-amz-content-sha256"] = hash, ["x-amz-date"] = "20130524T000000Z" };
            foreach (var (k, v) in extra) h[k] = v;
            return SigV4.Authorization(method, path, query, h, hash, "AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", "us-east-1", now).Split("Signature=")[1];
        }
        Assert.AreEqual("f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", Sign("GET", "/test.txt", "", empty, ("range", "bytes=0-9")));
        Assert.AreEqual("34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7", Sign("GET", "/", SigV4.Query(new Dictionary<string, string> { ["prefix"] = "J", ["max-keys"] = "2" }), empty));
        Assert.AreEqual("98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd", Sign("PUT", SigV4.EncodePath("/test$file.text"), "",
            SigV4.Hash("Welcome to Amazon S3."u8), ("date", "Fri, 24 May 2013 00:00:00 GMT"), ("x-amz-storage-class", "REDUCED_REDUNDANCY")));
    }

    [TestMethod]
    public void Scan_LeavesOutSecretsAndSpecialFiles()
    {
        foreach (var f in new[] { "index.html", "alt/sayfa.html", ".env", "alt/.env.local", ".git/config", "node_modules/a.js", "_headers", "_redirects", "alt/_headers", "Thumbs.db", "eski.zip", "alt/eski.zip" }) Put(f);
        var scan = SiteScanner.Scan(_dir, new AppSettings().Ignore);
        CollectionAssert.AreEquivalent(new[] { "index.html", "alt/sayfa.html", "alt/_headers", "eski.zip", "alt/eski.zip" }, scan.Files.Select(f => f.RelativePath).ToArray());
        Assert.IsTrue(scan.HasIndex);
        Assert.IsNotNull(scan.HeadersFile);
        Assert.AreEqual("eski.zip", scan.RootArchives.Single().RelativePath);
        var without = SiteScanner.Scan(_dir, ["/eski.zip"]).Files.Select(f => f.RelativePath).ToArray();
        CollectionAssert.DoesNotContain(without, "eski.zip");
        CollectionAssert.Contains(without, "alt/eski.zip");
    }

    [TestMethod]
    public async Task Publish_UploadsOnceThenOnlyChanges()
    {
        var big = new byte[5_000_001]; Random.Shared.NextBytes(big);
        Put("index.html", "<h1>çğş</h1>"); Put("kopya/index.html", "<h1>çğş</h1>"); Put("bos.txt", ""); Put("oyun/veri.bin", big); Put("_headers", "/*\n  X-A: b");
        var first = await Publish();
        Assert.IsTrue(first.Finished);
        Assert.AreEqual(4, first.TotalFiles);
        Assert.AreEqual(3, first.UploadedFiles);
        var form = _server.Deployments.Single();
        var manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(form["manifest"])!;
        CollectionAssert.AreEqual(big, _server.Assets[manifest["/oyun/veri.bin"]]);
        Assert.AreEqual("<h1>çğş</h1>", Encoding.UTF8.GetString(_server.Assets[manifest["/kopya/index.html"]]));
        Assert.AreEqual("main", Encoding.UTF8.GetString(form["branch"]));
        Assert.AreEqual("/*\n  X-A: b", Encoding.UTF8.GetString(form["_headers"]));

        Assert.AreEqual(0, (await Publish()).UploadedFiles);
        Put("index.html", "yeni");
        Assert.AreEqual(1, (await Publish()).UploadedFiles);
    }

    [TestMethod]
    public async Task Publish_RecoversFromExpiredSessionAndServerErrors()
    {
        Put("index.html");
        _server.ExpireJwt = 1; _server.FailUploads = 2;
        Assert.IsTrue((await Publish()).Finished);
    }

    [TestMethod]
    public async Task Publish_FailuresNeverCreateADeployment()
    {
        await Assert.ThrowsExactlyAsync<UserException>(() => Publish());
        Put("index.html"); Put("functions/api.js");
        await Assert.ThrowsExactlyAsync<UserException>(() => Publish());
        Directory.Delete(Path.Combine(_dir, "functions"), true);
        Put("buyuk.bin", new byte[SiteScanner.MaxFileSize + 1]);
        await Assert.ThrowsExactlyAsync<UserException>(() => Publish());
        File.Delete(Path.Combine(_dir, "buyuk.bin"));
        _server.FailUploads = 100;
        await Assert.ThrowsExactlyAsync<CloudflareException>(() => Publish());
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Publish(cancelled.Token));
        Assert.AreEqual(0, _server.Deployments.Count);
    }

    private sealed class Sync(Action<PublishProgress> a) : IProgress<PublishProgress> { public void Report(PublishProgress v) => a(v); }

    [TestMethod]
    public async Task Publish_FileChangedAfterHashing_IsNotStored()
    {
        var path = Put("index.html", "aaaa");
        var hash = await SiteScanner.HashAsync(path, _ct);
        await Assert.ThrowsAsync<Exception>(() => Publish(p: new Sync(v => { if (v.Stage == PublishStage.Uploading) File.WriteAllText(path, "bbbb"); })));
        Assert.IsFalse(_server.Assets.ContainsKey(hash));
        Assert.AreEqual(0, _server.Deployments.Count);
    }

    [TestMethod]
    public async Task Publish_FailedDeploymentIsReported()
    {
        Put("index.html"); _server.FinalStatus = "failure";
        await Assert.ThrowsExactlyAsync<UserException>(() => Publish());
    }

    [TestMethod]
    public async Task R2_UploadListDelete_WithAwkwardNames()
    {
        string[] names = ["Boşluk + artı & ünlem!.txt", "yüzde %20 (1).txt", "a~b'c.txt"];
        foreach (var n in names) await _r2.UploadAsync(UploadPlanner.Plan([Put(n, n)], "klasör/").Single(), _ => { }, _ct);
        CollectionAssert.AreEquivalent(names.Select(n => "klasör/" + n).ToArray(), _server.Objects.Keys.ToArray());
        CollectionAssert.AreEqual(new[] { "klasör/" }, (await _r2.ListAsync("", null, false, _ct)).Folders.ToArray());
        Assert.AreEqual(3, (await _r2.ListAsync("klasör/", null, false, _ct)).Objects.Count);
        Assert.AreEqual("text/plain", _server.ObjectTypes["klasör/" + names[0]]);
        Assert.IsTrue(await _r2.ExistsAsync("klasör/" + names[1], _ct));
        await _r2.DeleteAsync("klasör/" + names[1], _ct);
        Assert.IsFalse(await _r2.ExistsAsync("klasör/" + names[1], _ct));
        Assert.AreEqual(2, _server.Objects.Count);
    }

    [TestMethod]
    public async Task R2_DotSegmentsDoNotTouchAnotherObject()
    {
        _server.Objects["b.txt"] = [1]; _server.Objects["a/../b.txt"] = [2];
        try { await _r2.DeleteAsync("a/../b.txt", _ct); } catch (UserException) { }
        Assert.IsTrue(_server.Objects.ContainsKey("b.txt"));
        await Assert.ThrowsAsync<ArgumentException>(() => _r2.DeleteAsync("", _ct));
    }

    [TestMethod]
    public async Task R2_ListAll_FollowsPages()
    {
        _server.PageSize = 3;
        for (var i = 0; i < 10; i++) _server.Objects[$"k/{i}"] = [1];
        Assert.AreEqual(10, (await _r2.ListAllAsync("k/", _ct)).Count);
    }

    [TestMethod]
    public async Task R2_MultipartRoundTripAndAbort()
    {
        var data = new byte[40 * 1024 * 1024 + 7]; Random.Shared.NextBytes(data);
        var item = UploadPlanner.Plan([Put("buyuk.mp4", data)], "").Single();
        long sent = 0;
        await _r2.UploadAsync(item, n => Interlocked.Add(ref sent, n), _ct);
        Assert.IsTrue(data.AsSpan().SequenceEqual(_server.Objects["buyuk.mp4"]));
        Assert.AreEqual(data.Length, sent);
        Assert.AreEqual("video/mp4", _server.ObjectTypes["buyuk.mp4"]);

        _server.Objects.Clear(); _server.FailParts = 1; sent = 0;
        await Assert.ThrowsAsync<UserException>(() => _r2.UploadAsync(item, n => Interlocked.Add(ref sent, n), _ct));
        Assert.AreEqual(0, _server.Multiparts.Count);
        Assert.AreEqual(0, _server.Objects.Count);
    }

    [TestMethod]
    public async Task WrongToken_IsRejectedWithoutLeakingIt()
    {
        var ex = await Assert.ThrowsExactlyAsync<UserException>(() => Api("yanlis-gizli").VerifyTokenAsync(_ct));
        Assert.IsFalse(ex.ToString().Contains("yanlis-gizli"));
    }

    [TestMethod]
    public void Token_IsEncryptedOnDisk()
    {
        var store = new SettingsStore(_dir);
        store.Save(new AppSettings { AccountId = "abc" });
        store.SaveToken("cok-gizli-deger");
        Assert.AreEqual("cok-gizli-deger", new SettingsStore(_dir).LoadToken());
        foreach (var f in Directory.GetFiles(_dir)) Assert.IsFalse(Encoding.Latin1.GetString(File.ReadAllBytes(f)).Contains("gizli"), f);
        store.DeleteToken();
        Assert.IsNull(store.LoadToken());
    }
}
