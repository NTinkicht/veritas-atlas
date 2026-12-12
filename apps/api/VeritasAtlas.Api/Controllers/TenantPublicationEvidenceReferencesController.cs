using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Controllers;

/// <summary>
/// VER-P0-16 gap 1, slice 1 (#509): the evidence references bound to a publication revision. The tenant and the actor come
/// only from the signed token. Any single lifecycle role may read; only an author may add, and only to a Draft. Every refusal
/// happens before the store is touched, and another tenant's revision or evidence answers like an unknown one. This slice
/// records the binding only; it does not yet change what any approval or public reader accepts.
/// </summary>
[ApiController]
[Route("api/v1/tenant-publication-revisions/{id:guid}/evidence-references")]
public sealed partial class TenantPublicationEvidenceReferencesController : ControllerBase
{
    public const int MaxRequestBytes = 4 * 1024;
    private readonly ITenantPublicationEvidenceStore _store;

    public TenantPublicationEvidenceReferencesController(ITenantPublicationEvidenceStore store)
    {
        _store = store;
    }

    [GeneratedRegex(@"\Aev1:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RefPattern();

    [HttpPost]
    [RequestSizeLimit(MaxRequestBytes)]
    public async Task<IActionResult> Add(Guid id, [FromBody] AddEvidenceReferenceRequest? request, CancellationToken cancellationToken)
    {
        var (tenantId, actor, role, refusal) = Authorize();
        if (refusal is not null) return refusal;
        if (role != LifecycleRole.Analyst)
        {
            return Error(StatusCodes.Status403Forbidden, LifecycleDenials.RoleNotPermitted, "Only an author may bind evidence to a draft.");
        }

        if (request is not { EvidenceRef: { } evidenceRef } || !RefPattern().IsMatch(evidenceRef))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_evidence_reference", "evidenceRef must be an ev1: reference (64 lowercase hex characters).");
        }

        var historical = request.HistoricalEvidenceAllowed ?? false;
        var preserved = request.HistoricalTimeContextPreserved ?? false;
        if (preserved && !historical)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_evidence_policy",
                "historicalTimeContextPreserved is only meaningful when historicalEvidenceAllowed is true.");
        }

        var input = new PublicationEvidenceReferenceInput(evidenceRef, request.FreshnessRequired ?? true, historical, preserved);
        var result = await _store.AddAsync(tenantId, id, input, actor!, cancellationToken);
        return result.Outcome switch
        {
            PublicationEvidenceAddOutcome.Added => StatusCode(StatusCodes.Status201Created, ToResponse(result.Reference!)),
            PublicationEvidenceAddOutcome.Replayed => Ok(ToResponse(result.Reference!)),
            PublicationEvidenceAddOutcome.NotDraft => Error(StatusCodes.Status409Conflict, "revision_not_draft",
                "Evidence references can only be added while the revision is a draft."),
            PublicationEvidenceAddOutcome.PolicyConflict => Error(StatusCodes.Status409Conflict, "evidence_policy_conflict",
                "The reference is already bound with a different policy; bindings are immutable."),
            PublicationEvidenceAddOutcome.LimitReached => Error(StatusCodes.Status409Conflict, "evidence_limit_reached",
                $"A revision holds at most {PublicationEvidenceLimits.MaxPerRevision} evidence references."),
            PublicationEvidenceAddOutcome.EvidenceNotFound => Error(StatusCodes.Status404NotFound, "evidence_not_found",
                "The evidence reference was not found."),
            _ => Error(StatusCodes.Status404NotFound, "publication_revision_not_found", "The publication revision was not found.")
        };
    }

    [HttpGet]
    public async Task<IActionResult> List(Guid id, CancellationToken cancellationToken)
    {
        var (tenantId, _, _, refusal) = Authorize();
        if (refusal is not null) return refusal;
        var items = await _store.ListAsync(tenantId, id, cancellationToken);
        return items is null
            ? Error(StatusCodes.Status404NotFound, "publication_revision_not_found", "The publication revision was not found.")
            : Ok(new EvidenceReferenceListResponse(items.Select(ToResponse).ToList()));
    }

    private (Guid TenantId, string? Actor, LifecycleRole Role, IActionResult? Refusal) Authorize()
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
        {
            return (Guid.Empty, null, LifecycleRole.None, Error(StatusCodes.Status403Forbidden, "tenant_required",
                "The access token carries no valid organization tenant."));
        }

        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (actor is null
            || TenantPublicationReviewerRules.Normalize(actor) != actor
            || actor.Length > TenantAuditEventLimits.MaxSubjectLength)
        {
            return (Guid.Empty, null, LifecycleRole.None, Error(StatusCodes.Status403Forbidden, "actor_required",
                "The access token carries no usable subject name."));
        }

        var role = TenantPublicationRevisionsController.LifecycleRoleOf(User);
        return role == LifecycleRole.None
            ? (Guid.Empty, null, role, Error(StatusCodes.Status403Forbidden, LifecycleDenials.RoleNotPermitted,
                "The caller's role may not use publication evidence references."))
            : (tenantId, actor, role, null);
    }

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, new TenantSourceError(code, message));

    private static EvidenceReferenceResponse ToResponse(PublicationEvidenceReferenceModel m) =>
        new(m.EvidenceRef, m.FreshnessRequired, m.HistoricalEvidenceAllowed, m.HistoricalTimeContextPreserved, m.AddedBy, m.CreatedAtUtc);
}

public sealed record AddEvidenceReferenceRequest(
    string? EvidenceRef, bool? FreshnessRequired, bool? HistoricalEvidenceAllowed, bool? HistoricalTimeContextPreserved);

public sealed record EvidenceReferenceResponse(
    string EvidenceRef, bool FreshnessRequired, bool HistoricalEvidenceAllowed, bool HistoricalTimeContextPreserved,
    string AddedBy, DateTime CreatedAtUtc);

public sealed record EvidenceReferenceListResponse(IReadOnlyList<EvidenceReferenceResponse> EvidenceReferences);
