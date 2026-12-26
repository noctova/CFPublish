using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CFPublish.Core;
using Microsoft.Win32;
using static CFPublish.Core.Lang;

namespace CFPublish;

public partial class App : Application
{
    /// <summary>Testler yalnızca kaynakları yükler; kullanıcının gerçek ayarları ve hesabı açılmaz.</summary>
    internal bool ResourcesOnly { get; init; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (ResourcesOnly) return;
        Lang.Use(SavedLanguage());
        ApplyPalette(Resources);
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => ApplyPalette(Resources));
        DispatcherUnhandledException += OnUnhandled;

        if (e.Args.Contains("--uninstall")) { ShutdownMode = ShutdownMode.OnExplicitShutdown; Installer.UninstallInteractive(); Shutdown(); return; }
        if (Installer.IsSetupFile) { new SetupWindow().Show(); return; }
        ShowMain();
    }

    /// <summary>Ayarlar okunamazsa program Windows'un diliyle açılır.</summary>
    private static string SavedLanguage()
    {
        try { return new SettingsStore(AppState.DataDirectory).Load().Language; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    internal static void ShowMain()
    {
        var window = new MainWindow(AppState.Create());
        Current.MainWindow = window;
        window.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        ConfirmWindow.Info(T("Bir sorun oluştu", "Something went wrong"), ErrorText.For(e.Exception));
    }

    internal static void ApplyPalette(ResourceDictionary r)
    {
        var dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
#if DEBUG
        if (Environment.GetEnvironmentVariable("CFPUBLISH_LIGHT") is not null) { dark = false; Current.ThemeMode = ThemeMode.Light; }
#endif
        void Set(string key, string light, string darkColor)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkColor : light));
            brush.Freeze();
            r[key] = brush;
        }
        Set("PageBg", "#F5F6F2", "#111917");
        Set("SideBg", "#E9ECE6", "#0C1312");
        Set("CardBg", "#FFFFFF", "#192321");
        Set("Line", "#DDE2DB", "#283532");
        Set("ButtonBg", "#DFE5DE", "#293835");
        Set("Ink", "#15211F", "#EDF2EF");
        Set("MutedInk", "#55635F", "#A2B1AC");
        Set("Accent", "#0E5F58", "#5CC9B8");
        Set("OnAccent", "#FFFFFF", "#08211E");
        Set("DangerBg", "#B3261E", "#FF9A8F");
        Set("OnDanger", "#FFFFFF", "#3A0905");
        Set("DangerInk", "#A3211A", "#FFA79D");
        Set("WarnBg", "#FFF0C7", "#3A3015");
    }
}
