using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;

namespace VeritasAtlas.Api.Controllers;

/// <summary>
/// VER-P0-06 (#270): read-only metadata of one stored raw retrieval, so an admin can re-inspect the
/// final URI, digest and length before parsing or verifying it. Same fail-closed gate as the sibling
/// retrieval, parse and verification triggers: the tenant comes only from the signed <c>tenant</c>
/// claim, the caller needs a usable subject name and a single <c>admin</c> role, and every other
/// caller is refused before the ledger is touched. Unknown, empty and another tenant's IDs answer the
/// same 404. The response never carries raw bytes, the idempotency key or an <c>ev1:</c> reference.
/// </summary>
[ApiController]
[Route("api/v1/tenant-raw-retrievals")]
public sealed class TenantRawRetrievalsController : ControllerBase
{
    private readonly ITenantRawRetrievalLedger _ledger;
    private readonly ITenantSourceRevisionChangeStore _changes;

    public TenantRawRetrievalsController(ITenantRawRetrievalLedger ledger, ITenantSourceRevisionChangeStore changes)
    {
        _ledger = ledger;
        _changes = changes;
    }

    /// <summary>Server-side ceiling on one list response; the newest rows win.</summary>
    public const int MaxListed = 100;

    /// <summary>
    /// VER-P0-06 (#278): lists the raw retrievals recorded for one source (metadata only, newest first,
    /// at most <see cref="MaxListed"/>) so an admin can discover retrieval IDs. Same fail-closed gate as
    /// <see cref="Get"/>. A missing, empty, unknown or another tenant's <c>sourceId</c> answers an empty
    /// list or 400 for a missing one, never an existence signal.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid sourceId, CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
            return Error(StatusCodes.Status403Forbidden, "tenant_required",
                "The access token carries no valid organization tenant.");

        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)
            || actor.Length > TenantAuditEventLimits.MaxSubjectLength
            || actor.Any(char.IsControl))
            return Error(StatusCodes.Status403Forbidden, "actor_required",
                "The access token carries no usable subject name.");

        if (!TenantAdminRole.IsSatisfiedBy(User))
            return Error(StatusCodes.Status403Forbidden, "admin_required",
                "Only a tenant admin may read raw retrievals.");

        if (sourceId == Guid.Empty)
            return Error(StatusCodes.Status400BadRequest, "source_id_required",
                "A non-empty sourceId query parameter is required.");

        var rows = await _ledger.ListForSourceAsync(tenantId, sourceId, MaxListed, cancellationToken);
        return Ok(rows
            .Select(r => new RawRetrievalResponse(
                r.Id, r.SourceEntryId, r.FinalUri, r.ContentSha256, r.ByteLength, r.RetrievedAtUtc, r.CreatedAtUtc))
            .ToList());
    }

    /// <summary>
    /// VER-P1-03 (#426): read-only deterministic revision status of one source from its newest stored
    /// retrievals. Same fail-closed gate as <see cref="List"/>; unknown or another tenant's source answers
    /// <c>none</c>, never an existence signal. Digests only: no bytes, URI or idempotency key.
    /// </summary>
    [HttpGet("revision-status")]
    public async Task<IActionResult> RevisionStatus([FromQuery] Guid sourceId, CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
            return Error(StatusCodes.Status403Forbidden, "tenant_required",
                "The access token carries no valid organization tenant.");

        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)
            || actor.Length > TenantAuditEventLimits.MaxSubjectLength
            || actor.Any(char.IsControl))
            return Error(StatusCodes.Status403Forbidden, "actor_required",
                "The access token carries no usable subject name.");

        if (!TenantAdminRole.IsSatisfiedBy(User))
            return Error(StatusCodes.Status403Forbidden, "admin_required",
                "Only a tenant admin may read source revision status.");

        if (sourceId == Guid.Empty)
            return Error(StatusCodes.Status400BadRequest, "source_id_required",
                "A non-empty sourceId query parameter is required.");

        var rows = await _ledger.ListForSourceAsync(tenantId, sourceId, MaxListed, cancellationToken);
        var change = SourceRevisionChangeDetector.Detect(rows);
        return Ok(new SourceRevisionStatusResponse(
            sourceId, change.Status.ToString().ToLowerInvariant(), change.LatestRetrievalId, change.LatestSha256,
            change.PreviousRetrievalId, change.PreviousSha256, change.DigestTransitions));
    }

    /// <summary>Server-side ceiling on the changed-source list.</summary>
    public const int MaxChangedSources = 100;

    /// <summary>
    /// VER-P1-03: lists the caller tenant's sources whose newest two stored retrievals differ in digest. Same
    /// fail-closed gate as <see cref="RevisionStatus"/>; unchanged, baseline and another tenant's sources never
    /// appear. Digests and ids only. Read-only: it raises no alert and rewrites no report.
    /// </summary>
    [HttpGet("revision-changes")]
    public async Task<IActionResult> RevisionChanges(CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
            return Error(StatusCodes.Status403Forbidden, "tenant_required",
                "The access token carries no valid organization tenant.");

        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)
            || actor.Length > TenantAuditEventLimits.MaxSubjectLength
            || actor.Any(char.IsControl))
            return Error(StatusCodes.Status403Forbidden, "actor_required",
                "The access token carries no usable subject name.");

        if (!TenantAdminRole.IsSatisfiedBy(User))
            return Error(StatusCodes.Status403Forbidden, "admin_required",
                "Only a tenant admin may read source revision changes.");

        var changed = await _changes.ListChangedAsync(tenantId, MaxChangedSources, cancellationToken);
        return Ok(changed.Select(c => new SourceRevisionChangeResponse(
            c.SourceId, c.LatestRetrievalId, c.LatestSha256, c.PreviousRetrievalId, c.PreviousSha256,
            c.DigestTransitions)).ToList());
    }

    /// <summary>Server-side ceiling on the affected-evidence list.</summary>
    public const int MaxAffectedEvidence = 200;

    /// <summary>
    /// VER-P1-03: lists the caller tenant's collected investigation evidence whose verified retrieval was superseded
    /// by a newer, different revision of its source. Same fail-closed gate as <see cref="RevisionChanges"/>; ids only.
    /// Read-only: it raises no alert and rewrites or withdraws no report.
    /// </summary>
    [HttpGet("revision-changes/affected-evidence")]
    public async Task<IActionResult> AffectedEvidence(CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
            return Error(StatusCodes.Status403Forbidden, "tenant_required",
                "The access token carries no valid organization tenant.");

        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)
            || actor.Length > TenantAuditEventLimits.MaxSubjectLength
            || actor.Any(char.IsControl))
            return Error(StatusCodes.Status403Forbidden, "actor_required",
                "The access token carries no usable subject name.");

        if (!TenantAdminRole.IsSatisfiedBy(User))
            return Error(StatusCodes.Status403Forbidden, "admin_required",
                "Only a tenant admin may read affected evidence.");

        var items = await _changes.ListAffectedEvidenceAsync(
            tenantId, MaxChangedSources, MaxAffectedEvidence, cancellationToken);
        return Ok(items.Select(i => new AffectedEvidenceResponse(
            i.InvestigationId, i.EvidenceItemId, i.SourceId, i.BasisRetrievalId, i.LatestRetrievalId)).ToList());
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
            return Error(StatusCodes.Status403Forbidden, "tenant_required",
                "The access token carries no valid organization tenant.");

        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)
            || actor.Length > TenantAuditEventLimits.MaxSubjectLength
            || actor.Any(char.IsControl))
            return Error(StatusCodes.Status403Forbidden, "actor_required",
                "The access token carries no usable subject name.");

        if (!TenantAdminRole.IsSatisfiedBy(User))
            return Error(StatusCodes.Status403Forbidden, "admin_required",
                "Only a tenant admin may read a raw retrieval.");

        var record = id == Guid.Empty ? null : await _ledger.GetAsync(tenantId, id, cancellationToken);
        if (record is null)
            return Error(StatusCodes.Status404NotFound, "retrieval_not_found", "The raw retrieval was not found.");

        return Ok(new RawRetrievalResponse(
            record.Id, record.SourceEntryId, record.FinalUri, record.ContentSha256,
            record.ByteLength, record.RetrievedAtUtc, record.CreatedAtUtc));
    }

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, new TenantSourceError(code, message));
}

/// <summary>Metadata only; never raw bytes, the idempotency key or an evidence reference.</summary>
public sealed record RawRetrievalResponse(
    Guid Id,
    Guid SourceEntryId,
    string FinalUri,
    string ContentSha256,
    long ByteLength,
    DateTime RetrievedAtUtc,
    DateTime CreatedAtUtc);

public sealed record SourceRevisionStatusResponse(
    Guid SourceId,
    string Status,
    Guid? LatestRetrievalId,
    string? LatestSha256,
    Guid? PreviousRetrievalId,
    string? PreviousSha256,
    int DigestTransitions);

public sealed record SourceRevisionChangeResponse(
    Guid SourceId,
    Guid LatestRetrievalId,
    string LatestSha256,
    Guid PreviousRetrievalId,
    string PreviousSha256,
    int DigestTransitions);

/// <summary>Ids only; never the note, bytes, URI or collector subject.</summary>
public sealed record AffectedEvidenceResponse(
    Guid InvestigationId,
    Guid EvidenceItemId,
    Guid SourceId,
    Guid BasisRetrievalId,
    Guid LatestRetrievalId);
