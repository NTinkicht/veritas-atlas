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
[Route("api/v1/tenant-quality/publications")]
public sealed class TenantQualityController : ControllerBase
{
    private readonly ITenantQualitySummaryStore _store;
    private readonly TimeProvider _timeProvider;

    public TenantQualityController(ITenantQualitySummaryStore store, TimeProvider timeProvider)
    {
        _store = store;
        _timeProvider = timeProvider;
    }

    [HttpGet]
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
}
