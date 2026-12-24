using CFPublish.Core;
using FakeCloudflare;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CFPublish.Tests;

[TestClass]
public class TransferTests
{
    private string _dir = "";
    private FakeServer _server = null!;
    private R2Client _r2 = null!;

    [TestInitialize]
    public void Setup()
    {
        Retry.BaseDelay = TimeSpan.FromMilliseconds(5);
        _dir = Directory.CreateTempSubdirectory("cfpublish-aktar").FullName;
        _server = new FakeServer();
        _r2 = new(new CloudflareApi(FakeServer.Token, FakeServer.Account, new Endpoints(_server.Url + "/api", (_, _) => _server.Url)), FakeServer.Token, FakeServer.Bucket, "default");
    }
    [TestCleanup] public void Cleanup() { _server.Dispose(); Directory.Delete(_dir, true); }

    private static byte[] Bytes(int n) { var b = new byte[n]; Random.Shared.NextBytes(b); return b; }
    private static R2Object Obj(string key, long size = 1) => new(key, size, DateTimeOffset.UtcNow);

    [TestMethod]
    public async Task Download_ResumesAfterDroppedConnection()
    {
        var data = _server.Objects["büyük + dosya.bin"] = Bytes(3_000_000);
        _server.CutDownloads = 2;
        long got = 0;
        var target = Path.Combine(_dir, "a.bin");
        await _r2.DownloadAsync("büyük + dosya.bin", target, false, null, n => got += n, default);
        CollectionAssert.AreEqual(data, File.ReadAllBytes(target));
        Assert.AreEqual(data.Length, got);
        Assert.AreEqual(1, Directory.GetFiles(_dir).Length);
    }

    [TestMethod]
    public async Task Download_NeverLeavesPartialOrOverwritesUnasked()
    {
        _server.Objects["a"] = Bytes(1000); _server.Objects["boş"] = [];
        var target = Path.Combine(_dir, "a.bin");
        File.WriteAllText(target, "eski");
        await Assert.ThrowsAsync<IOException>(() => _r2.DownloadAsync("a", target, false, null, _ => { }, default));
        _server.CutDownloads = 100;
        await Assert.ThrowsAsync<HttpRequestException>(() => _r2.DownloadAsync("a", target, true, null, _ => { }, default));
        Assert.AreEqual("eski", File.ReadAllText(target));
        _server.CutDownloads = 0;
        await _r2.DownloadAsync("a", target, true, null, _ => { }, default);
        Assert.AreEqual(1000, new FileInfo(target).Length);
        await _r2.DownloadAsync("boş", Path.Combine(_dir, "boş"), false, null, _ => { }, default);
        Assert.AreEqual(2, Directory.GetFiles(_dir).Length);
    }

    [TestMethod]
    public void DownloadPlan_StaysInsideTargetAndKeepsNamesApart()
    {
        var plan = DownloadPlanner.Plan([Obj("k/../../kaç.txt"), Obj("k/C:\\x.txt"), Obj("k/A.txt"), Obj("k/a.txt"), Obj("k/con.txt"), Obj("k/alt/b.", 3), Obj("k/boş/", 0), Obj("k//iki.txt")], ["k/"], "");
        foreach (var i in plan)
        {
            Assert.IsTrue(Path.GetFullPath(Path.Combine(_dir, i.RelativePath)).StartsWith(Path.Combine(_dir, "k"), StringComparison.Ordinal), i.RelativePath);
            Assert.IsFalse(i.RelativePath.Contains(':') || i.RelativePath.Contains(".."), i.RelativePath);
        }
        Assert.AreEqual(plan.Count, plan.Select(i => i.RelativePath.ToLowerInvariant()).Distinct().Count());
        var paths = plan.Select(i => i.RelativePath).ToArray();
        CollectionAssert.Contains(paths, @"k\A.txt"); CollectionAssert.Contains(paths, @"k\a (2).txt"); CollectionAssert.Contains(paths, @"k\_con.txt"); CollectionAssert.Contains(paths, @"k\alt\b_");
        Assert.IsTrue(plan.Single(i => i.RelativePath == @"k\boş").IsFolder);
        Assert.AreEqual("LPTX", DownloadPlanner.SafeName("LPTX")); Assert.AreEqual("_LPT1.txt", DownloadPlanner.SafeName("LPT1.txt"));
        CollectionAssert.AreEqual(new[] { "x.txt" }, DownloadPlanner.Plan([Obj("k/alt/x.txt")], [], "k/alt/").Select(i => i.RelativePath).ToArray());
    }

    [TestMethod]
    public async Task Move_CopiesVerifiesThenDeletes()
    {
        var data = _server.Objects["a/şarkı 1+.mp3"] = Bytes(500);
        _server.ObjectTypes["a/şarkı 1+.mp3"] = "audio/mpeg";
        await _r2.MoveAsync("a/şarkı 1+.mp3", "b/şarkı 1+.mp3", false, default);
        CollectionAssert.AreEqual(new[] { "b/şarkı 1+.mp3" }, _server.Objects.Keys.ToArray());
        CollectionAssert.AreEqual(data, _server.Objects["b/şarkı 1+.mp3"]);
        Assert.AreEqual("audio/mpeg", _server.ObjectTypes["b/şarkı 1+.mp3"]);
    }

    [TestMethod]
    public async Task Move_KeepsOriginalWhenAnythingIsWrong()
    {
        _server.Objects["a"] = Bytes(50);
        _server.Objects["dolu"] = [7];
        await Assert.ThrowsAsync<UserException>(() => _r2.MoveAsync("a", "dolu", false, default));
        CollectionAssert.AreEqual(new byte[] { 7 }, _server.Objects["dolu"]);

        _server.OnCopy = target => _server.Objects[target] = Bytes(49);
        await Assert.ThrowsAsync<UserException>(() => _r2.MoveAsync("a", "b", false, default));
        Assert.IsTrue(_server.Objects.ContainsKey("a"));

        _server.OnCopy = _ => _server.Objects["a"] = Bytes(50);
        await Assert.ThrowsAsync<UserException>(() => _r2.MoveAsync("a", "c", false, default));
        Assert.IsTrue(_server.Objects.ContainsKey("a"));
    }

    [TestMethod]
    public async Task MovePlan_FoldersKeepTheirShape()
    {
        foreach (var k in new[] { "x/k/1", "x/k/alt/2", "x/3" }) _server.Objects[k] = [1];
        var plan = await MovePlanner.PlanAsync(_r2, [Obj("x/3")], ["x/k/"], "y/", default);
        CollectionAssert.AreEquivalent(new[] { "y/3", "y/k/1", "y/k/alt/2" }, plan.Select(i => i.Target).ToArray());
        Assert.AreEqual(0, (await MovePlanner.PlanAsync(_r2, [Obj("x/3")], ["x/k/"], "x/", default)).Count);
        await Assert.ThrowsExactlyAsync<UserException>(() => MovePlanner.PlanAsync(_r2, [], ["x/k/"], "x/k/alt/", default));
    }
}
