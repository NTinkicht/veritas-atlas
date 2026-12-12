using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Controllers;

/// <summary>
/// VER-P1-03 slice 1 (#477): admin-only "refresh now" for one tenant source. The tenant comes only
/// from the signed claim; the URI, policy version and classification come from the registry, never
/// from the caller, and the fetch goes through the same retrieval path as the retrieval trigger.
/// The response carries the digest only (no bytes, no <c>ev1:</c>). Works whether or not the
/// scheduler is enabled.
/// </summary>
[ApiController]
[Route("api/v1/tenant-sources/{id:guid}/refresh")]
public sealed class TenantSourceRefreshController : ControllerBase
{
    private readonly SourceRefreshRunner _runner;

    public TenantSourceRefreshController(SourceRefreshRunner runner) => _runner = runner;

    [HttpPost]
    public async Task<IActionResult> Post(Guid id, CancellationToken cancellationToken)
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
                "Only a tenant admin may refresh a source.");

        var result = await _runner.RefreshNowAsync(
            tenantId, id, $"refresh-now-{Guid.NewGuid():N}", actor, cancellationToken);

        if (result.Outcome == SourceRefreshOutcome.SourceNotFound)
            return Error(StatusCodes.Status404NotFound, "source_not_found", "The source was not found.");
        if (result.Outcome == SourceRefreshOutcome.NoFetchPolicy)
            return Error(StatusCodes.Status409Conflict, "fetch_policy_required",
                "The source has no fetch policy; register one before refreshing.");

        if (result.Outcome == SourceRefreshOutcome.NoRefreshLocator)
            return Error(StatusCodes.Status409Conflict, "refresh_locator_required",
                "The source's canonical key is not an http(s) URL, so it cannot be refreshed.");

        var fetch = result.Fetch!;
        return fetch.Status switch
        {
            RawSourceFetchStatus.Stored =>
                StatusCode(StatusCodes.Status201Created, new RetrievalResponse("stored", fetch.RawRetrievalId, fetch.ContentSha256)),
            RawSourceFetchStatus.Duplicate =>
                Ok(new RetrievalResponse("duplicate", fetch.RawRetrievalId, fetch.ContentSha256)),
            RawSourceFetchStatus.Refused =>
                UnprocessableEntity(new RetrievalRefusal("retrieval_refused", fetch.Reason)),
            RawSourceFetchStatus.RetryLater =>
                StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new RetrievalRetryLater("retry_later", fetch.Reason, fetch.RetryDueAtUtc)),
            RawSourceFetchStatus.SourceNotFound =>
                Error(StatusCodes.Status404NotFound, "source_not_found", "The source was not found."),
            _ => Error(StatusCodes.Status409Conflict, "attempt_key_conflict", "The refresh attempt conflicted; retry.")
        };
    }

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, new TenantSourceError(code, message));
}
