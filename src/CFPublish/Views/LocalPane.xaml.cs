using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CFPublish.Core;
using static CFPublish.Core.Lang;

namespace CFPublish.Views;

/// <summary>R2 sekmesinin yanındaki bilgisayar paneli.</summary>
public partial class LocalPane : UserControl
{
    private readonly ObservableCollection<FileRow> _rows = [];
    private Place _place = new(new LocalSource(), "");
    private FileRow? _over;
    private int _load;
    private bool _filling;

    /// <summary>R2'den bırakılanlar ve bırakıldıkları klasör.</summary>
    internal event Action<R2Selection, string>? DownloadRequested;
    internal event Action<string[]>? UploadRequested;
    internal event Action<string>? Failed;
    internal Func<bool> CanTransfer { get; set; } = () => true;

    public LocalPane()
    {
        InitializeComponent();
        Files.ItemsSource = _rows;
        ListDrag.Attach(Files, StartDrag);
    }

    /// <summary>Açık klasör; sürücü listesindeyken boş.</summary>
    public string Folder => _place.History.Current;

    public Task ShowAsync(Place place) { _place = place; return ReloadAsync(); }

    public void SetShortcuts(IEnumerable<Shortcut> items)
    {
        _filling = true;
        Jump.ItemsSource = items.ToList();
        _filling = false;
        MarkShortcut();
    }

    private void MarkShortcut()
    {
        _filling = true;
        Jump.SelectedItem = Jump.Items.OfType<Shortcut>().FirstOrDefault(s => string.Equals(s.Path, Folder, StringComparison.OrdinalIgnoreCase));
        JumpHint.Visibility = Jump.SelectedItem is null ? Visibility.Visible : Visibility.Collapsed;
        _filling = false;
    }

    public async Task ReloadAsync()
    {
        var id = ++_load;
        var path = Folder;
        Address.Text = path;
        BackButton.IsEnabled = _place.History.CanBack;
        UpButton.IsEnabled = path.Length > 0;
        MarkShortcut();
        try
        {
            var page = await _place.Source.ListAsync(path, null, CancellationToken.None);
            if (id != _load) return;
            _rows.Clear();
            foreach (var entry in page.Entries) _rows.Add(new(entry));
            Message.Text = _rows.Count == 0 ? T("Bu klasör boş.", "This folder is empty.") : "";
        }
        catch (Exception ex) { if (id == _load) { _rows.Clear(); Message.Text = ErrorText.For(ex); } }
    }

    internal Task OpenAsync(string path) { _place.History.Go(path); return ReloadAsync(); }

    private async void OnJump(object sender, SelectionChangedEventArgs e) { if (!_filling && Jump.SelectedItem is Shortcut s) await OpenAsync(s.Path); }
    private async void Back(object sender, RoutedEventArgs e) { _place.History.Back(); await ReloadAsync(); }
    private async void Up(object sender, RoutedEventArgs e) => await UpAsync();
    private async Task UpAsync() { if (_place.Source.Parent(Folder) is { } parent) await OpenAsync(parent); }
    private async void Refresh(object sender, RoutedEventArgs e) => await ReloadAsync();

    private async void AddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        try { if (_place.Source.Resolve(Address.Text) is { } path) await OpenAsync(path); }
        catch (Exception ex) when (ex is UserException or ArgumentException or NotSupportedException or IOException) { Failed?.Invoke(ErrorText.For(ex)); }
    }

    private async void OnKey(object sender, KeyEventArgs e)
    {
        // Bu paneldeki tuşlar R2 listesine geçmesin; özellikle Delete.
        if (Address.IsKeyboardFocused || !Files.IsKeyboardFocusWithin) return;
        if (e.Key == Key.Enter && Files.SelectedItem is FileRow row) { e.Handled = true; await ActivateAsync(row); }
        else if (e.Key == Key.Back) { e.Handled = true; await UpAsync(); }
        else if (e.Key == Key.F5) { e.Handled = true; await ReloadAsync(); }
    }

    private async void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && FileRow.At(e.OriginalSource) is { } row) await ActivateAsync(row);
    }

    private async Task ActivateAsync(FileRow row)
    {
        if (row.IsFolder) { await OpenAsync(row.Key); return; }
        try { Shell.OpenFile(row.Key); }
        catch (System.ComponentModel.Win32Exception ex) { Failed?.Invoke(T("Dosya açılamadı: ", "Couldn't open the file: ") + ex.Message); }
    }

    private string[] Selected() => [.. Files.SelectedItems.Cast<FileRow>().Select(r => r.Key)];

    private void OpenMenu(object sender, ContextMenuEventArgs e)
    {
        var paths = Selected();
        if (paths.Length == 0 || Folder.Length == 0) { e.Handled = true; return; }
        var menu = new ContextMenu();
        var upload = new MenuItem { Header = T("R2'ye yükle", "Upload to R2"), IsEnabled = CanTransfer() };
        upload.Click += (_, _) => UploadRequested?.Invoke(paths);
        var show = new MenuItem { Header = T("Windows Gezgini'nde göster", "Show in File Explorer") };
        show.Click += (_, _) => Shell.ShowInExplorer(paths[0]);
        menu.Items.Add(upload);
        menu.Items.Add(show);
        Files.ContextMenu = menu;
    }

    private void StartDrag()
    {
        // Sürücünün tamamı sürüklenmez.
        if (Folder.Length > 0) DragDrop.DoDragDrop(Files, new DataObject(DataFormats.FileDrop, Selected()), DragDropEffects.Copy);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var row = FileRow.At(e.OriginalSource) is { IsFolder: true } r ? r : null;
        var ok = R2Selection.Dragging is not null && CanTransfer() && (row?.Key ?? Folder).Length > 0;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        Mark(ok ? row : null);
        DropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        DropText.Text = T($"\"{(row is not null ? row.Name : Path.GetFileName(Folder) is { Length: > 0 } n ? n : Folder)}\" içine indir", $"Download to \"{(row is not null ? row.Name : Path.GetFileName(Folder) is { Length: > 0 } n2 ? n2 : Folder)}\"");
    }

    private void Mark(FileRow? row)
    {
        if (_over is not null) _over.IsDropTarget = false;
        _over = row;
        if (row is not null) row.IsDropTarget = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) { Mark(null); DropHint.Visibility = Visibility.Collapsed; }

    private void OnDrop(object sender, DragEventArgs e)
    {
        OnDragOver(sender, e);
        var folder = _over?.Key ?? Folder;
        OnDragLeave(sender, e);
        if (e.Effects == DragDropEffects.None || R2Selection.Dragging is not { } selection) return;
        // Bırakma dönsün, sorular ondan sonra gelsin.
        Dispatcher.BeginInvoke(() => DownloadRequested?.Invoke(selection, folder));
    }
}
