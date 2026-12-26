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
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var app = new App { ResourcesOnly = true };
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

            // Aramanın gizlediği dosya, önceden seçilmiş olsa bile silinmez.
            server.Objects["gizli.txt"] = [1];
            Click(view, "RefreshButton");
            var files = (ListView)view.FindName("Files");
            Pump(() => files.Items.Count == 3);
            files.SelectAll();
            ((TextBox)view.FindName("Filter")).Text = "YENİ";
            Assert.AreEqual(1, files.Items.Count);
            Answer("Yes"); Click(view, "DeleteButton");
            Pump(() => Status(view) == "1 dosya silindi.");
            CollectionAssert.AreEquivalent(new[] { "gizli.txt", "resimler/alt/ş.png" }, server.Objects.Keys.ToArray());

            // Sağ tık: herkese açık adres yoksa pano değişmez, varsa çalışan adres kopyalanır; klasörün adresi olmaz.
            ((TextBox)view.FindName("Filter")).Clear();
            var copied = new List<string>();
            view.SetClipboard = copied.Add;
            void CopyUrl()
            {
                typeof(FilesView).GetMethod("OpenMenu", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(view, [files, null]);
                files.ContextMenu.Items.Cast<MenuItem>().Single(i => (string)i.Header == "URL'yi kopyala").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            Pump(() => files.Items.Count == 2);
            files.SelectAll();
            var asked = false;
            Answer("No", () => asked = true); CopyUrl();
            Pump(() => asked);
            Assert.AreEqual(0, copied.Count);
            server.CustomDomains.Add(("dosya.ornek.test", true, "active"));
            CopyUrl();
            Pump(() => Status(view) == "URL kopyalandı.");
            CollectionAssert.AreEqual(new[] { "https://dosya.ornek.test/gizli.txt" }, copied);

            // İki panel: R2'den bilgisayar panelindeki klasöre bırakınca iner, var olan dosya atlanabilir.
            ((TextBox)view.FindName("Filter")).Clear();
            server.Objects["resimler/alt/ş.png"] = [9, 9];
            var pane = (LocalPane)view.FindName("Pane");
            Assert.AreEqual(Visibility.Visible, pane.Visibility);
            var inbox = Directory.CreateDirectory(Path.Combine(dir, "gelen", "resimler", "alt")).Parent!.Parent!.FullName;
            File.WriteAllText(Path.Combine(inbox, "gizli.txt"), "bende");
            _ = pane.OpenAsync(inbox);
            Pump(() => ((ListView)pane.FindName("Files")).Items.Count == 2);
            Pump(() => files.Items.Count == 2);
            R2Selection.Dragging = new R2Selection("", [.. files.Items.Cast<FileRow>()]);
            Answer("Skip"); Drop(pane);
            Pump(() => Status(view).StartsWith("1 dosya indirildi", StringComparison.Ordinal));
            Assert.AreEqual("bende", File.ReadAllText(Path.Combine(inbox, "gizli.txt")));
            Assert.AreEqual(2, new FileInfo(Path.Combine(inbox, "resimler", "alt", "ş.png")).Length);

            // R2 içinde klasör satırına bırakınca taşınır; aynı yere ya da kendi içine bırakmak bir şey yapmaz.
            Pump(() => files.Items.Count == 2);
            var row = (FileRow)files.Items[0];
            R2Selection.Dragging = new R2Selection("", [(FileRow)files.Items[1]]);
            Drop(files);
            files.UpdateLayout();
            Drop((UIElement)files.ItemContainerGenerator.ContainerFromItem(row));
            Pump(() => Status(view) == "1 dosya taşındı.");
            CollectionAssert.AreEquivalent(new[] { "resimler/gizli.txt", "resimler/alt/ş.png" }, server.Objects.Keys.ToArray());

            // Üst klasöre taşımak için adres yolundaki bölüme bırakılır.
            Pump(() => files.Items.Count == 1);
            _ = view.OpenAsync("resimler/");
            Pump(() => files.Items.Count == 2);
            R2Selection.Dragging = new R2Selection("resimler/", [files.Items.Cast<FileRow>().Single(r => !r.IsFolder)]);
            Drop(((Panel)view.FindName("Crumbs")).Children.OfType<Button>().First());
            Pump(() => Status(view) == "1 dosya taşındı.");
            Assert.IsTrue(server.Objects.ContainsKey("gizli.txt"));
            R2Selection.Dragging = null;

            // Kısayola basınca o klasör açılır, üst klasöre çıkınca gelinen klasör seçilir.
            ((RadioButton)view.FindName("TabLocal")).IsChecked = true;
            var list = (ItemsControl)view.FindName("ShortcutList");
            Pump(() => list.Items.OfType<Shortcut>().Any(s => s.Name == "Masaüstü"));
            Assert.AreEqual(Visibility.Collapsed, pane.Visibility);
            Assert.IsTrue(list.Items.OfType<Shortcut>().Any(s => s.Path == @"C:\"));
            var address = (TextBox)view.FindName("Address");
            address.Text = Path.Combine(dir, "resimler");
            address.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(view)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
            Pump(() => files.Items.Count == 1 && ((FileRow)files.Items[0]).Name == "alt");
            Click(view, "UpButton");
            Pump(() => files.SelectedItem is not null);
            StringAssert.Contains(files.SelectedItem.ToString()!, "resimler");
            window.Close();
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void Click(FilesView view, string name) => ((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static string Status(FilesView view) => ((TextBlock)view.FindName("Status")).Text;

    private static void Drop(UIElement target, params string[] paths)
    {
        var args = (DragEventArgs)typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([new DataObject(DataFormats.FileDrop, paths), DragDropKeyStates.None, DragDropEffects.Copy, target, new Point(10, 10)]);
        args.RoutedEvent = DragDrop.DropEvent;
        target.RaiseEvent(args);
    }

    private static void Answer(string button, Action? seen = null)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<ConfirmWindow>().FirstOrDefault(w => w.IsLoaded) is not { } dialog) return;
            timer.Stop();
            seen?.Invoke();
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
