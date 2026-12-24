using CFPublish.Core;
using FakeCloudflare;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CFPublish.Tests;

[TestClass]
public class BrowsingTests
{
    private string _dir = "";
    [TestInitialize] public void Setup() => _dir = Directory.CreateTempSubdirectory("cfpublish-gez").FullName;
    [TestCleanup] public void Cleanup() => Directory.Delete(_dir, true);

    [TestMethod]
    public void History_BackForwardAndBranching()
    {
        var h = new NavHistory("a");
        h.Go("b"); h.Go("c"); h.Go("c"); h.Back(); h.Back();
        Assert.AreEqual("a", h.Current); Assert.IsFalse(h.CanBack);
        h.Forward(); Assert.AreEqual("b", h.Current);
        h.Go("d"); Assert.IsFalse(h.CanForward);
        h.Back(); Assert.AreEqual("b", h.Current);
    }

    [TestMethod]
    public async Task Local_ListsSortedAndNavigates()
    {
        foreach (var d in new[] { "klasör" }) Directory.CreateDirectory(Path.Combine(_dir, d));
        foreach (var f in new[] { "10.txt", "2.txt" }) File.WriteAllText(Path.Combine(_dir, f), "x");
        var s = new LocalSource();
        CollectionAssert.AreEqual(new[] { "klasör", "2.txt", "10.txt" }, (await s.ListAsync(_dir, null, default)).Entries.Select(e => e.Name).ToArray());
        Assert.AreEqual(_dir, s.Parent(Path.Combine(_dir, "klasör")));
        Assert.AreEqual("", s.Parent("C:\\")); Assert.IsNull(s.Parent(""));
        CollectionAssert.AreEqual(new[] { "", "C:\\", "C:\\a", "C:\\a\\b" }, s.Crumbs("C:\\a\\b").Select(c => c.Path).ToArray());
        Assert.AreEqual(_dir, s.Resolve($"\"{_dir}\\2.txt\"")); Assert.AreEqual("C:\\", s.Resolve("C:"));
        Assert.ThrowsExactly<UserException>(() => s.Resolve("..\\x"));
        Assert.IsTrue((await s.ListAsync("", null, default)).Entries.Any(e => e.Path == "C:\\"));
        await Assert.ThrowsExactlyAsync<UserException>(() => s.ListAsync(Path.Combine(_dir, "yok"), null, default));
    }

    [TestMethod]
    public void R2_ParentAndCrumbs()
    {
        var s = new R2Source(() => null!, "kova");
        Assert.AreEqual("a/", s.Parent("a/b/")); Assert.AreEqual("", s.Parent("a/")); Assert.IsNull(s.Parent(""));
        CollectionAssert.AreEqual(new[] { "", "a/", "a/b/" }, s.Crumbs("a/b/").Select(c => c.Path).ToArray());
        Assert.AreEqual("a/b/", s.Resolve("/a/b"));
    }

    [TestMethod]
    public async Task Pages_ShowsRecordedFilesOnlyForOwnDeployments()
    {
        using var server = new FakeServer();
        var api = new CloudflareApi(FakeServer.Token, FakeServer.Account, new Endpoints(server.Url + "/api", (_, _) => server.Url));
        var records = new PublishRecords(_dir);
        records.Save(new("dep1", FakeServer.Account, FakeServer.Project, DateTimeOffset.Now, "https://1.ornek-site.pages.dev", [new("index.html", 5), new("oyun/a b.js", 7), new("oyun/alt/c.js", 3)]));
        var s = new SiteSource(() => new PagesSite(api, FakeServer.Project), FakeServer.Project, records);
        var root = (await s.ListAsync("", null, default)).Entries;
        Assert.AreEqual("Şu an yayında", root[0].Note); Assert.IsTrue(root[0].CanOpen);
        Assert.AreEqual("dosya listesi yok", root[1].Note); Assert.IsFalse(root[1].CanOpen);
        var top = (await s.ListAsync("dep1/", null, default)).Entries;
        CollectionAssert.AreEqual(new[] { "oyun", "index.html" }, top.Select(e => e.Name).ToArray());
        Assert.AreEqual(10, top[0].Size);
        var inner = (await s.ListAsync("dep1/oyun/", null, default)).Entries;
        Assert.AreEqual("https://1.ornek-site.pages.dev/oyun/a%20b.js", inner[1].Url);
        Assert.AreEqual("dep1/", s.Parent("dep1/oyun/")); Assert.AreEqual("", s.Parent("dep1/"));
        Assert.IsNull(records.Load("..\\x"));
    }
}
