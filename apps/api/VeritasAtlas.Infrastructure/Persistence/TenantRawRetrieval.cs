namespace VeritasAtlas.Infrastructure.Persistence;

/// <summary>
/// An immutable raw retrieval of one tenant source (VER-P0-03 slice 2, #87).
/// <see cref="EvidenceReference"/> is the nullable unverified slot reserved for
/// the versioned parser (VER-P0-07); the schema keeps it NULL until then.
/// </summary>
public sealed class TenantRawRetrieval
{
    public Guid TenantId { get; set; }

    public Guid Id { get; set; }

    public Guid SourceEntryId { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public string FinalUri { get; set; } = string.Empty;

    /// <summary>The retrieved bytes; NULL only after an audited purge (<see cref="PurgedAtUtc"/> is then set).</summary>
    public byte[]? RawBytes { get; set; }

    /// <summary>Set exactly once by the retention purge; the digest, length and provenance rows are kept.</summary>
    public DateTime? PurgedAtUtc { get; set; }

    public string ContentSha256 { get; set; } = string.Empty;

    public long ByteLength { get; set; }

    public string? EvidenceReference { get; set; }

    public DateTime RetrievedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
