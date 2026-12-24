using System.Text;
using CFPublish.Core;
using FakeCloudflare;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CFPublish.Tests;

[TestClass]
public class WorkerTests
{
    private string _dir = "";
    private FakeServer _server = null!;
    private CloudflareApi _api = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Directory.CreateTempSubdirectory("cfpublish-worker").FullName;
        _server = new FakeServer();
        _api = new(FakeServer.Token, FakeServer.Account, new Endpoints(_server.Url + "/api", (_, _) => _server.Url));
        File.WriteAllText(Path.Combine(_dir, "index.html"), "merhaba");
        Directory.CreateDirectory(Path.Combine(_dir, "oyun"));
        File.WriteAllText(Path.Combine(_dir, "oyun", "şarkı 1.js"), "1");
        File.WriteAllText(Path.Combine(_dir, "a.css"), "a{}");
    }
    [TestCleanup] public void Cleanup() { _server.Dispose(); Directory.Delete(_dir, true); }

    private Task<PublishResult> Publish(string worker = FakeServer.StaticWorker) =>
        new WorkerSite(_api, worker).PublishAsync(SiteScanner.Scan(_dir, []), new Progress<PublishProgress>(), default);
    private string[] Writes => [.. _server.Log.Where(l => !l.StartsWith("GET "))];

    [TestMethod]
    public async Task List_MarksCodeWorkersAsBlocked()
    {
        var list = await WorkerSite.ListAsync(_api, default);
        Assert.IsFalse(list.Single(w => w.Name == FakeServer.CodeWorker).CanPublish);
        var site = list.Single(w => w.Name == FakeServer.StaticWorker);
        Assert.IsTrue(site.CanPublish);
        Assert.AreEqual("statik-worker.ornek.test", site.Domain);
    }

    [TestMethod]
    public async Task Publish_ReplacesFilesAndKeepsEverythingElse()
    {
        var before = _server.Versions[FakeServer.StaticWorker][0].ToJsonString();
        var result = await Publish();
        Assert.AreEqual(3, result.UploadedFiles);
        Assert.AreEqual("https://statik-worker.ornek.test", result.Url);
        CollectionAssert.AreEquivalent(new[] { "/index.html", "/oyun/şarkı 1.js", "/a.css" }, _server.WorkerManifest.Keys.ToArray());
        Assert.AreEqual("merhaba", Encoding.UTF8.GetString(_server.WorkerAssets[_server.WorkerManifest["/index.html"]]));
        Assert.AreEqual("v2", _server.WorkerDeployments[FakeServer.StaticWorker][0].Version);
        Assert.AreEqual(before.Replace("\"v1\"", "\"v2\""), _server.Versions[FakeServer.StaticWorker][1].ToJsonString());

        Assert.AreEqual(0, (await Publish()).UploadedFiles);
        Assert.AreEqual("wd3", await new WorkerSite(_api, FakeServer.StaticWorker).LiveDeploymentIdAsync(default));
    }

    [TestMethod]
    public async Task Publish_AddsRedirectsAndKeepsLiveHeaders()
    {
        File.WriteAllText(Path.Combine(_dir, "_redirects"), "/a /b");
        await Publish();
        var modules = _server.Versions[FakeServer.StaticWorker][^1]["modules"]!.AsArray().ToDictionary(m => (string)m!["name"]!, m => (string)m!["content_base64"]!);
        Assert.AreEqual("L2EK", modules["_headers"]);
        Assert.AreEqual("/a /b", Encoding.UTF8.GetString(Convert.FromBase64String(modules["_redirects"])));
        Assert.IsFalse(_server.WorkerManifest.ContainsKey("/_redirects"));
    }

    [TestMethod]
    public async Task Publish_NeverWritesToAWorkerWithCode()
    {
        await Assert.ThrowsExactlyAsync<UserException>(() => Publish(FakeServer.CodeWorker));
        Assert.AreEqual(0, Writes.Length, string.Join("\n", Writes));
    }

    [TestMethod]
    public async Task Publish_StopsWhenUndeployedSettingsArePending()
    {
        var pending = _server.Versions[FakeServer.StaticWorker][0].DeepClone().AsObject();
        pending["id"] = "v2"; pending["compatibility_date"] = "2026-09-09";
        _server.Versions[FakeServer.StaticWorker].Add(pending);
        await Assert.ThrowsExactlyAsync<UserException>(() => Publish());
        Assert.AreEqual(0, Writes.Length);
    }

    [TestMethod]
    public async Task Publish_DoesNotDeployWhenNewVersionLostASetting()
    {
        _server.OnPatch = v => v.Remove("bindings");
        await Assert.ThrowsExactlyAsync<UserException>(() => Publish());
        Assert.AreEqual("v1", _server.WorkerDeployments[FakeServer.StaticWorker][0].Version);
    }

    [TestMethod]
    public void Settings_EachSiteKeepsItsOwnFolder()
    {
        var s = new AppSettings { AccountId = "h", SiteFolder = @"C:\bir" };
        s.SelectSite(SiteTarget.Worker, "bir");
        Assert.AreEqual(@"C:\bir", s.SiteFolder);
        s.PublishedFolder = @"C:\bir"; s.Ignore = ["*.zip"];
        s.SelectSite(SiteTarget.Pages, "bir");
        Assert.AreEqual("", s.SiteFolder); Assert.AreEqual("", s.PublishedFolder); Assert.IsFalse(s.Ignore.Contains("*.zip"));
        Assert.AreEqual("bir", s.FolderAlsoUsedBy(@"c:\BIR\"));
        var store = new SettingsStore(_dir);
        store.Save(s);
        s = store.Load();
        s.SelectSite(SiteTarget.Worker, "bir");
        Assert.AreEqual(@"C:\bir", s.SiteFolder); Assert.AreEqual(@"C:\bir", s.PublishedFolder); CollectionAssert.AreEqual(new[] { "*.zip" }, s.Ignore);
    }

    [TestMethod]
    public async Task Catalog_ExplainsMissingWorkerPermission()
    {
        var store = new SettingsStore(Path.Combine(_dir, "ayar"));
        store.Save(new AppSettings { AccountId = FakeServer.Account });
        store.SaveToken(FakeServer.Token);
        _server.WorkersForbidden = true;
        var state = new AppState(store, new Endpoints(_server.Url + "/api", (_, _) => _server.Url));
        await state.LoadCatalogAsync();
        StringAssert.Contains(state.SitesNote, "Workers Scripts Write");
        Assert.AreEqual(1, state.Sites.Count); Assert.AreEqual(2, state.Buckets.Count);

        _server.WorkersForbidden = false;
        await state.LoadCatalogAsync();
        Assert.AreEqual("", state.SitesNote); Assert.AreEqual(3, state.Sites.Count);
        state.Begin("Yayın");
        state.SelectBucket(FakeServer.Bucket2);
        Assert.AreEqual("", state.Settings.Bucket);
        state.End("Yayın");
        state.SelectBucket(FakeServer.Bucket2);
        Assert.AreEqual(FakeServer.Bucket2, store.Load().Bucket);
    }
}
