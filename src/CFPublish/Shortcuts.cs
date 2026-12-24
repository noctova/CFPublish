using System.ComponentModel;
using System.Runtime.InteropServices;
using CFPublish.Core;
using static CFPublish.Core.Lang;

namespace CFPublish;

public sealed record ShortcutHeader(string Text);
public sealed class Shortcut(string name, string path, string icon, string tip) : INotifyPropertyChanged
{
    public string Name => name;
    public string Path => path;
    public string Icon => icon;
    public string Tip => tip;
    /// <summary>Açık olan klasör bu mu?</summary>
    public bool IsCurrent { get; set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(nameof(IsCurrent))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Bilgisayar sekmesinin sol panelindeki kısayollar.</summary>
public static class Shortcuts
{
    // Yollar Windows'tan sorulur; klasörler OneDrive'a ya da başka diske taşınmış olabilir.
    private static (string Name, string Icon, Guid Id)[] Known =>
    [
        (T("Masaüstü", "Desktop"), "\uE7F4", new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641")),
        (T("İndirilenler", "Downloads"), "\uE896", new("374DE290-123F-4565-9164-39C4925E467B")),
        (T("Belgeler", "Documents"), "\uE8A5", new("FDD39AD0-238F-46AF-ADB4-6C85480369C7")),
        (T("Resimler", "Pictures"), "\uE8B9", new("33E28130-4E1E-4676-835A-98395C3BC3BB")),
        (T("Müzik", "Music"), "\uE8D6", new("4BD8D571-6D19-48D3-BE97-422220080E43")),
        (T("Videolar", "Videos"), "\uE714", new("18989B1D-99B5-455B-841C-AB7C74E4DDFC")),
        (T("Kullanıcı klasörü", "User folder"), "\uE77B", new("5E6C858F-0E22-4760-9AFE-EA3317B67173")),
    ];

    /// <summary>Diskleri yoklar, bu yüzden arayüz dışında çağrılır. Bulunmayan klasörler listelenmez.</summary>
    public static async Task<IReadOnlyList<object>> LoadAsync(IReadOnlyList<(string Name, string Folder)> sites)
    {
        var folders = Task.Run(() => Known.Select(k => new Shortcut(k.Name, Locate(k.Id), k.Icon, Locate(k.Id))).Where(s => s.Path.Length > 0 && Directory.Exists(s.Path)).ToList());
        var siteFolders = Task.Run(() => sites.Where(s => Directory.Exists(s.Folder))
            .Select(s => new Shortcut(s.Name, Path.TrimEndingDirectorySeparator(Path.GetFullPath(s.Folder)), "\uE774", s.Folder)).ToList());
        var drives = (await new LocalSource().ListAsync("", null, CancellationToken.None)).Entries
            .Select(d => new Shortcut(d.Name, d.Path, "\uEDA2", $"{d.Path}  {d.Note}".TrimEnd())).ToList();
        List<object> list = [];
        void Add(string title, List<Shortcut> items) { if (items.Count > 0) { list.Add(new ShortcutHeader(title)); list.AddRange(items); } }
        Add(T("Hızlı erişim", "Quick access"), await folders);
        Add(T("Site klasörleri", "Site folders"), await siteFolders);
        Add(T("Sürücüler", "Drives"), drives);
        return list;
    }

    private static string Locate(Guid id)
    {
        var ok = SHGetKnownFolderPath(id, 0, 0, out var pointer) == 0;
        try { return ok ? Marshal.PtrToStringUni(pointer) ?? "" : ""; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, nint token, out nint path);
}
