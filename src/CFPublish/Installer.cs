using System.Diagnostics;
using CFPublish.Core;
using Microsoft.Win32;
using static CFPublish.Core.Lang;

namespace CFPublish;

/// <summary>Tek dosyalık programın kendini kullanıcı hesabına kurması ve kaldırması. Yönetici izni gerekmez.</summary>
internal static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CFPublish";
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CFPublish");
    private static string Program => Path.Combine(Folder, "CFPublish.exe");
    private static string StartLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CFPublish.lnk");
    private static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CFPublish.lnk");

    /// <summary>İndirilen dosyanın adı "CFPublish-Kurulum.exe" ya da "CFPublish-Setup.exe"; kurulan kopyanınki "CFPublish.exe".</summary>
    public static bool IsSetupFile => Path.GetFileName(Environment.ProcessPath ?? "") is var name
        && (name.Contains("Kurulum", StringComparison.OrdinalIgnoreCase) || name.Contains("Setup", StringComparison.OrdinalIgnoreCase));

    public static void CopyProgram()
    {
        Directory.CreateDirectory(Folder);
        var temp = Program + ".yeni";
        File.Copy(Environment.ProcessPath!, temp, true);
        File.Move(temp, Program, true);
    }

    public static void Register(bool desktop)
    {
        Shortcut(StartLink);
        if (desktop) Shortcut(DesktopLink);
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "CFPublish");
        key.SetValue("DisplayVersion", typeof(Installer).Assembly.GetName().Version!.ToString(3));
        key.SetValue("Publisher", "CFPublish");
        key.SetValue("DisplayIcon", Program);
        key.SetValue("InstallLocation", Folder);
        key.SetValue("UninstallString", $"\"{Program}\" --uninstall");
        key.SetValue("EstimatedSize", (int)(new FileInfo(Program).Length / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public static void StartInstalled() => Process.Start(new ProcessStartInfo(Program) { UseShellExecute = true, WorkingDirectory = Folder })?.Dispose();

    public static void UninstallInteractive()
    {
        var (ok, wipe) = ConfirmWindow.AskWithOption(T("CFPublish kaldırılsın mı?", "Uninstall CFPublish?"), T("Program ve kısayolları bu bilgisayardan kaldırılır. Cloudflare'deki siten ve dosyaların etkilenmez.", "The program and its shortcuts will be removed from this computer. Your site and files on Cloudflare won't be affected."),
            T("Kaldır", "Uninstall"), T("Ayarlarımı ve kayıtlı API anahtarımı da sil", "Also delete my settings and saved API token"));
        if (!ok) return;
        if (Process.GetProcessesByName("CFPublish").Any(p => p.Id != Environment.ProcessId))
        {
            ConfirmWindow.Info(T("CFPublish hâlâ açık", "CFPublish is still open"), T("Açık CFPublish penceresini kapatıp kaldırmayı yeniden başlat.", "Close the CFPublish window and start the uninstall again."));
            return;
        }
        File.Delete(StartLink);
        File.Delete(DesktopLink);
        if (wipe)
        {
            var data = SettingsStore.DefaultDirectory;
            foreach (var name in new[] { "token.bin", "settings.json" }) File.Delete(Path.Combine(data, name));
            var records = Path.Combine(data, "yayinlar");
            if (Directory.Exists(records)) Directory.Delete(records, true);
            if (Directory.Exists(data) && !Directory.EnumerateFileSystemEntries(data).Any()) Directory.Delete(data);
        }
        // Yalnızca program içi tarayıcının geçici dosyaları; kişisel ayar içermez.
        try
        {
            if (Directory.Exists(AppState.BrowserDirectory)) Directory.Delete(AppState.BrowserDirectory, true);
            if (Path.GetDirectoryName(AppState.BrowserDirectory) is { } parent && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        if (!string.Equals(Environment.ProcessPath, Program, StringComparison.OrdinalIgnoreCase)) return;
        // Çalışan program kendini silemez; kapandıktan sonra dosyası, ardından yalnızca boşsa klasörü silinir.
        Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c ping -n 4 127.0.0.1 >nul & del /q \"{Program}\" & rd \"{Folder}\"")
        { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })?.Dispose();
    }

    private static void Shortcut(string path)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = Program;
        link.WorkingDirectory = Folder;
        link.Description = T("Cloudflare Pages ve R2 yöneticisi", "Cloudflare Pages and R2 manager");
        link.Save();
    }
}
