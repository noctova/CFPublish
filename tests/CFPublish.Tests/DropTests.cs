using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CFPublish.Core;
using CFPublish.Views;
using FakeCloudflare;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CFPublish.Tests;

[TestClass]
public class DropTests
{
    /// <summary>Gerçek Drop olayını ekrana gönderir: dosya ve klasör yüklenir, üzerine yazma onaysız yapılmaz.</summary>
    [STATestMethod]
    public void Drop_UploadsFilesAndFolders_AndNeverOverwritesWithoutConsent()
    {
        var dir = Directory.CreateTempSubdirectory("cfpublish-drop").FullName;
        using var server = new FakeServer();
        try
        {
            var app = new App();
            app.InitializeComponent();
            App.ApplyPalette(app.Resources);
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var store = new SettingsStore(Path.Combine(dir, "veri"));
            store.Save(new AppSettings { AccountId = FakeServer.Account, Bucket = FakeServer.Bucket });
            store.SaveToken(FakeServer.Token);
            var view = new FilesView(new AppState(store, new Endpoints(server.Url + "/api", (_, _) => server.Url)), () => { });
            var window = new Window { Content = view, ShowInTaskbar = false, ShowActivated = false, Left = -5000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, Width = 900, Height = 600 };
            window.Show();

            var file = Path.Combine(dir, "yeni dosya.txt");
            File.WriteAllText(file, "bir");
            Directory.CreateDirectory(Path.Combine(dir, "resimler", "alt"));
            File.WriteAllText(Path.Combine(dir, "resimler", "alt", "ş.png"), "png");

            Drop(view, file, Path.Combine(dir, "resimler"));
            Pump(() => Status(view) == "2 dosya yüklendi.");
            CollectionAssert.AreEquivalent(new[] { "yeni dosya.txt", "resimler/alt/ş.png" }, server.Objects.Keys.ToArray());

            File.WriteAllText(file, "iki");
            Answer("No"); Drop(view, file);
            Pump(() => Status(view) == "Yükleme yapılmadı.");
            Assert.AreEqual("bir", System.Text.Encoding.UTF8.GetString(server.Objects["yeni dosya.txt"]));

            Answer("Yes"); Drop(view, file);
            Pump(() => Status(view) == "1 dosya yüklendi.");
            Assert.AreEqual("iki", System.Text.Encoding.UTF8.GetString(server.Objects["yeni dosya.txt"]));
            window.Close();
        }
        finally { Directory.Delete(dir, true); }
    }

    private static string Status(FilesView view) => ((TextBlock)view.FindName("Status")).Text;

    private static void Drop(UIElement target, params string[] paths)
    {
        var args = (DragEventArgs)typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([new DataObject(DataFormats.FileDrop, paths), DragDropKeyStates.None, DragDropEffects.Copy, target, new Point(10, 10)]);
        args.RoutedEvent = DragDrop.DropEvent;
        target.RaiseEvent(args);
    }

    private static void Answer(string button)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<ConfirmWindow>().FirstOrDefault(w => w.IsLoaded) is not { } dialog) return;
            timer.Stop();
            if (button == "No") dialog.Close();
            else ((Button)dialog.FindName(button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        timer.Start();
    }

    private static void Pump(Func<bool> done)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!done())
        {
            if (DateTime.UtcNow > limit) Assert.Fail("Zaman aşımı");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }
}
