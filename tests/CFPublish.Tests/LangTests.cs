using System.Globalization;
using CFPublish.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CFPublish.Tests;

/// <summary>Dil bütün program için ortaktır; bu testler diğerleriyle aynı anda çalışmaz.</summary>
[TestClass, DoNotParallelize]
public class LangTests
{
    [TestCleanup] public void Reset() => Lang.Use("tr");

    [TestMethod]
    public void Language_FollowsWindows_UnlessChosen()
    {
        bool English(string setting, string windows) { Lang.Use(setting, new CultureInfo(windows)); return Lang.IsEnglish; }
        Assert.IsFalse(English("", "tr-TR"));
        Assert.IsTrue(English("", "en-GB"));
        Assert.IsTrue(English("", "de-DE"));
        Assert.IsTrue(English("en", "tr-TR"));
        Assert.IsFalse(English("tr", "en-US"));
        Assert.IsTrue(English("bozuk", "en-US"));
    }

    [TestMethod]
    public async Task English_MessagesNumbersAndSearchOrder()
    {
        Lang.Use("en");
        Assert.AreEqual("1 file", Lang.FileCount(1));
        Assert.AreEqual("1,200 files", Lang.FileCount(1200));
        Assert.AreEqual("Couldn't reach Cloudflare. Check your internet connection and try again.", ErrorText.For(new HttpRequestException()));
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var ex = await Assert.ThrowsExactlyAsync<UserException>(() => new LocalSource().ListAsync(missing, null, default));
        Assert.AreEqual($"Folder not found: {missing}", ex.Message);
        Lang.Use("tr");
        Assert.AreEqual("1.200 dosya", Lang.FileCount(1200));
        Assert.AreEqual("Cloudflare'e ulaşılamadı. İnternet bağlantını kontrol edip yeniden dene.", ErrorText.For(new HttpRequestException()));
    }

    [TestMethod]
    public void ChosenLanguage_IsSaved_AndOldSettingsStillLoad()
    {
        var dir = Directory.CreateTempSubdirectory("cfpublish-dil").FullName;
        try
        {
            var store = new SettingsStore(dir);
            File.WriteAllText(Path.Combine(dir, "settings.json"), """{"Bucket":"eski"}""");
            var settings = store.Load();
            Assert.AreEqual("", settings.Language);
            settings.Language = "en";
            store.Save(settings);
            Assert.AreEqual(("en", "eski"), (store.Load().Language, store.Load().Bucket));
        }
        finally { Directory.Delete(dir, true); }
    }
}
