using System.Net;
using static CFPublish.Core.Lang;

namespace CFPublish.Core;

/// <summary>İletisi doğrudan kullanıcıya gösterilebilen hata.</summary>
public class UserException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class CloudflareException(HttpStatusCode status, string code, string message) : UserException(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
    public bool IsTransient => (int)Status >= 500 || Status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
    public bool IsAuth => Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}

public static class ErrorText
{
    public static string For(Exception ex) => ex switch
    {
        UserException => ex.Message,
        HttpRequestException => T("Cloudflare'e ulaşılamadı. İnternet bağlantını kontrol edip yeniden dene.", "Couldn't reach Cloudflare. Check your internet connection and try again."),
        TimeoutException => T("Cloudflare zamanında yanıt vermedi. Biraz sonra yeniden dene.", "Cloudflare didn't respond in time. Try again in a little while."),
        UnauthorizedAccessException or IOException => T("Dosya okunamadı ya da yazılamadı: ", "The file couldn't be read or written: ") + ex.Message,
        _ => T("Beklenmeyen bir hata oluştu: ", "Something unexpected went wrong: ") + ex.Message,
    };
}

internal static class Retry
{
    /// <summary>Testlerde beklemeyi kısaltmak için.</summary>
    internal static TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    public static async Task<T> RunAsync<T>(int attempts, Func<Task<T>> action, CancellationToken ct, Func<CloudflareException, Task<bool>>? recover = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await action(); }
            catch (Exception ex) when (!ct.IsCancellationRequested && attempt < attempts)
            {
                var again = ex is HttpRequestException or TimeoutException
                    || ex is CloudflareException { IsTransient: true }
                    || (ex is CloudflareException cf && recover is not null && await recover(cf));
                if (!again) throw;
            }
            await Task.Delay(BaseDelay * Math.Pow(2, attempt - 1), ct);
        }
    }
}
