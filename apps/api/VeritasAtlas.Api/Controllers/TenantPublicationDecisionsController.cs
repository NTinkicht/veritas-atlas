using Microsoft.AspNetCore.Mvc;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Controllers;

/// <summary>
/// VER-P1-02: the tracked editorial decision history of a publication revision. Read-only. The tenant comes only
/// from the signed token; every lifecycle role (exactly one) may read because each can already read the revision;
/// every refusal happens before the store is touched and another tenant's revision answers like an unknown id.
/// </summary>
[ApiController]
[Route("api/v1/tenant-publication-revisions/{id:guid}/decisions")]
public sealed class TenantPublicationDecisionsController : ControllerBase
{
    private readonly ITenantPublicationDecisionStore _store;

    public TenantPublicationDecisionsController(ITenantPublicationDecisionStore store)
    {
        _store = store;
    }

    [HttpGet]
    public async Task<IActionResult> List(Guid id, CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                "tenant_required", "The access token carries no valid organization tenant."));
        }

        if (TenantPublicationRevisionsController.LifecycleRoleOf(User) == LifecycleRole.None)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new TenantSourceError(
                LifecycleDenials.RoleNotPermitted, "The caller's role may not read editorial decisions."));
        }

        var rows = await _store.ListAsync(tenantId, id, cancellationToken);
        return rows is null
            ? StatusCode(StatusCodes.Status404NotFound, new TenantSourceError(
                "publication_revision_not_found", "The publication revision was not found."))
            : Ok(new DecisionListResponse(rows.Select(r => new DecisionResponse(
                r.Version, r.Action, r.FromState, r.ToState, r.Actor, r.ActorRole, r.OccurredAtUtc)).ToList()));
    }
}

public sealed record DecisionResponse(
    long Version, string Action, string FromState, string ToState, string Actor, string ActorRole, DateTime OccurredAtUtc);

public sealed record DecisionListResponse(IReadOnlyList<DecisionResponse> Decisions);
