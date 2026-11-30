using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Controllers;

/// <summary>
/// VER-P1-02 slice 4: tracked disputes of an editorial decision of a publication revision. The tenant and the
/// actor come only from the signed token. Every lifecycle role (exactly one) may read and open a dispute;
/// only a reviewer or publisher may resolve one, and never the subject who opened it. Every refusal happens
/// before the store is touched, another tenant's revision answers like an unknown id, and disputes never
/// change what any role may do in the lifecycle.
/// </summary>
[ApiController]
[Route("api/v1/tenant-publication-revisions/{id:guid}/disputes")]
public sealed class TenantPublicationDisputesController : ControllerBase
{
    public const int MaxRequestBytes = 16 * 1024;
    private readonly ITenantPublicationDisputeStore _store;

    public TenantPublicationDisputesController(ITenantPublicationDisputeStore store)
    {
        _store = store;
    }

    [HttpPost]
    [RequestSizeLimit(MaxRequestBytes)]
    public async Task<IActionResult> Open(Guid id, [FromBody] OpenDisputeRequest? request, CancellationToken cancellationToken)
    {
        var (tenantId, actor, refusal) = Authorize(resolving: false);
        if (refusal is not null) return refusal;
        if (request?.ClientKey is not { } key || key == Guid.Empty)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_client_key", "clientKey is a non-empty GUID chosen by the caller.");
        }

        if (request.DecisionVersion is not { } version || version <= 0)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_decision_version", "decisionVersion is a positive decision version of the revision.");
        }

        if (TenantPublicationCommentRules.NormalizeBody(request.Reason) is not { } reason)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_dispute",
                $"reason is 1 to {TenantPublicationCommentRules.MaxBodyLength} characters without control characters.");
        }

        var result = await _store.OpenAsync(tenantId, id, key, version, reason, actor!, cancellationToken);
        return result.Outcome switch
        {
            DisputeOpenOutcome.Created => StatusCode(StatusCodes.Status201Created, ToResponse(result.Dispute!)),
            DisputeOpenOutcome.Replayed => Ok(ToResponse(result.Dispute!)),
            DisputeOpenOutcome.KeyConflict => Error(StatusCodes.Status409Conflict, "dispute_key_conflict",
                "The clientKey was already used for a different dispute."),
            DisputeOpenOutcome.LimitReached => Error(StatusCodes.Status409Conflict, "dispute_limit_reached",
                $"A revision holds at most {TenantPublicationDisputeRules.MaxPerRevision} disputes."),
            DisputeOpenOutcome.DecisionNotFound => Error(StatusCodes.Status404NotFound, "publication_decision_not_found",
                "The publication decision was not found."),
            _ => NotFoundError()
        };
    }

    [HttpPost("{disputeId:guid}/resolve")]
    [RequestSizeLimit(MaxRequestBytes)]
    public async Task<IActionResult> Resolve(
        Guid id, Guid disputeId, [FromBody] ResolveDisputeRequest? request, CancellationToken cancellationToken)
    {
        var (tenantId, actor, refusal) = Authorize(resolving: true);
        if (refusal is not null) return refusal;
        if (TenantPublicationCommentRules.NormalizeBody(request?.Note) is not { } note)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_resolution",
                $"note is 1 to {TenantPublicationCommentRules.MaxBodyLength} characters without control characters.");
        }

        var result = await _store.ResolveAsync(tenantId, id, disputeId, note, actor!, cancellationToken);
        return result.Outcome switch
        {
            DisputeResolveOutcome.Resolved => Ok(ToResponse(result.Dispute!)),
            DisputeResolveOutcome.AlreadyResolved => Error(StatusCodes.Status409Conflict, "dispute_already_resolved",
                "The dispute was already resolved."),
            DisputeResolveOutcome.ResolverIsOpener => Error(StatusCodes.Status409Conflict, "resolver_is_opener",
                "A dispute must be resolved by a subject other than the one who opened it."),
            _ => Error(StatusCodes.Status404NotFound, "publication_dispute_not_found", "The dispute was not found.")
        };
    }

    [HttpGet]
    public async Task<IActionResult> List(Guid id, CancellationToken cancellationToken)
    {
        var (tenantId, _, refusal) = Authorize(resolving: false);
        if (refusal is not null) return refusal;
        var disputes = await _store.ListAsync(tenantId, id, cancellationToken);
        return disputes is null ? NotFoundError() : Ok(new DisputeListResponse(disputes.Select(ToResponse).ToList()));
    }

    private (Guid TenantId, string? Actor, IActionResult? Refusal) Authorize(bool resolving)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return (Guid.Empty, null, Error(StatusCodes.Status403Forbidden, "tenant_required",
                "The access token carries no valid organization tenant."));
        }

        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (actor is null
            || TenantPublicationReviewerRules.Normalize(actor) != actor
            || actor.Length > TenantAuditEventLimits.MaxSubjectLength)
        {
            return (Guid.Empty, null, Error(StatusCodes.Status403Forbidden, "actor_required",
                "The access token carries no usable subject name."));
        }

        var role = TenantPublicationRevisionsController.LifecycleRoleOf(User);
        var permitted = resolving ? role is LifecycleRole.Reviewer or LifecycleRole.Publisher : role != LifecycleRole.None;
        if (!permitted)
        {
            return (Guid.Empty, null, Error(StatusCodes.Status403Forbidden, LifecycleDenials.RoleNotPermitted,
                resolving ? "Only a reviewer or publisher may resolve a dispute." : "The caller's role may not use publication disputes."));
        }

        return (tenantId, actor, null);
    }

    private ObjectResult NotFoundError() =>
        Error(StatusCodes.Status404NotFound, "publication_revision_not_found", "The publication revision was not found.");

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, new TenantSourceError(code, message));

    private static DisputeResponse ToResponse(TenantPublicationDisputeModel m) =>
        new(m.Id, m.RevisionId, m.ClientKey, m.DecisionVersion, m.Status, m.OpenedBy, m.Reason, m.OpenedAtUtc,
            m.ResolvedBy, m.ResolutionNote, m.ResolvedAtUtc);
}

public sealed record OpenDisputeRequest(Guid? ClientKey, long? DecisionVersion, string? Reason);

public sealed record ResolveDisputeRequest(string? Note);

public sealed record DisputeResponse(
    Guid Id, Guid RevisionId, Guid ClientKey, long DecisionVersion, string Status, string OpenedBy, string Reason,
    DateTime OpenedAtUtc, string? ResolvedBy, string? ResolutionNote, DateTime? ResolvedAtUtc);

public sealed record DisputeListResponse(IReadOnlyList<DisputeResponse> Disputes);
