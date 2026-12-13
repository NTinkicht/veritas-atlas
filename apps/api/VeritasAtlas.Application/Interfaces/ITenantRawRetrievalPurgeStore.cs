namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// VER-P0-18 slice 1 (#554): the only path that redacts stored raw retrieval bytes. It consults
/// <c>RetentionDeletionGate</c> with server-side facts, and only on Allow clears the bytes and appends a
/// <c>retention.purged</c> audit event, both in one transaction. The digest, length and provenance rows stay.
/// </summary>
public interface ITenantRawRetrievalPurgeStore
{
    Task<RawRetrievalPurgeResult> PurgeAsync(
        Guid tenantId, Guid rawRetrievalId, string operationId, string actorSubject, CancellationToken cancellationToken);
}

public enum RawRetrievalPurgeOutcome
{
    /// <summary>The bytes were redacted and one audit event was written.</summary>
    Purged,

    /// <summary>The same operation id already purged this retrieval; nothing changed.</summary>
    Replayed,

    /// <summary>The gate refused (see <see cref="RawRetrievalPurgeResult.DenialCode"/>); nothing changed.</summary>
    Denied,

    /// <summary>Unknown or another tenant's retrieval; nothing changed.</summary>
    NotFound,

    /// <summary>Already purged under a different operation id; nothing changed.</summary>
    AlreadyPurged,

    /// <summary>The audit write or the redaction failed; the transaction rolled back and nothing changed.</summary>
    Conflict
}

public sealed record RawRetrievalPurgeResult(RawRetrievalPurgeOutcome Outcome, string? DenialCode);
