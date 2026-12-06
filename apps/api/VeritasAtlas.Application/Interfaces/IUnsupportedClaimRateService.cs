namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// Unsupported-claim rate over the tenant's most recent claims (VER-P1-06 slice 9, PRODUCT.md section 6 decision 3).
/// <paramref name="Window"/> is the configured maximum number of claims considered, <paramref name="Evaluated"/>
/// how many were actually evaluated (at most the window) and <paramref name="Unsupported"/> how many of those the
/// claim-to-evidence validator rejected. Counts only: no claim text, evidence references or source ids.
/// </summary>
public sealed record TenantUnsupportedClaimSummary(DateTime AsOfUtc, int Unsupported, int Evaluated, int Window);

public interface IUnsupportedClaimRateService
{
    Task<TenantUnsupportedClaimSummary> GetAsync(Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken);
}
