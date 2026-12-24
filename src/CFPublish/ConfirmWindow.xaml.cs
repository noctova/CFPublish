using System.Windows;

namespace CFPublish;

public enum Existing { Cancel, Skip, Overwrite }

public partial class ConfirmWindow : Window
{
    private ConfirmWindow() => InitializeComponent();

    /// <summary>Onay sorar. Odak her zaman "Vazgeç" düğmesindedir; Enter'a basmak işlemi başlatmaz.</summary>
    public static bool Ask(string title, string body, string action, IReadOnlyList<string>? items = null, bool danger = false, Window? owner = null) =>
        Make(title, body, action, items, danger, owner).ShowDialog() == true;

    public static (bool Ok, bool Option) AskWithOption(string title, string body, string action, string option)
    {
        var w = Make(title, body, action, null, true, null);
        w.Option.Content = option;
        w.Option.Visibility = Visibility.Visible;
        return (w.ShowDialog() == true, w.Option.IsChecked == true);
    }

    /// <summary>Hedefte aynı adlı dosyalar varken sorar.</summary>
    public static Existing AskExisting(string body, IReadOnlyList<string> items)
    {
        var w = Make(items.Count == 1 ? "Dosyanın üzerine yazılsın mı?" : $"{items.Count:N0} dosyanın üzerine yazılsın mı?", body, "Üzerine yaz", items, true, null);
        w.Skip.Visibility = Visibility.Visible;
        var answer = w.ShowDialog();
        return w._skipped ? Existing.Skip : answer == true ? Existing.Overwrite : Existing.Cancel;
    }

    private bool _skipped;
    private void SkipExisting(object sender, RoutedEventArgs e) { _skipped = true; DialogResult = false; }

    public static void Info(string title, string body)
    {
        var w = Make(title, body, "Tamam", null, false, null);
        w.No.Visibility = Visibility.Collapsed;
        w.Yes.IsDefault = w.Yes.IsCancel = true;
        w.ShowDialog();
    }

    private static ConfirmWindow Make(string title, string body, string action, IReadOnlyList<string>? items, bool danger, Window? owner)
    {
        owner ??= Application.Current.MainWindow is { IsVisible: true } main ? main : null;
        var w = new ConfirmWindow { Owner = owner, WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner };
        w.Head.Text = title;
        w.Body.Text = body;
        w.Yes.Content = action;
        if (danger) w.Yes.Style = (Style)w.FindResource("Danger");
        if (items is { Count: > 0 })
        {
            w.Items.Text = string.Join("\n", items.Take(8)) + (items.Count > 8 ? $"\nve {items.Count - 8:N0} dosya daha" : "");
            w.ListBox.Visibility = Visibility.Visible;
        }
        w.Loaded += (_, _) => w.No.Focus();
        return w;
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
