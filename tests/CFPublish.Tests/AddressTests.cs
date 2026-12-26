using CFPublish.Core;
using FakeCloudflare;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CFPublish.Tests;

[TestClass]
public class AddressTests
{
    private FakeServer _server = null!;
    private CloudflareApi _api = null!;
    [TestInitialize] public void Setup() { _server = new FakeServer(); _api = new(FakeServer.Token, FakeServer.Account, new Endpoints(_server.Url + "/api", (_, _) => _server.Url)); }
    [TestCleanup] public void Cleanup() => _server.Dispose();

    private Task<PublicAddress?> Find(string region = "default") => PublicAddress.FindAsync(_api, FakeServer.Bucket, region, default);

    [TestMethod]
    public async Task PublicUrl_UsesWorkingDomain_ThenDevAddress_OtherwiseNothing()
    {
        Assert.IsNull(await Find());
        _server.CustomDomains.Add(("kapali.ornek.test", false, "active"));
        _server.CustomDomains.Add(("bekleyen.ornek.test", true, "pending"));
        Assert.IsNull(await Find("eu"));
        Assert.AreEqual("eu", _server.LastJurisdiction);
        _server.DevAddress = true;
        Assert.AreEqual(new PublicAddress("pub-ornek.r2.dev", true), await Find());
        _server.CustomDomains.Add(("dosya.ornek.test", true, "active"));
        var address = await Find();
        Assert.AreEqual(new PublicAddress("dosya.ornek.test", false), address);
        Assert.AreEqual("https://dosya.ornek.test/ses/a%C3%A7%C4%B1l%C4%B1%C5%9F%20%2B%20%231%3F.mp3", address!.UrlOf("ses/açılış + #1?.mp3"));
    }

    [TestMethod]
    public async Task Worker_WithoutDomain_GetsWorkersDevAddress()
    {
        _server.Versions[FakeServer.DevWorker] = [.. _server.Versions[FakeServer.StaticWorker]];
        var sites = await WorkerSite.ListAsync(_api, default);
        Assert.AreEqual("https://dev-worker.ornek-hesap.workers.dev", sites.Single(s => s.Name == FakeServer.DevWorker).Url);
        Assert.AreEqual("https://statik-worker.ornek.test", sites.Single(s => s.Name == FakeServer.StaticWorker).Url);
    }

    [TestMethod]
    [DataRow("ornek.com", "https://ornek.com/")]
    [DataRow(" http://localhost:8080/a ", "http://localhost:8080/a")]
    [DataRow("file:///C:/x", null)]
    [DataRow("javascript://alert", null)]
    [DataRow("https://ornek.com@baska.com", null)]
    [DataRow("iki kelime", null)]
    [DataRow("", null)]
    public void Browser_OpensOnlyWebAddresses(string typed, string? expected) => Assert.AreEqual(expected, WebAddress.Parse(typed));
}
