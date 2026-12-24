using System.Globalization;

namespace CFPublish.Core;

/// <summary>Programın dili. Her metnin Türkçesi ve İngilizcesi kullanıldığı yerde yan yana yazılır.</summary>
public static class Lang
{
    private static readonly CultureInfo Turkish = new("tr-TR"), English = new("en-US");

    /// <summary>Tarih, sayı ve sıralama biçimi de programın diline uyar.</summary>
    public static CultureInfo Culture { get; private set; } = Turkish;
    public static bool IsEnglish => Culture == English;

    /// <summary>"tr" ya da "en"; başka bir değerde Windows'un görüntüleme dili Türkçeyse Türkçe, değilse İngilizce.</summary>
    public static void Use(string setting) => Use(setting, CultureInfo.CurrentUICulture);

    internal static void Use(string setting, CultureInfo windows) => Culture = setting switch
    {
        "tr" => Turkish,
        "en" => English,
        _ => windows.TwoLetterISOLanguageName == "tr" ? Turkish : English,
    };

    public static string T(string turkish, string english) => IsEnglish ? english : turkish;
    public static string N(long number) => number.ToString("N0", Culture);
    public static string FileCount(long number) => N(number) + T(" dosya", number == 1 ? " file" : " files");
}
