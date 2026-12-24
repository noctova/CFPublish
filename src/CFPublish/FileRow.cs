using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CFPublish.Core;

namespace CFPublish;

/// <summary>Dosya listelerindeki bir satır.</summary>
public sealed class FileRow(BrowseEntry entry) : INotifyPropertyChanged
{
    public BrowseEntry Entry => entry;
    public string Name => Entry.Name;
    public string Key => Entry.Path;
    public bool IsFolder => Entry.IsFolder;
    public string Icon => !IsFolder ? TypeIcon(Name) : Entry.Path.EndsWith(":\\", StringComparison.Ordinal) ? "\uEDA2" : "\uE8B7";
    public string SizeText => Entry.Size is { } s ? Format.Size(s) : "";
    public string DateText => Entry.Note is { Length: > 0 } note ? note : Entry.Date is { } d ? Format.Date(d) : "";
    public override string ToString() => Name;

    /// <summary>Sürüklenen dosyalar bu klasörün üzerinde mi?</summary>
    public bool IsDropTarget { get; set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(nameof(IsDropTarget))); } }
    public event PropertyChangedEventHandler? PropertyChanged;

    private static string TypeIcon(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".avif" or ".svg" or ".ico" or ".bmp" or ".psd" => "\uE8B9",
        ".mp4" or ".mkv" or ".mov" or ".webm" or ".avi" => "\uE714",
        ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" => "\uE8D6",
        ".zip" or ".rar" or ".7z" or ".gz" or ".tar" => "\uF012",
        ".html" or ".htm" => "\uE774",
        ".css" or ".js" or ".mjs" or ".ts" or ".json" or ".xml" or ".cs" or ".py" or ".php" => "\uE943",
        _ => "\uE8A5",
    };

    /// <summary>Olayın geldiği liste satırı.</summary>
    public static FileRow? At(object source)
    {
        var item = source as DependencyObject;
        while (item is not null and not ListViewItem) item = item is Visual ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);
        return (item as ListViewItem)?.DataContext as FileRow;
    }
}

/// <summary>Kaynak ile o kaynaktaki gezinti geçmişi.</summary>
public sealed class Place(IBrowseSource source, string start)
{
    public IBrowseSource Source => source;
    public NavHistory History { get; } = new(start);
}

/// <summary>R2'den sürüklenmekte olan satırlar. Uygulama içi bırakma hedefleri bunu tanır.</summary>
internal sealed record R2Selection(string Prefix, IReadOnlyList<FileRow> Rows)
{
    public static R2Selection? Dragging { get; set; }
    public IEnumerable<R2Object> Files => Rows.Where(r => !r.IsFolder).Select(r => new R2Object(r.Key, r.Entry.Size ?? 0, r.Entry.Date ?? DateTimeOffset.UtcNow));
    public IEnumerable<string> Folders => Rows.Where(r => r.IsFolder).Select(r => r.Key);
}

/// <summary>Listeden sürüklemeyi başlatır. Çoklu seçim, seçili bir satırdan tutunca bozulmaz.</summary>
internal static class ListDrag
{
    public static void Attach(ListView list, Action start)
    {
        Point? from = null;
        FileRow? pending = null;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            from = null;
            pending = null;
            if (FileRow.At(e.OriginalSource) is not { } row) return;
            from = e.GetPosition(list);
            if (Keyboard.Modifiers != ModifierKeys.None || e.ClickCount > 1 || list.SelectedItems.Count < 2 || !list.SelectedItems.Contains(row)) return;
            // Seçimi tek satıra indirmek için düğmenin bırakılması beklenir.
            pending = row;
            list.Focus();
            e.Handled = true;
        };
        list.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (pending is not null) list.SelectedItem = pending;
            from = null;
            pending = null;
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (from is not { } p || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(list) - p;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            from = null;
            pending = null;
            // Liste, farenin geçtiği satırları seçmek için fareyi yakalamış olabilir.
            list.ReleaseMouseCapture();
            if (list.SelectedItems.Count > 0) start();
        };
    }
}
