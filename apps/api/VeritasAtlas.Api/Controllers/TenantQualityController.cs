using Microsoft.AspNetCore.Mvc;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Controllers;

/// <summary>
/// VER-P1-06 slice 1: read-only quality counts over the caller tenant's publication revisions. The tenant comes
/// only from the signed token and every refusal happens before the store is touched. Any one lifecycle role may
/// read the counts because each can already read every revision; the response carries counts only.
/// </summary>
[ApiController]
[Route("api/v1/tenant-quality")]
public sealed class TenantQualityController : ControllerBase
{
    private readonly ITenantQualitySummaryStore _store;
    private readonly IUnsupportedClaimRateService _unsupportedClaims;
    private readonly TimeProvider _timeProvider;

    public TenantQualityController(
        ITenantQualitySummaryStore store, IUnsupportedClaimRateService unsupportedClaims, TimeProvider timeProvider)
    {
        _store = store;
        _unsupportedClaims = unsupportedClaims;
        _timeProvider = timeProvider;
    }

    [HttpGet("publications")]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "tenant_required", "The access token carries no valid organization tenant."));
        }

        if (TenantPublicationRevisionsController.LifecycleRoleOf(User) == LifecycleRole.None)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                LifecycleDenials.RoleNotPermitted, "The caller's role may not read quality counts."));
        }

        var summary = await _store.GetPublicationSummaryAsync(tenantId, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return Ok(summary);
    }

    /// <summary>
    /// VER-P1-06 slice 3: retrieval reliability counts for the trailing 30 days. Admin-only, the same gate as the
    /// sibling fetch-attempt list: the tenant comes only from the signed token and a refusal never reaches the store.
    /// </summary>
    [HttpGet("retrieval")]
    public async Task<IActionResult> GetRetrieval(CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "tenant_required", "The access token carries no valid organization tenant."));
        }

        if (!TenantAdminRole.IsSatisfiedBy(User))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "admin_required", "Only a tenant admin may read retrieval reliability counts."));
        }

        var summary = await _store.GetRetrievalReliabilityAsync(tenantId, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return Ok(summary);
    }

    /// <summary>
    /// VER-P1-06 slice 5: parse (provenance) outcome counts for the trailing 30 days. Admin-only like
    /// <c>retrieval</c>: the tenant comes only from the signed token and a refusal never reaches the store.
    /// </summary>
    [HttpGet("parsing")]
    public async Task<IActionResult> GetParsing(CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "tenant_required", "The access token carries no valid organization tenant."));
        }

        if (!TenantAdminRole.IsSatisfiedBy(User))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "admin_required", "Only a tenant admin may read parse reliability counts."));
        }

        var summary = await _store.GetParseReliabilityAsync(tenantId, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return Ok(summary);
    }

    /// <summary>
    /// VER-P1-06 slice 8: research coverage counts (investigations with and without collected evidence). Admin-only
    /// like <c>retrieval</c> and <c>parsing</c>: investigations are private to their owners, so only an aggregate
    /// count reaches the admin, the tenant comes only from the signed token and a refusal never reaches the store.
    /// </summary>
    [HttpGet("coverage")]
    public async Task<IActionResult> GetCoverage(CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "tenant_required", "The access token carries no valid organization tenant."));
        }

        if (!TenantAdminRole.IsSatisfiedBy(User))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "admin_required", "Only a tenant admin may read research coverage counts."));
        }

        var summary = await _store.GetCoverageAsync(tenantId, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return Ok(summary);
    }

    /// <summary>
    /// VER-P1-06 slice 9: unsupported-claim rate over the tenant's 500 most recent claims, evaluated on demand with
    /// the claim-to-evidence validator. Admin-only like the sibling quality counts: the tenant comes only from the
    /// signed token and a refusal never reaches the service.
    /// </summary>
    [HttpGet("unsupported-claims")]
    public async Task<IActionResult> GetUnsupportedClaims(CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "tenant_required", "The access token carries no valid organization tenant."));
        }

        if (!TenantAdminRole.IsSatisfiedBy(User))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "admin_required", "Only a tenant admin may read the unsupported-claim rate."));
        }

        var summary = await _unsupportedClaims.GetAsync(tenantId, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return Ok(new
        {
            summary.AsOfUtc,
            UnsupportedClaims = new { summary.Unsupported, summary.Evaluated, summary.Window },
        });
    }
}
