namespace CFPublish.Core;

public static class WebAddress
{
    /// <summary>Yazılan metni site adresine çevirir. Yalnızca http ve https; dosya, betik ve başka şemalar kabul edilmez.</summary>
    public static string? Parse(string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0 || typed.Any(char.IsWhiteSpace)) return null;
        if (!typed.Contains("://", StringComparison.Ordinal)) typed = "https://" + typed;
        return Uri.TryCreate(typed, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;
    }
}
