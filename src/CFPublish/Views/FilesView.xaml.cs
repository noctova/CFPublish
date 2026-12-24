using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CFPublish.Core;
using Microsoft.Win32;

namespace CFPublish.Views;

public partial class FilesView : UserControl
{
    private sealed record Row(BrowseEntry Entry)
    {
        public string Name => Entry.Name;
        public string Key => Entry.Path;
        public bool IsFolder => Entry.IsFolder;
        public string Icon => !IsFolder ? TypeIcon(Name) : Entry.Path.EndsWith(":\\", StringComparison.Ordinal) ? "\uEDA2" : "\uE8B7";
        public string SizeText => Entry.Size is { } s ? Format.Size(s) : "";
        public string DateText => Entry.Note is { Length: > 0 } note ? note : Entry.Date is { } d ? Format.Date(d) : "";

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
    }

    private enum SortBy { Default, Name, Size, Date }

    /// <summary>Klasörler her zaman üstte kalır.</summary>
    private sealed class RowComparer(SortBy by, bool descending) : System.Collections.IComparer
    {
        private static readonly System.Globalization.CompareInfo Text = new System.Globalization.CultureInfo("tr-TR").CompareInfo;
        public int Compare(object? x, object? y)
        {
            var (a, b) = ((Row)x!, (Row)y!);
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            var names = Text.Compare(a.Name, b.Name, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering);
            var order = by switch { SortBy.Size => Nullable.Compare(a.Entry.Size, b.Entry.Size), SortBy.Date => Nullable.Compare(a.Entry.Date, b.Entry.Date), _ => names };
            return order == 0 ? names : descending ? -order : order;
        }
    }

    private sealed class Place(IBrowseSource source, string start) { public IBrowseSource Source => source; public NavHistory History { get; } = new(start); }

    private readonly AppState _state;
    private readonly Action _openSettings;
    private readonly ObservableCollection<Row> _rows = [];
    private CancellationTokenSource? _work;
    private Place _local = null!, _r2 = null!, _pages = null!, _place = null!;
    private string? _next;
    private SortBy _sort;
    private bool _descending;
    private (Place? Place, string Path) _shownFolder;
    private ListCollectionView Rows => (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
    private int _load;

    /// <summary>R2'de açık olan klasör; yüklemelerin hedefi. Başka sekmedeyken de geçerlidir.</summary>
    private string Prefix => _r2.History.Current;

    public FilesView(AppState state, Action openSettings)
    {
        InitializeComponent();
        (_state, _openSettings) = (state, openSettings);
        Files.ItemsSource = _rows;
        ResetPlaces();
        state.Changed += async () => { var reset = ResetPlaces(); if (IsLoaded) await Task.WhenAll(reset ? LoadAsync() : Task.CompletedTask, LoadShortcutsAsync()); };
        state.CatalogChanged += FillPicker;
        state.BusyChanged += () => Picker.IsEnabled = _state.BusyWith is null;
        Loaded += async (_, _) => await Task.WhenAll(LoadAsync(), LoadShortcutsAsync());
        // Dar pencerede kısayollar yalnızca simge olarak kalır.
        SizeChanged += (_, _) =>
        {
            var narrow = ActualWidth < 820;
            (Sidebar.Width, Sidebar.Tag, FilterBox.Width, Picker.MaxWidth) = narrow ? (50, "dar", 150, 220) : (216, null, 210, 420);
        };
        ShowSort();
        (state.FilesReady ? TabR2 : TabLocal).IsChecked = true;
    }

    private string _localKey = "?", _r2Key = "?", _siteKey = "?";
    private bool _filling;

    /// <summary>Yalnızca hedefi değişen sekmeyi baştan başlatır. Açık sekme etkilendiyse true döner.</summary>
    private bool ResetPlaces()
    {
        var s = _state.Settings;
        var shown = _place;
        var account = $"{s.AccountId}/{_state.Store.HasToken}/";
        if (_localKey != s.SiteFolder) { _localKey = s.SiteFolder; _local = new(new LocalSource(), Directory.Exists(s.SiteFolder) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(s.SiteFolder)) : ""); }
        var r2 = account + s.Jurisdiction + "/" + s.Bucket;
        if (_r2Key != r2) { _r2Key = r2; _r2 = new(new R2Source(_state.R2, s.Bucket), ""); }
        var site = account + s.SiteKind + "/" + s.ProjectName;
        if (_siteKey != site) { _siteKey = site; _pages = new(new SiteSource(_state.Site, s.ProjectName, _state.Records), ""); }
        PickPlace();
        FillPicker();
        return shown != _place;
    }

    private void FillPicker()
    {
        _filling = true;
        if (_place == _r2)
        {
            Picker.DisplayMemberPath = "";
            Picker.ItemsSource = _state.BucketChoices;
            Picker.SelectedItem = _state.Settings.Bucket;
            System.Windows.Automation.AutomationProperties.SetName(Picker, "Bucket");
        }
        else if (_place == _pages)
        {
            Picker.DisplayMemberPath = "Label";
            Picker.ItemsSource = _state.SiteChoices;
            Picker.SelectedItem = _state.CurrentSite;
            System.Windows.Automation.AutomationProperties.SetName(Picker, "Site");
        }
        _filling = false;
        Picker.IsEnabled = _state.BusyWith is null;
        Picker.Visibility = _place == _local ? Visibility.Collapsed : Visibility.Visible;
        if (_place is null || _place == _local) return;
        var r2 = _place == _r2;
        EmptyTitle.Text = !_state.HasAccount ? "Önce Cloudflare hesabını bağla" : r2 ? "Yukarıdan bir bucket seç" : "Yukarıdan bir site seç";
        EmptyText.Text = !_state.HasAccount ? "API anahtarını ve Hesap Kimliği'ni ayarlardan bir kez gir." : r2 ? _state.BucketsNote : _state.SitesNote;
        EmptyButton.Visibility = _state.HasAccount ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PickItem(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        if (Picker.SelectedItem is SiteTarget site) _state.SelectSite(site);
        else if (Picker.SelectedItem is string bucket) _state.SelectBucket(bucket);
    }

    private async Task LoadShortcutsAsync()
    {
        ShortcutList.ItemsSource = await Shortcuts.LoadAsync(_state.Settings.SiteFolders());
        ShowShortcuts();
    }

    private void ShowShortcuts()
    {
        Sidebar.Visibility = _place == _local ? Visibility.Visible : Visibility.Collapsed;
        var current = _local.History.Current;
        var marked = false;
        // Site klasörü aynı zamanda hızlı erişimde olabilir; yalnızca ilki işaretlenir.
        foreach (var item in ShortcutList.Items.OfType<Shortcut>())
            marked |= item.IsCurrent = !marked && string.Equals(item.Path, current, StringComparison.OrdinalIgnoreCase);
    }

    private async void OpenShortcut(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Shortcut s) await OpenAsync(s.Path);
    }

    private void Sort(object sender, RoutedEventArgs e)
    {
        var by = sender == SortSize ? SortBy.Size : sender == SortDate ? SortBy.Date : SortBy.Name;
        // Boyut ve tarihte ilk tıklama en büyüğü ve en yeniyi öne alır.
        _descending = _sort == by ? !_descending : by != SortBy.Name;
        _sort = by;
        ShowSort();
    }

    private void ShowSort()
    {
        // Yayın listesi her zaman yeniden eskiye gelir.
        var sortable = _place != _pages || _place.History.Current.Length > 0;
        Headers.Visibility = sortable ? Visibility.Visible : Visibility.Collapsed;
        Rows.CustomSort = sortable && _sort != SortBy.Default ? new RowComparer(_sort, _descending) : null;
        foreach (var (button, by, text) in new[] { (SortName, SortBy.Name, "Ad"), (SortSize, SortBy.Size, "Boyut"), (SortDate, SortBy.Date, "Tarih") })
        {
            button.Content = _sort == by ? $"{text} {(_descending ? "↓" : "↑")}" : text;
            System.Windows.Automation.AutomationProperties.SetName(button, $"{text} sütununa göre sırala");
        }
    }

    private void OnFilter(object sender, TextChangedEventArgs e)
    {
        var text = Filter.Text.Trim();
        FilterHint.Visibility = Filter.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        var compare = new System.Globalization.CultureInfo("tr-TR").CompareInfo;
        Rows.Filter = text.Length == 0 ? null : r => compare.IndexOf(((Row)r).Name, text, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;
        if (_rows.Count > 0) ListMessage.Text = Files.Items.Count == 0 ? "Bu klasörde eşleşen öğe yok." : "";
        UpdateButtons();
    }

    private void FilterKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Filter.Clear();
        else if (e.Key is not (Key.Down or Key.Enter)) return;
        e.Handled = true;
        if (Files.Items.Count > 0 && Files.SelectedIndex < 0) Files.SelectedIndex = 0;
        FocusList();
    }

    private void FocusList()
    {
        if (Files.SelectedItem is { } item) { Files.ScrollIntoView(item); Files.UpdateLayout(); if (Files.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem row) { row.Focus(); return; } }
        Files.Focus();
    }

    /// <summary>Seçili ve görünen satırlar. Aramanın gizlediği bir dosya hiçbir işleme katılmaz.</summary>
    private List<Row> Selected() => [.. Files.SelectedItems.Cast<Row>().Where(Files.Items.Contains)];

    private void OpenMenu(object sender, ContextMenuEventArgs e)
    {
        var rows = Selected();
        if (rows.Count == 0) { e.Handled = true; return; }
        var menu = new ContextMenu();
        void Add(string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }
        void Copy(string text, string value) => Add(text, () =>
        {
            try { Clipboard.SetText(value); Say("Kopyalandı.", false); }
            catch (System.Runtime.InteropServices.COMException) { Say("Pano şu an başka bir program tarafından kullanılıyor. Yeniden dene.", true); }
            return Task.CompletedTask;
        });
        if (rows is [var one])
        {
            if (one.IsFolder || one.Entry.Url is not null || _place == _local) Add("Aç", () => ActivateAsync(one.Entry));
            if (_place == _local && _place.History.Current.Length > 0) Add("Windows Gezgini'nde göster", () => { Shell.ShowInExplorer(one.Key); return Task.CompletedTask; });
            if (one.Entry.Url is { } url) Copy("Adresi kopyala", url);
            else if (_place != _pages) Copy("Yolu kopyala", one.Key);
        }
        if (_place == _local) Add("R2'ye yükle", UploadSelectedAsync, UploadButton.IsEnabled);
        if (_place == _r2) Add("Sil", DeleteAsync, DeleteButton.IsEnabled);
        if (menu.Items.Count == 0) { e.Handled = true; return; }
        Files.ContextMenu = menu;
    }

    private void PickPlace() => _place = TabLocal.IsChecked == true ? _local : TabPages.IsChecked == true ? _pages : _r2;

    private async void SwitchSource(object sender, RoutedEventArgs e)
    {
        PickPlace();
        if (_work is null) Say("", false);
        if (IsLoaded) await LoadAsync();
    }

    private async Task LoadAsync(bool append = false)
    {
        var id = ++_load;
        var place = _place;
        var path = place.History.Current;
        // Üst klasöre ya da geri dönünce, çıkılan klasör seçili gelir.
        var from = _shownFolder;
        if (from != (place, path)) Filter.Clear();
        _shownFolder = (place, path);
        ShowShortcuts();
        ShowSort();
        var ready = place == _local || (place == _r2 ? _state.FilesReady : _state.PagesReady);
        Empty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        FillPicker();
        ListCard.Visibility = Actions.Visibility = Crumbs.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        FilterBox.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        AddressBar.Visibility = place == _local || _state.HasAccount ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.Visibility = place == _r2 ? Visibility.Visible : Visibility.Collapsed;
        UploadButton.Visibility = place == _pages ? Visibility.Collapsed : Visibility.Visible;
        UploadButton.Content = place == _local ? "R2'ye yükle" : "Dosya yükle";
        Address.Visibility = Visibility.Collapsed;
        MoreButton.Visibility = Visibility.Collapsed;
        if (!append) { _rows.Clear(); _next = null; ListMessage.Text = "Yükleniyor…"; }
        UpdateButtons();
        if (!ready) return;
        BuildCrumbs();
        try
        {
            var page = await place.Source.ListAsync(path, append ? _next : null, CancellationToken.None);
            if (id != _load) return;
            foreach (var entry in page.Entries) _rows.Add(new(entry));
            _next = page.Next;
            MoreButton.Visibility = _next is null ? Visibility.Collapsed : Visibility.Visible;
            ListMessage.Text = _rows.Count > 0 ? "" : place == _r2 ? "Burada henüz dosya yok.\nYüklemek için dosya ya da klasörleri buraya sürükle."
                : place == _pages ? "Bu projede henüz yayın yok." : "Bu klasör boş.";
            if (Rows.Filter is not null) OnFilter(this, null!);
            if (!append && from.Place == place && _rows.FirstOrDefault(r => r.IsFolder && string.Equals(r.Key, ChildOf(place, path, from.Path), StringComparison.Ordinal)) is { } back)
            {
                Files.SelectedItem = back;
                if (Files.IsKeyboardFocusWithin) FocusList(); else Files.ScrollIntoView(back);
            }
            UpdateButtons();
            if (place == _pages && _work is null)
                Say(path.Length == 0 ? "Cloudflare yayındaki dosyaların listesini vermiyor. Yalnızca CFPublish 0.2 ve sonrasıyla bu bilgisayardan yapılan yayınların içine girilebilir."
                    : "CFPublish'in bu yayını yaparken tuttuğu dosya kaydı. Dosyalar tarayıcıda açılır; Worker sitelerinde yalnızca şu an yayında olan sürümün dosyaları açılabilir.", false);
        }
        catch (Exception ex)
        {
            if (id != _load) return;
            if (append) { Say(ErrorText.For(ex), true); MoreButton.Visibility = Visibility.Visible; } else ListMessage.Text = ErrorText.For(ex);
        }
    }

    /// <summary>"from" yolunun, "folder" içindeki üst klasörü; içinde değilse null.</summary>
    private static string? ChildOf(Place place, string folder, string from)
    {
        for (string? p = from; p is not null; p = place.Source.Parent(p)) if (place.Source.Parent(p) == folder) return p;
        return null;
    }

    private void UpdateButtons()
    {
        var selected = Selected();
        var size = selected.Sum(r => r.Entry.Size ?? 0);
        CountText.Text = _rows.Count == 0 ? "" : $"{Files.Items.Count:N0} öğe" + (_next is not null ? " (devamı var)" : "") + (selected.Count > 0 ? $", {selected.Count:N0} seçili" + (size > 0 ? $" ({Format.Size(size)})" : "") : "");
        BackButton.IsEnabled = _place.History.CanBack;
        ForwardButton.IsEnabled = _place.History.CanForward;
        UpButton.IsEnabled = _place.Source.Parent(_place.History.Current) is not null;
        DeleteButton.IsEnabled = _work is null && selected.Count > 0;
        UploadButton.IsEnabled = _work is null && (_place != _local || (selected.Count > 0 && _place.History.Current.Length > 0 && _state.FilesReady));
    }

    private void BuildCrumbs()
    {
        Crumbs.Children.Clear();
        foreach (var (text, target) in _place.Source.Crumbs(_place.History.Current))
        {
            if (Crumbs.Children.Count > 0) Crumbs.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)FindResource("IconFont"), Style = (Style)FindResource("Muted"), FontSize = 10, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = new TextBlock { Text = text }, Style = (Style)FindResource("Link") };
            System.Windows.Automation.AutomationProperties.SetName(button, text);
            button.Click += async (_, _) => await OpenAsync(target);
            Crumbs.Children.Add(button);
        }
    }

    private async Task OpenAsync(string path)
    {
        _place.History.Go(path);
        if (_work is null) Say("", false);
        await LoadAsync();
        Files.Focus();
    }

    private async Task ActivateAsync(BrowseEntry entry)
    {
        if (entry.IsFolder)
        {
            if (entry.CanOpen) await OpenAsync(entry.Path);
            else Say("Bu yayın CFPublish 0.2 ve sonrasıyla bu bilgisayardan yapılmadığı için dosya listesi yok.", false);
        }
        else if (entry.Url is not null) Shell.OpenUrl(entry.Url);
        else if (_place == _local)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(entry.Path) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception ex) { Say("Dosya açılamadı: " + ex.Message, true); }
        }
    }

    private async void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = e.OriginalSource as DependencyObject;
        while (item is not null and not ListViewItem) item = item is Visual ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);
        if (e.ChangedButton == MouseButton.Left && (item as ListViewItem)?.DataContext is Row row) await ActivateAsync(row.Entry);
    }

    private async void OnMouse(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
        e.Handled = true;
        await StepAsync(e.ChangedButton == MouseButton.XButton1);
    }

    private async Task StepAsync(bool back)
    {
        var history = _place.History;
        if (back ? !history.CanBack : !history.CanForward) return;
        if (back) history.Back(); else history.Forward();
        if (_work is null) Say("", false);
        await LoadAsync();
    }

    private async Task UpAsync() { if (_place.Source.Parent(_place.History.Current) is { } parent) await OpenAsync(parent); }

    private async void OnKey(object sender, KeyEventArgs e)
    {
        if (Address.IsKeyboardFocused) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Filter.Focus(); Filter.SelectAll(); return; }
        if (Filter.IsKeyboardFocused) return;
        var alt = Keyboard.Modifiers == ModifierKeys.Alt;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Func<Task>? action = key switch
        {
            Key.Left when alt => () => StepAsync(true),
            Key.Right when alt => () => StepAsync(false),
            Key.Up when alt => UpAsync,
            Key.Back => UpAsync,
            Key.F5 => RefreshAsync,
            Key.Delete when _place == _r2 && Files.IsKeyboardFocusWithin => DeleteAsync,
            Key.Enter when Files.IsKeyboardFocusWithin && Files.SelectedItem is Row row => () => ActivateAsync(row.Entry),
            Key.L when Keyboard.Modifiers == ModifierKeys.Control => () => { ShowAddress(true); return Task.CompletedTask; },
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        await action();
    }

    private void ShowAddress(bool edit)
    {
        // Pages yolları yayın kimliği içerir; elle yazılacak bir adres değildir.
        edit &= _place != _pages;
        Address.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        Crumbs.Visibility = edit ? Visibility.Hidden : Visibility.Visible;
        if (!edit) return;
        Address.Text = _place.History.Current;
        Address.Focus();
        Address.SelectAll();
    }

    private void EditAddress(object sender, MouseButtonEventArgs e) => ShowAddress(true);
    private void AddressLost(object sender, KeyboardFocusChangedEventArgs e) => ShowAddress(false);

    private async void AddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; ShowAddress(false); Files.Focus(); }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        try { if (_place.Source.Resolve(Address.Text) is { } path) await OpenAsync(path); }
        catch (Exception ex) when (ex is UserException or ArgumentException or NotSupportedException or IOException) { Say(ErrorText.For(ex), true); }
    }

    private bool CanDrop(DragEventArgs e) => _work is null && _place == _r2 && _state.FilesReady && e.Data.GetDataPresent(DataFormats.FileDrop);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var ok = CanDrop(e);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        DropText.Text = $"Bırak, \"{_state.Settings.Bucket}{(Prefix.Length == 0 ? "" : "/" + Prefix.TrimEnd('/'))}\" içine yüklensin";
        DropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
        if (!CanDrop(e) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        // Gezgin, bırakma işlemi dönene kadar bekler; onay penceresi onu kilitlemesin.
        Dispatcher.BeginInvoke(async () => await UploadAsync(paths));
    }

    private async void Pick(object sender, RoutedEventArgs e)
    {
        if (_place == _local) { await UploadSelectedAsync(); return; }
        var dialog = new OpenFileDialog { Multiselect = true, Title = "R2'ye yüklenecek dosyalar" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await UploadAsync(dialog.FileNames);
    }


    private async Task UploadSelectedAsync()
    {
        var rows = Selected();
        var target = _state.Settings.Bucket + (Prefix.Length > 0 ? "/" + Prefix.TrimEnd('/') : "");
        if (rows.Count > 0 && ConfirmWindow.Ask("R2'ye yüklensin mi?", $"Seçtiklerin \"{target}\" içine yüklenir. Başka bir klasöre yüklemek için önce R2 sekmesinde o klasörü aç.", "Yükle", [.. rows.Select(r => r.Name)]))
            await UploadAsync([.. rows.Select(r => r.Key)]);
    }

    internal Task UploadAsync(string[] paths) => RunAsync("Yükleme", async (r2, ct) =>
    {
        Say("Dosyalar denetleniyor…", false);
        var prefix = Prefix;
        var items = await Task.Run(() => UploadPlanner.Plan(paths, prefix), ct);
        if (items.Count == 0) return "Yüklenecek dosya bulunamadı.";

        var existing = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (i, t) => { if (await r2.ExistsAsync(i.Key, t)) existing.Add(i.Key); });
        if (!existing.IsEmpty && !ConfirmWindow.Ask(existing.Count == 1 ? "Dosyanın üzerine yazılsın mı?" : $"{existing.Count:N0} dosyanın üzerine yazılsın mı?",
            $"Bu adlar \"{_state.Settings.Bucket}\" bucket'ında zaten var. Üzerine yazılan eski içerik geri getirilemez.", "Üzerine yaz", [.. existing.Order()], danger: true))
            return "Yükleme yapılmadı.";

        long total = Math.Max(1, items.Sum(i => i.Size)), sent = 0, last = 0;
        var done = 0;
        var failed = new System.Collections.Concurrent.ConcurrentBag<string>();
        void Report()
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref last) < 60 && done < items.Count) return;
            Interlocked.Exchange(ref last, now);
            Dispatcher.BeginInvoke(() =>
            {
                if (_work is null) return;
                Bar.Value = Math.Clamp((double)Interlocked.Read(ref sent) / total, 0, 1);
                Say($"Yükleniyor ({done}/{items.Count} dosya, {Format.Size(Interlocked.Read(ref sent))} / {Format.Size(total)})", false);
            });
        }
        await Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (item, t) =>
        {
            try { await r2.UploadAsync(item, n => { Interlocked.Add(ref sent, n); Report(); }, t); Interlocked.Increment(ref done); }
            catch (Exception ex) when (!t.IsCancellationRequested) { failed.Add($"{item.Key}: {ErrorText.For(ex)}"); }
            Report();
        });
        return Summary(done, "dosya yüklendi", failed);
    });

    private async void Delete(object sender, RoutedEventArgs e) => await DeleteAsync();

    internal Task DeleteAsync()
    {
        var rows = Selected();
        return rows.Count == 0 || _place != _r2 ? Task.CompletedTask : RunAsync("Silme", async (r2, ct) =>
        {
            Say("Silinecekler listeleniyor…", false);
            var keys = new HashSet<string>(rows.Where(r => !r.IsFolder).Select(r => r.Key), StringComparer.Ordinal);
            foreach (var folder in rows.Where(r => r.IsFolder)) keys.UnionWith((await r2.ListAllAsync(folder.Key, ct)).Select(o => o.Key));
            if (keys.Count == 0) return "Silinecek dosya bulunamadı.";
            if (!ConfirmWindow.Ask(keys.Count == 1 ? "Bu dosya silinsin mi?" : $"{keys.Count:N0} dosya silinsin mi?",
                $"\"{_state.Settings.Bucket}\" bucket'ından kalıcı olarak silinir ve geri getirilemez.", keys.Count == 1 ? "Dosyayı sil" : $"{keys.Count:N0} dosyayı sil", [.. keys.Order()], danger: true))
                return "Hiçbir dosya silinmedi.";

            var done = 0;
            var failed = new System.Collections.Concurrent.ConcurrentBag<string>();
            await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (key, t) =>
            {
                try { await r2.DeleteAsync(key, t); Interlocked.Increment(ref done); }
                catch (Exception ex) when (!t.IsCancellationRequested) { failed.Add($"{key}: {ErrorText.For(ex)}"); }
                _ = Dispatcher.BeginInvoke(() => { if (_work is not null) { Bar.Value = (double)done / keys.Count; Say($"Siliniyor ({done}/{keys.Count})", false); } });
            });
            return Summary(done, "dosya silindi", failed);
        });
    }

    private static string Summary(int done, string what, IReadOnlyCollection<string> failed) => failed.Count == 0
        ? $"{done:N0} {what}."
        : throw new UserException($"{done:N0} {what}, {failed.Count:N0} dosyada sorun çıktı. {string.Join(" ", failed.Take(3))}");

    private async Task RunAsync(string name, Func<R2Client, CancellationToken, Task<string>> action)
    {
        if (_work is not null) return;
        _work = new CancellationTokenSource();
        _state.Begin(name);
        Bar.Value = 0;
        Work.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        UpdateButtons();
        string message;
        var error = false;
        try { message = await action(_state.R2(), _work.Token); }
        catch (OperationCanceledException) { message = $"{name} durduruldu. O ana kadar tamamlanan dosyalar geçerli."; }
        catch (Exception ex) { message = ErrorText.For(ex); error = true; }
        _work.Dispose();
        _work = null;
        _state.End(name);
        Work.Visibility = Visibility.Collapsed;
        UpdateButtons();
        Say(message, error);
        if (_place == _r2) await LoadAsync();
    }

    private void Say(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerInk" : "MutedInk");
    }

    private void OnSelection(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private async void Refresh(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async Task RefreshAsync()
    {
        if (_work is null) Say("", false);
        await Task.WhenAll(LoadAsync(), LoadShortcutsAsync(), _state.LoadCatalogAsync());
    }
    private async void Back(object sender, RoutedEventArgs e) => await StepAsync(true);
    private async void Forward(object sender, RoutedEventArgs e) => await StepAsync(false);
    private async void Up(object sender, RoutedEventArgs e) => await UpAsync();
    private async void More(object sender, RoutedEventArgs e) => await LoadAsync(append: true);
    private void Cancel(object sender, RoutedEventArgs e) { CancelButton.IsEnabled = false; _work?.Cancel(); }
    private void OpenSettings(object sender, RoutedEventArgs e) => _openSettings();
}
