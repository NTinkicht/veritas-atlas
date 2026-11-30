using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Controllers;

public sealed record ClaimChronologyResponse(bool EvidenceVerified, ClaimChronology Chronology);

public sealed record ClaimChronologyError(string Code, string Message);

/// <summary>
/// VER-P1-04 slice 1: stateless HTTP view over the deterministic claim chronology. Same trust model as the
/// relation graph: the tenant comes only from the signed <c>tenant</c> claim, exactly one known workflow
/// role is required, nothing is read or written, evidence references are echoed and never verified
/// (<c>evidenceVerified</c> is always false), and every refusal happens before the builder runs.
/// </summary>
[ApiController]
[Route("api/v1/tenant-claims")]
public sealed class TenantClaimChronologyController : ControllerBase
{
    private static readonly string[] ReaderRoles = ["operator", "analyst", "reviewer", "publisher", "admin"];

    [HttpPost("chronology")]
    public IActionResult Build([FromBody] ClaimRelationGraphBody? body)
    {
        if (TenantClaim.GetTenantId(User) is not { } tenantId)
            return Error(StatusCodes.Status403Forbidden, "tenant_required", "The access token carries no valid organization tenant.");
        if (!HasExactlyOneRoleIn(User, ReaderRoles))
            return Error(StatusCodes.Status403Forbidden, "role_required", "Exactly one known workflow role is required.");

        var items = body?.Claims;
        if (items is null || items.Count == 0 || items.Count > ClaimChronologyBuilder.MaxClaims
            || items.Any(c => c is null || !Valid(c)))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_chronology_request",
                $"claims must hold 1-{ClaimChronologyBuilder.MaxClaims} claims with bounded, control-free fields.");
        }

        var tenant = tenantId.ToString("D");
        var claims = items.Select(c => new StructuredClaim(
            tenant, c!.ClaimId!, c.EvidenceRef!, c.SourceId, c.Subject!, c.EntityKey, c.Predicate!,
            c.Negated, c.Value, c.AsOf)).ToList();
        try
        {
            return Ok(new ClaimChronologyResponse(false, ClaimChronologyBuilder.Build(claims)));
        }
        catch (ArgumentException)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_chronology_request", "The claim set is invalid (for example duplicate claim ids).");
        }
    }

    private static bool Valid(ClaimRelationClaimBody c) =>
        Required(c.ClaimId) && Required(c.EvidenceRef) && Required(c.Subject) && Required(c.Predicate)
        && Optional(c.SourceId) && Optional(c.EntityKey) && Optional(c.Value);

    private static bool Required(string? s) => !string.IsNullOrWhiteSpace(s) && Optional(s);

    private static bool Optional(string? s) =>
        s is null || (s.Length <= TenantClaimRelationGraphController.MaxFieldLength && !s.Any(char.IsControl));

    private static bool HasExactlyOneRoleIn(ClaimsPrincipal user, string[] allowed)
    {
        var roles = user.FindAll(ClaimTypes.Role).Concat(user.FindAll("role"))
            .Select(c => c.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return roles.Count == 1 && allowed.Contains(roles[0], StringComparer.OrdinalIgnoreCase);
    }

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, new ClaimChronologyError(code, message));
}
