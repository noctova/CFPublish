namespace CFPublish.Core;

/// <summary>Yayın yapılabilen bir yer: Pages projesi ya da yalnızca statik dosya sunan bir Worker.</summary>
/// <param name="Blocked">Yayın yapılamıyorsa nedeni.</param>
public sealed record SiteTarget(string Kind, string Name, string? Domain = null, string? Blocked = null)
{
    public const string Pages = "pages", Worker = "worker";
    public bool CanPublish => Blocked is null;
    /// <summary>Yayındaki sitenin adresi; bilinmiyorsa null.</summary>
    public string? Url => string.IsNullOrEmpty(Domain) ? null : "https://" + Domain;
    public string Label => $"{Name}  ({string.Join(", ", new[] { Kind == Worker ? "Worker" : "Pages", Domain, Blocked }.Where(x => !string.IsNullOrEmpty(x)))})";
    // Ekran okuyucular seçim kutusundaki öğeyi bu metinle okur.
    public override string ToString() => Label;
}

public interface ISite
{
    Task<PublishResult> PublishAsync(SiteScan scan, IProgress<PublishProgress> progress, CancellationToken ct);
    /// <summary>Yeniden eskiye yayınlar, 10'ar 10'ar.</summary>
    Task<IReadOnlyList<PagesDeployment>> ListDeploymentsAsync(int page, CancellationToken ct);
    Task<string> LiveDeploymentIdAsync(CancellationToken ct);
    /// <summary>Eski yayınların kendi adresi varsa true (Pages). Worker'da yalnızca canlı site açılabilir.</summary>
    bool KeepsOldUrls { get; }
}

public sealed class PagesSite(CloudflareApi api, string project) : ISite
{
    public bool KeepsOldUrls => true;
    public Task<PublishResult> PublishAsync(SiteScan scan, IProgress<PublishProgress> progress, CancellationToken ct) => new PagesPublisher(api).PublishAsync(project, scan, progress, ct);
    public Task<IReadOnlyList<PagesDeployment>> ListDeploymentsAsync(int page, CancellationToken ct) => api.ListDeploymentsAsync(project, ct, page);
    public async Task<string> LiveDeploymentIdAsync(CancellationToken ct) => (await api.GetProjectAsync(project, ct)).LiveDeploymentId;
}
