using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CFPublish.Core;
using Microsoft.Win32;
using static CFPublish.Core.Lang;

namespace CFPublish.Views;

public partial class FilesView : UserControl
{
    private enum SortBy { Default, Name, Size, Date }

    /// <summary>Klasörler her zaman üstte kalır.</summary>
    private sealed class RowComparer(SortBy by, bool descending) : System.Collections.IComparer
    {
        private readonly System.Globalization.CompareInfo _text = Culture.CompareInfo;
        public int Compare(object? x, object? y)
        {
            var (a, b) = ((FileRow)x!, (FileRow)y!);
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            var names = _text.Compare(a.Name, b.Name, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering);
            var order = by switch { SortBy.Size => Nullable.Compare(a.Entry.Size, b.Entry.Size), SortBy.Date => Nullable.Compare(a.Entry.Date, b.Entry.Date), _ => names };
            return order == 0 ? names : descending ? -order : order;
        }
    }

    private readonly AppState _state;
    private readonly Action _openSettings;
    private readonly ObservableCollection<FileRow> _rows = [];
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
        ListDrag.Attach(Files, StartDrag);
        Pane.CanTransfer = () => _work is null && _state.FilesReady;
        Pane.DownloadRequested += async (selection, folder) => await DownloadAsync(selection, folder);
        Pane.UploadRequested += async paths => await UploadAsync(paths);
        Pane.Failed += text => Say(text, true);
        // Dar pencerede kısayollar yalnızca simge olarak kalır.
        SizeChanged += (_, _) =>
        {
            var narrow = ActualWidth < 820;
            (Sidebar.Width, Sidebar.Tag) = narrow ? (50, "dar") : (216, null);
            ArrangePanes();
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
        EmptyTitle.Text = !_state.HasAccount ? T("Önce Cloudflare hesabını bağla", "Connect your Cloudflare account first") : r2 ? T("Yukarıdan bir bucket seç", "Choose a bucket above") : T("Yukarıdan bir site seç", "Choose a site above");
        EmptyText.Text = !_state.HasAccount ? T("API anahtarını ve Hesap Kimliği'ni ayarlardan bir kez gir.", "Enter the API token and Account ID once in Settings.") : r2 ? _state.BucketsNote : _state.SitesNote;
        EmptyButton.Visibility = _state.HasAccount ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PickItem(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        if (Picker.SelectedItem is SiteTarget site) _state.SelectSite(site);
        else if (Picker.SelectedItem is string bucket) _state.SelectBucket(bucket);
    }

    /// <summary>R2 sekmesinde bilgisayar panelini açar ya da kapatır; iki panelde adres satırı ikiye bölünür.</summary>
    private void ArrangePanes()
    {
        var r2 = _place == _r2 && _state.FilesReady;
        var dual = r2 && _state.Settings.TwoPanes;
        PaneButton.Visibility = DownloadButton.Visibility = r2 ? Visibility.Visible : Visibility.Collapsed;
        var narrow = ActualWidth < 820;
        Resources["SizeWidth"] = new GridLength(dual ? 72 : 90);
        Resources["DateWidth"] = new GridLength(!dual ? 190 : narrow ? 0 : 125);
        SortDate.Visibility = dual && narrow ? Visibility.Collapsed : Visibility.Visible;
        if (dual != (Pane.Visibility == Visibility.Visible))
        {
            Pane.Visibility = Splitter.Visibility = dual ? Visibility.Visible : Visibility.Collapsed;
            PaneColumn.Width = dual ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            PaneColumn.MinWidth = dual ? 220 : 0;
        }
        foreach (var (element, single, two, span) in new (FrameworkElement, int, int, int)[] { (NavButtons, 0, 0, 1), (CrumbBox, 2, 1, 3) })
        {
            Grid.SetRow(element, dual ? 1 : 0);
            Grid.SetColumn(element, dual ? two : single);
            Grid.SetColumnSpan(element, dual ? span : 1);
        }
        Grid.SetColumn(Picker, dual ? 0 : 1);
        Grid.SetColumnSpan(Picker, dual ? 3 : 1);
        NavButtons.Margin = new Thickness(0, dual ? 8 : 0, 0, 0);
        CrumbBox.Margin = new Thickness(8, dual ? 8 : 0, 0, 0);
        Picker.Margin = new Thickness(dual ? 0 : 8, 0, 0, 0);
        Picker.MaxWidth = dual ? double.PositiveInfinity : narrow ? 220 : 420;
        FilterBox.Width = narrow ? 130 : dual ? 170 : 210;
    }

    private async void TogglePane(object sender, RoutedEventArgs e)
    {
        _state.Settings.TwoPanes = !_state.Settings.TwoPanes;
        try { _state.Store.Save(_state.Settings); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(ErrorText.For(ex), true); }
        await LoadAsync();
    }

    private async Task LoadShortcutsAsync()
    {
        ShortcutList.ItemsSource = await Shortcuts.LoadAsync(_state.Settings.SiteFolders());
        ShowShortcuts();
        Pane.SetShortcuts(ShortcutList.Items.OfType<Shortcut>());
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
        foreach (var (button, by, text) in new[] { (SortName, SortBy.Name, T("Ad", "Name")), (SortSize, SortBy.Size, T("Boyut", "Size")), (SortDate, SortBy.Date, T("Tarih", "Date")) })
        {
            button.Content = _sort == by ? $"{text} {(_descending ? "↓" : "↑")}" : text;
            System.Windows.Automation.AutomationProperties.SetName(button, T($"{text} sütununa göre sırala", $"Sort by {text}"));
        }
    }

    private void OnFilter(object sender, TextChangedEventArgs e)
    {
        var text = Filter.Text.Trim();
        FilterHint.Visibility = Filter.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        var compare = Culture.CompareInfo;
        Rows.Filter = text.Length == 0 ? null : r => compare.IndexOf(((FileRow)r).Name, text, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;
        if (_rows.Count > 0) ListMessage.Text = Files.Items.Count == 0 ? T("Bu klasörde eşleşen öğe yok.", "Nothing in this folder matches.") : "";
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
    private List<FileRow> Selected() => [.. Files.SelectedItems.Cast<FileRow>().Where(Files.Items.Contains)];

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
        void Copy(string text, string value) => Add(text, () => { PutOnClipboard(value, T("Kopyalandı.", "Copied.")); return Task.CompletedTask; });
        if (rows is [var one])
        {
            if (one.IsFolder || one.Entry.Url is not null || _place == _local) Add(T("Aç", "Open"), () => ActivateAsync(one.Entry));
            if (_place == _local && _place.History.Current.Length > 0) Add(T("Windows Gezgini'nde göster", "Show in File Explorer"), () => { Shell.ShowInExplorer(one.Key); return Task.CompletedTask; });
            if (one.Entry.Url is { } url) Copy(T("Adresi kopyala", "Copy address"), url);
            else if (_place != _pages) Copy(T("Yolu kopyala", "Copy path"), one.Key);
        }
        if (_place == _local) Add(T("R2'ye yükle", "Upload to R2"), UploadSelectedAsync, UploadButton.IsEnabled);
        if (_place == _r2 && rows.Where(r => !r.IsFolder).Select(r => r.Key).ToList() is { Count: > 0 } keys)
            Add(keys.Count == 1 ? T("URL'yi kopyala", "Copy URL") : T($"{keys.Count} URL'yi kopyala", $"Copy {keys.Count} URLs"), () => CopyUrlsAsync(keys));
        if (_place == _r2) Add(T("İndir", "Download"), () => DownloadSelectedAsync(), DownloadButton.IsEnabled);
        if (_place == _r2) Add(T("Sil", "Delete"), DeleteAsync, DeleteButton.IsEnabled);
        if (menu.Items.Count == 0) { e.Handled = true; return; }
        Files.ContextMenu = menu;
    }

    /// <summary>Testler kullanıcının panosunu değiştirmesin diye ayrı.</summary>
    internal Action<string> SetClipboard { get; set; } = Clipboard.SetText;

    private void PutOnClipboard(string value, string done)
    {
        try { SetClipboard(value); Say(done, false); }
        catch (System.Runtime.InteropServices.COMException) { Say(T("Pano şu an başka bir program tarafından kullanılıyor. Yeniden dene.", "Another program is using the clipboard right now. Try again."), true); }
    }

    /// <summary>Dosyaların tarayıcıda açılan adreslerini kopyalar. Bucket herkese açık değilse çalışmayan bir adres vermek yerine nedenini söyler.</summary>
    internal async Task CopyUrlsAsync(IReadOnlyList<string> keys)
    {
        var bucket = _state.Settings.Bucket;
        PublicAddress? address;
        try { address = await PublicAddress.FindAsync(_state.Api(), bucket, _state.Settings.Jurisdiction, CancellationToken.None); }
        catch (Exception ex) { Say(ErrorText.For(ex), true); return; }
        if (address is not null)
        {
            PutOnClipboard(string.Join(Environment.NewLine, keys.Select(address.UrlOf)), (keys.Count == 1 ? T("URL kopyalandı.", "URL copied.") : T($"{keys.Count} URL kopyalandı.", $"{keys.Count} URLs copied."))
                + (address.IsDevelopment ? T(" Bu r2.dev adresi hız sınırlıdır; kalıcı kullanım için bucket'a özel alan adı bağla.", " This r2.dev address is rate-limited; connect a custom domain to the bucket for regular use.") : ""));
            return;
        }
        if (ConfirmWindow.Ask(T("Bu bucket herkese açık değil", "This bucket isn't public"),
            T($"\"{bucket}\" bucket'ının çalışan bir herkese açık adresi yok, bu yüzden kopyalanacak bir URL de yok. Cloudflare'de bucket'ın Settings bölümünden özel alan adı bağlayabilir ya da r2.dev adresini açabilirsin. Dikkat: bunu yapınca bucket'taki bütün dosyalar, adresini bilen herkese açılır.",
              $"The bucket \"{bucket}\" has no working public address, so there is no URL to copy. In Cloudflare you can connect a custom domain or turn on the r2.dev address in the bucket's Settings. Note: this makes every file in the bucket available to anyone who knows its address."),
            T("Cloudflare'de aç", "Open in Cloudflare")))
            Shell.OpenUrl("https://dash.cloudflare.com/?to=/:account/r2/overview");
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
        ArrangePanes();
        ShowSort();
        if (!append && Pane.Visibility == Visibility.Visible) _ = Pane.ShowAsync(_local);
        var ready = place == _local || (place == _r2 ? _state.FilesReady : _state.PagesReady);
        Empty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        FillPicker();
        ListCard.Visibility = Actions.Visibility = Crumbs.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        FilterBox.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        AddressBar.Visibility = place == _local || _state.HasAccount ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.Visibility = place == _r2 ? Visibility.Visible : Visibility.Collapsed;
        UploadButton.Visibility = place == _pages ? Visibility.Collapsed : Visibility.Visible;
        UploadButton.Content = place == _local ? T("R2'ye yükle", "Upload to R2") : T("Dosya yükle", "Upload");
        Address.Visibility = Visibility.Collapsed;
        MoreButton.Visibility = Visibility.Collapsed;
        if (!append) { _rows.Clear(); _next = null; ListMessage.Text = T("Yükleniyor…", "Loading…"); }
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
            ListMessage.Text = _rows.Count > 0 ? "" : place == _r2 ? T("Burada henüz dosya yok.\nYüklemek için dosya ya da klasörleri buraya sürükle.", "No files here yet.\nDrag files or folders here to upload them.")
                : place == _pages ? T("Bu projede henüz yayın yok.", "This project has no deployments yet.") : T("Bu klasör boş.", "This folder is empty.");
            if (Rows.Filter is not null) OnFilter(this, null!);
            if (!append && from.Place == place && _rows.FirstOrDefault(r => r.IsFolder && string.Equals(r.Key, ChildOf(place, path, from.Path), StringComparison.Ordinal)) is { } back)
            {
                Files.SelectedItem = back;
                if (Files.IsKeyboardFocusWithin) FocusList(); else Files.ScrollIntoView(back);
            }
            UpdateButtons();
            if (place == _pages && _work is null)
                Say(path.Length == 0 ? T("Cloudflare yayındaki dosyaların listesini vermiyor. Yalnızca CFPublish 0.2 ve sonrasıyla bu bilgisayardan yapılan yayınların içine girilebilir.", "Cloudflare doesn't list the files in a deployment. You can only look inside deployments made from this computer with CFPublish 0.2 or later.")
                    : T("CFPublish'in bu yayını yaparken tuttuğu dosya kaydı. Dosyalar tarayıcıda açılır; Worker sitelerinde yalnızca şu an yayında olan sürümün dosyaları açılabilir.", "This is the file record CFPublish kept when it published this deployment. Files open in the browser; for Worker sites, only files of the version that is live now can be opened."), false);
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
        CountText.Text = _rows.Count == 0 ? "" : T($"{N(Files.Items.Count)} öğe", $"{N(Files.Items.Count)} {(Files.Items.Count == 1 ? "item" : "items")}") + (_next is not null ? T(" (devamı var)", " (more available)") : "") + (selected.Count > 0 ? T($", {N(selected.Count)} seçili", $", {N(selected.Count)} selected") + (size > 0 ? $" ({Format.Size(size)})" : "") : "");
        BackButton.IsEnabled = _place.History.CanBack;
        ForwardButton.IsEnabled = _place.History.CanForward;
        UpButton.IsEnabled = _place.Source.Parent(_place.History.Current) is not null;
        DownloadButton.IsEnabled = DeleteButton.IsEnabled = _work is null && selected.Count > 0;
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
            if (_place == _r2) (button.Tag, button.AllowDrop) = (target, true);
            button.Click += async (_, _) => await OpenAsync(target);
            Crumbs.Children.Add(button);
        }
    }

    internal async Task OpenAsync(string path)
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
            else Say(T("Bu yayın CFPublish 0.2 ve sonrasıyla bu bilgisayardan yapılmadığı için dosya listesi yok.", "There is no file list, because this deployment wasn't made from this computer with CFPublish 0.2 or later."), false);
        }
        else if (entry.Url is not null) Shell.OpenUrl(entry.Url);
        else if (_place == _local)
        {
            try { Shell.OpenFile(entry.Path); }
            catch (System.ComponentModel.Win32Exception ex) { Say(T("Dosya açılamadı: ", "Couldn't open the file: ") + ex.Message, true); }
        }
    }

    private async void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && FileRow.At(e.OriginalSource) is { } row) await ActivateAsync(row.Entry);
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
        if (Address.IsKeyboardFocused || Pane.IsKeyboardFocusWithin) return;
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
            Key.Enter when Files.IsKeyboardFocusWithin && Files.SelectedItem is FileRow row => () => ActivateAsync(row.Entry),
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

    private void StartDrag()
    {
        var rows = Selected();
        if (rows.Count == 0) return;
        if (_place == _local)
        {
            // Sürücünün tamamı sürüklenmez.
            if (_place.History.Current.Length > 0) DragDrop.DoDragDrop(Files, new DataObject(DataFormats.FileDrop, rows.Select(r => r.Key).ToArray()), DragDropEffects.Copy);
            return;
        }
        if (_place != _r2) return;
        var selection = new R2Selection(Prefix, rows);
        try
        {
            var client = _state.R2();
            R2Selection.Dragging = selection;
            new ShellDrag(client, ct => DownloadPlanner.PlanAsync(client, selection.Files.ToList(), selection.Folders.ToList(), selection.Prefix, ct), (text, error) => { if (_work is null) Say(text, error); }).Run();
        }
        catch (UserException ex) { Say(ex.Message, true); }
        finally { R2Selection.Dragging = null; }
    }

    private FileRow? _over;

    /// <summary>Farenin altındaki klasör: klasör satırı, adres yolundaki bir bölüm ya da açık klasör.</summary>
    private (string Path, FileRow? Row) TargetAt(object source)
    {
        if (FileRow.At(source) is { IsFolder: true } row && _rows.Contains(row)) return (row.Key, row);
        for (var e = source as DependencyObject; e is not null && e != this; e = e is Visual ? VisualTreeHelper.GetParent(e) : LogicalTreeHelper.GetParent(e))
            if (e is Button { Tag: string path } && Crumbs.IsAncestorOf(e)) return (path, null);
        return (Prefix, null);
    }

    private DragDropEffects EffectFor(DragEventArgs e, string target)
    {
        if (_work is not null || _place != _r2 || !_state.FilesReady) return DragDropEffects.None;
        if (R2Selection.Dragging is { } moving)
            return moving.Folders.Any(f => target.StartsWith(f, StringComparison.Ordinal)) || target == moving.Prefix ? DragDropEffects.None
                : e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) ? DragDropEffects.Copy : DragDropEffects.Move;
        return e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void Mark(FileRow? row)
    {
        if (_over is not null) _over.IsDropTarget = false;
        _over = row;
        if (row is not null) row.IsDropTarget = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var (target, row) = TargetAt(e.OriginalSource);
        e.Effects = EffectFor(e, target);
        var ok = e.Effects != DragDropEffects.None;
        Mark(ok ? row : null);
        var place = Where(target);
        DropText.Text = R2Selection.Dragging is null ? T($"\"{place}\" içine yükle", $"Upload to \"{place}\"")
            : e.Effects == DragDropEffects.Move ? T($"\"{place}\" içine taşı (Ctrl ile kopyala)", $"Move to \"{place}\" (Ctrl to copy)") : T($"\"{place}\" içine kopyala", $"Copy to \"{place}\"");
        DropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
    }

    private string Where(string prefix) => _state.Settings.Bucket + (prefix.Length == 0 ? "" : "/" + prefix.TrimEnd('/'));

    private void OnDragLeave(object sender, DragEventArgs e) { Mark(null); DropHint.Visibility = Visibility.Collapsed; }

    private void OnDrop(object sender, DragEventArgs e)
    {
        OnDragLeave(sender, e);
        e.Handled = true;
        var (target, _) = TargetAt(e.OriginalSource);
        e.Effects = EffectFor(e, target);
        if (e.Effects == DragDropEffects.None) return;
        // Gezgin, bırakma işlemi dönene kadar bekler; onay penceresi onu kilitlemesin.
        if (R2Selection.Dragging is { } moving) { var move = e.Effects == DragDropEffects.Move; Dispatcher.BeginInvoke(async () => await RelocateAsync(moving, target, move)); }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Dispatcher.BeginInvoke(async () => await UploadAsync(paths, target));
    }

    private async void Pick(object sender, RoutedEventArgs e)
    {
        if (_place == _local) { await UploadSelectedAsync(); return; }
        var dialog = new OpenFileDialog { Multiselect = true, Title = T("R2'ye yüklenecek dosyalar", "Files to upload to R2") };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await UploadAsync(dialog.FileNames);
    }


    private async Task UploadSelectedAsync()
    {
        var rows = Selected();
        var target = _state.Settings.Bucket + (Prefix.Length > 0 ? "/" + Prefix.TrimEnd('/') : "");
        if (rows.Count > 0 && ConfirmWindow.Ask(T("R2'ye yüklensin mi?", "Upload to R2?"), T($"Seçtiklerin \"{target}\" içine yüklenir. Başka bir klasöre yüklemek için önce R2 sekmesinde o klasörü aç.", $"Your selection will be uploaded to \"{target}\". To upload to another folder, open that folder in the R2 tab first."), T("Yükle", "Upload"), [.. rows.Select(r => r.Name)]))
            await UploadAsync([.. rows.Select(r => r.Key)]);
    }

    internal Task UploadAsync(string[] paths, string? folder = null)
    {
        var prefix = folder ?? Prefix;
        return RunAsync(T("Yükleme", "Upload"), async (r2, ct) =>
        {
            Say(T("Dosyalar denetleniyor…", "Checking files…"), false);
            var items = await Task.Run(() => UploadPlanner.Plan(paths, prefix), ct);
            if (items.Count == 0) return T("Yüklenecek dosya bulunamadı.", "No files found to upload.");
            var existing = await ExistingAsync(r2, items.Select(i => i.Key), ct);
            if (Resolve(existing, T($"Bu adlar \"{_state.Settings.Bucket}\" bucket'ında zaten var. Üzerine yazılan eski içerik geri getirilemez.", $"These names already exist in the bucket \"{_state.Settings.Bucket}\". Overwritten content can't be recovered."), ref items, i => i.Key) == Existing.Cancel) return T("Yükleme yapılmadı.", "Nothing was uploaded.");
            return await TransferAsync(items, i => i.Size, i => i.Key, T("Yükleniyor", "Uploading"), T(" yüklendi", " uploaded"), r2.UploadAsync, ct);
        });
    }

    private async void Download(object sender, RoutedEventArgs e) => await DownloadSelectedAsync();

    private async Task DownloadSelectedAsync()
    {
        var selection = new R2Selection(Prefix, Selected());
        if (selection.Rows.Count == 0) return;
        var folder = Pane.Visibility == Visibility.Visible ? Pane.Folder : "";
        if (folder.Length == 0)
        {
            var dialog = new OpenFolderDialog { Title = T("Nereye indirilsin?", "Where should the files be downloaded?") };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            folder = dialog.FolderName;
        }
        await DownloadAsync(selection, folder);
    }

    internal Task DownloadAsync(R2Selection selection, string folder) => RunAsync(T("İndirme", "Download"), async (r2, ct) =>
    {
        Say(T("Dosyalar listeleniyor…", "Listing files…"), false);
        var plan = await DownloadPlanner.PlanAsync(r2, selection.Files, selection.Folders, selection.Prefix, ct);
        IReadOnlyList<DownloadItem> items = [.. plan.Where(i => !i.IsFolder)];
        string Target(DownloadItem i) => Path.Combine(folder, i.RelativePath);
        var existing = await Task.Run(() => items.Where(i => File.Exists(Target(i))).Select(i => i.Key).ToHashSet(StringComparer.Ordinal), ct);
        if (Resolve(existing, T($"Bu adlar \"{folder}\" klasöründe zaten var. Üzerine yazılan eski dosya geri getirilemez.", $"These names already exist in the folder \"{folder}\". Overwritten files can't be recovered."), ref items, i => i.Key) == Existing.Cancel) return T("İndirme yapılmadı.", "Nothing was downloaded.");
        await Task.Run(() =>
        {
            foreach (var i in plan) Directory.CreateDirectory(i.IsFolder ? Target(i) : Path.GetDirectoryName(Target(i))!);
        }, ct);
        return await TransferAsync(items, i => i.Size, i => i.Key, T("İndiriliyor", "Downloading"), T($" indirildi: {folder}", $" downloaded to {folder}"),
            (i, received, t) => r2.DownloadAsync(i.Key, Target(i), existing.Contains(i.Key), i.Modified, received, t), ct);
    });

    /// <summary>R2 içinde taşır ya da kopyalar.</summary>
    internal Task RelocateAsync(R2Selection selection, string target, bool move) => RunAsync(move ? T("Taşıma", "Move") : T("Kopyalama", "Copy"), async (r2, ct) =>
    {
        Say(T("Dosyalar listeleniyor…", "Listing files…"), false);
        var items = await MovePlanner.PlanAsync(r2, selection.Files, selection.Folders, target, ct);
        var existing = await ExistingAsync(r2, items.Select(i => i.Target), ct);
        if (Resolve(existing, T($"Bu adlar \"{Where(target)}\" içinde zaten var. Üzerine yazılan eski içerik geri getirilemez.", $"These names already exist in \"{Where(target)}\". Overwritten content can't be recovered."), ref items, i => i.Target) == Existing.Cancel) return move ? T("Taşıma yapılmadı.", "Nothing was moved.") : T("Kopyalama yapılmadı.", "Nothing was copied.");
        return await TransferAsync(items, _ => 1, i => i.Source, move ? T("Taşınıyor", "Moving") : T("Kopyalanıyor", "Copying"), move ? T(" taşındı", " moved") : T(" kopyalandı", " copied"), async (i, done, t) =>
        {
            if (move) await r2.MoveAsync(i.Source, i.Target, existing.Contains(i.Target), t);
            else await r2.CopyAsync(i.Source, i.Target, existing.Contains(i.Target), t);
            done(1);
        }, ct, showBytes: false);
    });

    private static async Task<HashSet<string>> ExistingAsync(R2Client r2, IEnumerable<string> keys, CancellationToken ct)
    {
        var existing = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (key, t) => { if (await r2.ExistsAsync(key, t)) existing.Add(key); });
        return [.. existing];
    }

    /// <summary>Aynı adlı dosyalar varsa ne yapılacağını sorar; atlanacaksa onları listeden çıkarır.</summary>
    private static Existing Resolve<TItem>(HashSet<string> existing, string body, ref IReadOnlyList<TItem> items, Func<TItem, string> key)
    {
        if (existing.Count == 0) return Existing.Overwrite;
        var answer = ConfirmWindow.AskExisting(body, [.. existing.Order()]);
        if (answer == Existing.Skip) items = [.. items.Where(i => !existing.Contains(key(i)))];
        return answer;
    }

    /// <summary>Dosyaları dörder dörder aktarır, ilerlemeyi gösterir. Bir dosyadaki hata diğerlerini durdurmaz.</summary>
    private async Task<string> TransferAsync<TItem>(IReadOnlyList<TItem> items, Func<TItem, long> size, Func<TItem, string> name, string verb, string finished, Func<TItem, Action<long>, CancellationToken, Task> work, CancellationToken ct, bool showBytes = true)
    {
        long total = Math.Max(1, items.Sum(size)), sent = 0, last = 0;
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
                Say($"{verb} ({done}/{items.Count} {T("dosya", "files")}" + (showBytes ? $", {Format.Size(Interlocked.Read(ref sent))} / {Format.Size(total)})" : ")"), false);
            });
        }
        Report();
        await Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (item, t) =>
        {
            try { await work(item, n => { Interlocked.Add(ref sent, n); Report(); }, t); Interlocked.Increment(ref done); }
            catch (Exception ex) when (!t.IsCancellationRequested) { failed.Add($"{name(item)}: {ErrorText.For(ex)}"); }
            Report();
        });
        return Summary(done, finished, failed);
    }

    private async void Delete(object sender, RoutedEventArgs e) => await DeleteAsync();

    internal Task DeleteAsync()
    {
        var rows = Selected();
        return rows.Count == 0 || _place != _r2 ? Task.CompletedTask : RunAsync(T("Silme", "Delete"), async (r2, ct) =>
        {
            Say(T("Silinecekler listeleniyor…", "Listing what will be deleted…"), false);
            var keys = new HashSet<string>(rows.Where(r => !r.IsFolder).Select(r => r.Key), StringComparer.Ordinal);
            foreach (var folder in rows.Where(r => r.IsFolder)) keys.UnionWith((await r2.ListAllAsync(folder.Key, ct)).Select(o => o.Key));
            if (keys.Count == 0) return T("Silinecek dosya bulunamadı.", "No files found to delete.");
            if (!ConfirmWindow.Ask(keys.Count == 1 ? T("Bu dosya silinsin mi?", "Delete this file?") : T($"{FileCount(keys.Count)} silinsin mi?", $"Delete {FileCount(keys.Count)}?"),
                T($"\"{_state.Settings.Bucket}\" bucket'ından kalıcı olarak silinir ve geri getirilemez.", $"Permanently deleted from the bucket \"{_state.Settings.Bucket}\". This can't be undone."), keys.Count == 1 ? T("Dosyayı sil", "Delete file") : T($"{FileCount(keys.Count)}yı sil", $"Delete {FileCount(keys.Count)}"), [.. keys.Order()], danger: true))
                return T("Hiçbir dosya silinmedi.", "No files were deleted.");

            var done = 0;
            var failed = new System.Collections.Concurrent.ConcurrentBag<string>();
            await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (key, t) =>
            {
                try { await r2.DeleteAsync(key, t); Interlocked.Increment(ref done); }
                catch (Exception ex) when (!t.IsCancellationRequested) { failed.Add($"{key}: {ErrorText.For(ex)}"); }
                _ = Dispatcher.BeginInvoke(() => { if (_work is not null) { Bar.Value = (double)done / keys.Count; Say(T($"Siliniyor ({done}/{keys.Count})", $"Deleting ({done}/{keys.Count})"), false); } });
            });
            return Summary(done, T(" silindi", " deleted"), failed);
        });
    }

    private static string Summary(int done, string ending, IReadOnlyCollection<string> failed) => failed.Count == 0
        ? $"{FileCount(done)}{ending}."
        : throw new UserException(T($"{FileCount(done)}{ending}, {FileCount(failed.Count)}da sorun çıktı. {string.Join(" ", failed.Take(3))}", $"{FileCount(done)}{ending}, {FileCount(failed.Count)} had problems. {string.Join(" ", failed.Take(3))}"));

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
        catch (OperationCanceledException) { message = T($"{name} durduruldu. O ana kadar tamamlanan dosyalar geçerli.", $"{name} stopped. Files completed before that are kept as they are."); }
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
