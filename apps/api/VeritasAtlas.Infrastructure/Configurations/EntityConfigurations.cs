using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using VeritasAtlas.Domain.Entities;
using VeritasAtlas.Domain.ValueObjects;

namespace VeritasAtlas.Infrastructure.Configurations;

internal static class ValueConversionHelpers
{
    public static string? DocumentSpanToString(DocumentSpan? value)
    {
        return value.HasValue ? $"{value.Value.StartOffset}:{value.Value.EndOffset}" : null;
    }

    public static DocumentSpan? StringToDocumentSpan(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split(':');
        if (parts.Length != 2)
        {
            return null;
        }

        if (!int.TryParse(parts[0], out var start))
        {
            return null;
        }

        if (!int.TryParse(parts[1], out var end))
        {
            return null;
        }

        return new DocumentSpan(start, end);
    }

    public static decimal ConfidenceValueToDecimal(ConfidenceValue value)
    {
        return value.Value;
    }

    public static ConfidenceValue DecimalToConfidenceValue(decimal value)
    {
        return new ConfidenceValue(value);
    }
}

public sealed class PersonConfiguration : IEntityTypeConfiguration<Person>
{
    public void Configure(EntityTypeBuilder<Person> builder)
    {
        builder.ToTable("persons");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.OwnsOne(x => x.Name, owned =>
        {
            owned.Property(x => x.GivenName)
                .HasColumnName("given_name")
                .HasMaxLength(200)
                .IsRequired();

            owned.Property(x => x.MiddleName)
                .HasColumnName("middle_name")
                .HasMaxLength(200);

            owned.Property(x => x.FamilyName)
                .HasColumnName("family_name")
                .HasMaxLength(200)
                .IsRequired();

            owned.Property(x => x.DisplayName)
                .HasColumnName("display_name")
                .HasMaxLength(400)
                .IsRequired();
        });

        builder.Property(x => x.Description).HasColumnType("text");
        builder.Property(x => x.Nationality).HasMaxLength(200);
        builder.Property(x => x.IsActive).IsRequired();

        builder.HasMany(x => x.Aliases)
            .WithOne(x => x.Person)
            .HasForeignKey(x => x.PersonId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Statements)
            .WithOne(x => x.Person)
            .HasForeignKey(x => x.PersonId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Claims)
            .WithOne(x => x.Person)
            .HasForeignKey(x => x.PersonId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Cases)
            .WithOne(x => x.SubjectPerson)
            .HasForeignKey(x => x.SubjectPersonId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class AliasConfiguration : IEntityTypeConfiguration<Alias>
{
    public void Configure(EntityTypeBuilder<Alias> builder)
    {
        builder.ToTable("aliases");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.PersonId).IsRequired();

        builder.Property(x => x.Value)
            .HasMaxLength(300)
            .IsRequired();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.LanguageCode).HasMaxLength(16);
        builder.Property(x => x.IsPrimary).IsRequired();

        builder.HasIndex(x => x.PersonId);
        builder.HasIndex(x => new { x.PersonId, x.Value }).IsUnique();

        builder.HasOne(x => x.Person)
            .WithMany(x => x.Aliases)
            .HasForeignKey(x => x.PersonId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();
    }
}

public sealed class SourceConfiguration : IEntityTypeConfiguration<Source>
{
    public void Configure(EntityTypeBuilder<Source> builder)
    {
        builder.ToTable("sources");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.Name)
            .HasMaxLength(300)
            .IsRequired();

        builder.Property(x => x.Description).HasColumnType("text");

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.TrustTier)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.OwnsOne(x => x.Reference, owned =>
        {
            owned.Property(x => x.ExternalId)
                .HasColumnName("reference_external_id")
                .HasMaxLength(256);

            owned.Property(x => x.Url)
                .HasColumnName("reference_url")
                .HasMaxLength(2048);

            owned.Property(x => x.Domain)
                .HasColumnName("reference_domain")
                .HasMaxLength(256);

            owned.Property(x => x.LanguageCode)
                .HasColumnName("reference_language_code")
                .HasMaxLength(16);
        });


        builder.HasMany(x => x.Documents)
            .WithOne(x => x.Source)
            .HasForeignKey(x => x.SourceId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Evidences)
            .WithOne(x => x.Source)
            .HasForeignKey(x => x.SourceId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> builder)
    {
        builder.ToTable("documents");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.SourceId).IsRequired();

        builder.Property(x => x.Title)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.LanguageCode).HasMaxLength(16);
        builder.Property(x => x.ExternalId).HasMaxLength(256);
        builder.Property(x => x.Url).HasMaxLength(2048);
        builder.Property(x => x.ContentHash).HasMaxLength(128);

        builder.HasIndex(x => x.SourceId);
        builder.HasIndex(x => x.ExternalId);
        builder.HasIndex(x => x.PublishedAtUtc);

        builder.HasOne(x => x.Source)
            .WithMany(x => x.Documents)
            .HasForeignKey(x => x.SourceId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasMany(x => x.Evidences)
            .WithOne(x => x.Document)
            .HasForeignKey(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Statements)
            .WithOne(x => x.Document)
            .HasForeignKey(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EvidenceConfiguration : IEntityTypeConfiguration<Evidence>
{
    public void Configure(EntityTypeBuilder<Evidence> builder)
    {
        var spanConverter = new ValueConverter<DocumentSpan?, string?>(
            v => ValueConversionHelpers.DocumentSpanToString(v),
            v => ValueConversionHelpers.StringToDocumentSpan(v));

        builder.ToTable("evidences");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.SourceId).IsRequired();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Content)
            .HasColumnType("text")
            .IsRequired();

        builder.Property(x => x.ContentHash).HasMaxLength(128);
        builder.Property(x => x.LanguageCode).HasMaxLength(16);

        builder.Property(x => x.Span)
            .HasConversion(spanConverter)
            .HasColumnName("span")
            .HasMaxLength(64);

        builder.HasIndex(x => x.SourceId);
        builder.HasIndex(x => x.DocumentId);
        builder.HasIndex(x => x.ContentHash);

        builder.HasOne(x => x.Source)
            .WithMany(x => x.Evidences)
            .HasForeignKey(x => x.SourceId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(x => x.Document)
            .WithMany(x => x.Evidences)
            .HasForeignKey(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Statements)
            .WithOne(x => x.Evidence)
            .HasForeignKey(x => x.EvidenceId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class StatementConfiguration : IEntityTypeConfiguration<Statement>
{
    public void Configure(EntityTypeBuilder<Statement> builder)
    {
        builder.ToTable("statements");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.EvidenceId).IsRequired();

        builder.OwnsOne(x => x.Text, owned =>
        {
            owned.Property(x => x.Raw)
                .HasColumnName("text_raw")
                .HasColumnType("text")
                .IsRequired();

            owned.Property(x => x.Normalized)
                .HasColumnName("text_normalized")
                .HasColumnType("text")
                .IsRequired();
        });

        builder.Property(x => x.Polarity)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Topic).HasMaxLength(256);
        builder.Property(x => x.Predicate).HasMaxLength(256);
        builder.Property(x => x.ObjectValue).HasMaxLength(512);

        builder.HasIndex(x => x.PersonId);
        builder.HasIndex(x => x.DocumentId);
        builder.HasIndex(x => x.EvidenceId);
        builder.HasIndex(x => x.Topic);

        builder.HasOne(x => x.Evidence)
            .WithMany(x => x.Statements)
            .HasForeignKey(x => x.EvidenceId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(x => x.Document)
            .WithMany(x => x.Statements)
            .HasForeignKey(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Person)
            .WithMany(x => x.Statements)
            .HasForeignKey(x => x.PersonId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Claims)
            .WithOne(x => x.Statement)
            .HasForeignKey(x => x.StatementId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ClaimConfiguration : IEntityTypeConfiguration<Claim>
{
    public void Configure(EntityTypeBuilder<Claim> builder)
    {
        builder.ToTable("claims");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.StatementId).IsRequired();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Topic)
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(x => x.NormalizedText)
            .HasColumnType("text")
            .IsRequired();

        builder.Property(x => x.IsMaterial).IsRequired();

        builder.HasIndex(x => x.PersonId);
        builder.HasIndex(x => x.CaseId);
        builder.HasIndex(x => x.StatementId);
        builder.HasIndex(x => x.Topic);

        builder.HasOne(x => x.Statement)
            .WithMany(x => x.Claims)
            .HasForeignKey(x => x.StatementId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(x => x.Person)
            .WithMany(x => x.Claims)
            .HasForeignKey(x => x.PersonId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Case)
            .WithMany(x => x.Claims)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.ContradictionsAsLeft)
            .WithOne(x => x.LeftClaim)
            .HasForeignKey(x => x.LeftClaimId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.ContradictionsAsRight)
            .WithOne(x => x.RightClaim)
            .HasForeignKey(x => x.RightClaimId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ContradictionConfiguration : IEntityTypeConfiguration<Contradiction>
{
    public void Configure(EntityTypeBuilder<Contradiction> builder)
    {
        builder.ToTable("contradictions");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.LeftClaimId).IsRequired();
        builder.Property(x => x.RightClaimId).IsRequired();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Severity)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Summary)
            .HasColumnType("text")
            .IsRequired();

        builder.Property(x => x.Rationale).HasColumnType("text");

        builder.HasIndex(x => x.CaseId);
        builder.HasIndex(x => x.Type);
        builder.HasIndex(x => new { x.LeftClaimId, x.RightClaimId }).IsUnique();

        builder.HasOne(x => x.Case)
            .WithMany(x => x.Contradictions)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.LeftClaim)
            .WithMany(x => x.ContradictionsAsLeft)
            .HasForeignKey(x => x.LeftClaimId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(x => x.RightClaim)
            .WithMany(x => x.ContradictionsAsRight)
            .HasForeignKey(x => x.RightClaimId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(x => x.ConfidenceScore)
            .WithMany(x => x.Contradictions)
            .HasForeignKey(x => x.ConfidenceScoreId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CaseConfiguration : IEntityTypeConfiguration<Case>
{
    public void Configure(EntityTypeBuilder<Case> builder)
    {
        builder.ToTable("cases");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.Title)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(x => x.Summary).HasColumnType("text");

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.HasIndex(x => x.SubjectPersonId);

        builder.HasOne(x => x.SubjectPerson)
            .WithMany(x => x.Cases)
            .HasForeignKey(x => x.SubjectPersonId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Claims)
            .WithOne(x => x.Case)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Contradictions)
            .WithOne(x => x.Case)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.ConfidenceScores)
            .WithOne(x => x.Case)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.AgentRuns)
            .WithOne(x => x.Case)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Reviews)
            .WithOne(x => x.Case)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Publications)
            .WithOne(x => x.Case)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ConfidenceScoreConfiguration : IEntityTypeConfiguration<ConfidenceScore>
{
    public void Configure(EntityTypeBuilder<ConfidenceScore> builder)
    {
        var confidenceValueConverter = new ValueConverter<ConfidenceValue, decimal>(
            v => ValueConversionHelpers.ConfidenceValueToDecimal(v),
            v => ValueConversionHelpers.DecimalToConfidenceValue(v));

        builder.ToTable("confidence_scores");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.TargetType)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.TargetId).IsRequired();

        builder.Property(x => x.Value)
            .HasConversion(confidenceValueConverter)
            .HasColumnName("score_value")
            .HasPrecision(5, 4)
            .IsRequired();

        builder.Property(x => x.Band)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.ModelVersion).HasMaxLength(128);
        builder.Property(x => x.Explanation).HasColumnType("text");

        builder.HasIndex(x => x.CaseId);
        builder.HasIndex(x => x.AgentRunId);
        builder.HasIndex(x => new { x.TargetType, x.TargetId });

        builder.HasOne(x => x.Case)
            .WithMany(x => x.ConfidenceScores)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.AgentRun)
            .WithMany(x => x.ConfidenceScores)
            .HasForeignKey(x => x.AgentRunId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Contradictions)
            .WithOne(x => x.ConfidenceScore)
            .HasForeignKey(x => x.ConfidenceScoreId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class AgentRunConfiguration : IEntityTypeConfiguration<AgentRun>
{
    public void Configure(EntityTypeBuilder<AgentRun> builder)
    {
        builder.ToTable("agent_runs");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.AgentName)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.AgentVersion).HasMaxLength(128);
        builder.Property(x => x.InputHash).HasMaxLength(128);
        builder.Property(x => x.OutputHash).HasMaxLength(128);
        builder.Property(x => x.Error).HasColumnType("text");
        builder.Property(x => x.StartedAtUtc).IsRequired();

        builder.HasIndex(x => x.CaseId);
        builder.HasIndex(x => x.AgentName);
        builder.HasIndex(x => x.Status);

        builder.HasOne(x => x.Case)
            .WithMany(x => x.AgentRuns)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.ConfidenceScores)
            .WithOne(x => x.AgentRun)
            .HasForeignKey(x => x.AgentRunId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Reviews)
            .WithOne(x => x.AgentRun)
            .HasForeignKey(x => x.AgentRunId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ReviewConfiguration : IEntityTypeConfiguration<Review>
{
    public void Configure(EntityTypeBuilder<Review> builder)
    {
        builder.ToTable("reviews");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.CaseId).IsRequired();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Decision)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Reviewer)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.Notes).HasColumnType("text");

        builder.HasIndex(x => x.CaseId);
        builder.HasIndex(x => x.AgentRunId);
        builder.HasIndex(x => x.Reviewer);

        builder.HasOne(x => x.Case)
            .WithMany(x => x.Reviews)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(x => x.AgentRun)
            .WithMany(x => x.Reviews)
            .HasForeignKey(x => x.AgentRunId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Publications)
            .WithOne(x => x.Review)
            .HasForeignKey(x => x.ReviewId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PublicationConfiguration : IEntityTypeConfiguration<Publication>
{
    public void Configure(EntityTypeBuilder<Publication> builder)
    {
        builder.ToTable("publications");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.Property(x => x.CaseId).IsRequired();

        builder.Property(x => x.Channel)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.Title)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(x => x.Slug).HasMaxLength(300);
        builder.Property(x => x.Body).HasColumnType("text");

        builder.HasIndex(x => x.CaseId);
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.Slug).IsUnique();

        builder.HasOne(x => x.Case)
            .WithMany(x => x.Publications)
            .HasForeignKey(x => x.CaseId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(x => x.Review)
            .WithMany(x => x.Publications)
            .HasForeignKey(x => x.ReviewId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}


public sealed class RevokedAccessTokenConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.RevokedAccessToken>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.RevokedAccessToken> builder)
    {
        builder.ToTable("revoked_access_tokens", table => table.HasCheckConstraint(
            "ck_revoked_access_tokens_jti_sha256_hex",
            "jti_sha256 ~ '^[0-9a-f]{64}$'"));

        builder.HasKey(x => x.JtiSha256);

        builder.Property(x => x.JtiSha256)
            .HasColumnName("jti_sha256")
            .HasMaxLength(64)
            .IsFixedLength()
            .IsRequired();

        builder.Property(x => x.ExpiresAtUtc)
            .HasColumnName("expires_at_utc")
            .IsRequired();

        builder.Property(x => x.RevokedAtUtc)
            .HasColumnName("revoked_at_utc")
            .IsRequired();

        builder.HasIndex(x => x.ExpiresAtUtc)
            .HasDatabaseName("ix_revoked_access_tokens_expires_at_utc");
    }
}

public sealed class TenantSourceRegistryEntryConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantSourceRegistryEntry>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantSourceRegistryEntry> builder)
    {
        builder.ToTable("tenant_source_registry_entries", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_source_registry_entries_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_source_registry_entries_canonical_key_not_blank",
                "length(btrim(canonical_key)) > 0");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_source_registry_entries");

        builder.Property(x => x.TenantId)
            .HasColumnName("tenant_id")
            .IsRequired();

        builder.Property(x => x.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.CanonicalKey)
            .HasColumnName("canonical_key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantSourceRegistryLimits.MaxCanonicalKeyLength)
            .IsRequired();

        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.CanonicalKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_source_registry_entries_tenant_canonical_key");
    }
}

public sealed class TenantRawRetrievalConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantRawRetrieval>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantRawRetrieval> builder)
    {
        builder.ToTable("tenant_raw_retrievals", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_raw_retrievals_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrievals_idempotency_key_not_blank",
                "length(btrim(idempotency_key)) > 0");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrievals_final_uri_not_blank",
                "length(btrim(final_uri)) > 0");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrievals_content_sha256_matches_bytes",
                "raw_bytes IS NULL OR content_sha256 = encode(sha256(raw_bytes), 'hex')");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrievals_byte_length_matches_bytes",
                "raw_bytes IS NULL OR byte_length = octet_length(raw_bytes)");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrievals_purge_marker_matches_bytes",
                "(raw_bytes IS NULL) = (purged_at_utc IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrievals_no_pre_parser_evidence_reference",
                "evidence_reference IS NULL");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_raw_retrievals");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.SourceEntryId).HasColumnName("source_entry_id").IsRequired();
        builder.Property(x => x.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRawRetrievalLimits.MaxIdempotencyKeyLength)
            .IsRequired();
        builder.Property(x => x.FinalUri)
            .HasColumnName("final_uri")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRawRetrievalLimits.MaxFinalUriLength)
            .IsRequired();
        builder.Property(x => x.RawBytes).HasColumnName("raw_bytes").HasColumnType("bytea");
        builder.Property(x => x.PurgedAtUtc).HasColumnName("purged_at_utc");
        builder.Property(x => x.ContentSha256)
            .HasColumnName("content_sha256")
            .HasMaxLength(64)
            .IsFixedLength()
            .IsRequired();
        builder.Property(x => x.ByteLength).HasColumnName("byte_length").IsRequired();
        builder.Property(x => x.EvidenceReference).HasColumnName("evidence_reference").HasMaxLength(128);
        builder.Property(x => x.RetrievedAtUtc).HasColumnName("retrieved_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_raw_retrievals_tenant_idempotency_key");
        builder.HasIndex(x => new { x.TenantId, x.SourceEntryId })
            .HasDatabaseName("ix_tenant_raw_retrievals_tenant_source_entry");

        // Target of the fetch-attempt link (#89): a successful attempt can only
        // point at a retrieval of the same tenant and the same source.
        builder.HasAlternateKey(x => new { x.TenantId, x.SourceEntryId, x.Id })
            .HasName("ak_tenant_raw_retrievals_tenant_source_entry_id");

        // Composite key: a retrieval can only point at its own tenant's source.
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantSourceRegistryEntry>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SourceEntryId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .HasConstraintName("fk_tenant_raw_retrievals_tenant_source_entry")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantFetchAttemptConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantFetchAttempt>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantFetchAttempt> builder)
    {
        builder.ToTable("tenant_fetch_attempts", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_attempt_key_not_blank",
                "length(btrim(attempt_key)) > 0");
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_requested_uri_not_blank",
                "length(btrim(requested_uri)) > 0");
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_outcome",
                "outcome IN ('succeeded', 'failed')");
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_failure_class",
                "failure_class IS NULL OR failure_class IN ('network', 'timeout', 'http_status', 'size_limit', 'policy_denied')");
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_http_status_range",
                "http_status IS NULL OR http_status BETWEEN 100 AND 599");
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_outcome_shape",
                "(outcome = 'succeeded' AND raw_retrieval_id IS NOT NULL AND failure_class IS NULL) OR (outcome = 'failed' AND raw_retrieval_id IS NULL AND failure_class IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_tenant_fetch_attempts_http_status_failure_has_status",
                "failure_class IS DISTINCT FROM 'http_status' OR http_status IS NOT NULL");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_fetch_attempts");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.SourceEntryId).HasColumnName("source_entry_id").IsRequired();
        builder.Property(x => x.AttemptKey)
            .HasColumnName("attempt_key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantFetchAttemptLimits.MaxAttemptKeyLength)
            .IsRequired();
        builder.Property(x => x.RequestedUri)
            .HasColumnName("requested_uri")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantFetchAttemptLimits.MaxRequestedUriLength)
            .IsRequired();
        builder.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(16).IsRequired();
        builder.Property(x => x.FailureClass).HasColumnName("failure_class").HasMaxLength(32);
        builder.Property(x => x.HttpStatus).HasColumnName("http_status");
        builder.Property(x => x.RawRetrievalId).HasColumnName("raw_retrieval_id");
        builder.Property(x => x.AttemptedAtUtc).HasColumnName("attempted_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.AttemptKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_fetch_attempts_tenant_attempt_key");
        builder.HasIndex(x => new { x.TenantId, x.SourceEntryId, x.AttemptedAtUtc })
            .HasDatabaseName("ix_tenant_fetch_attempts_tenant_source_attempted_at");
        builder.HasIndex(x => new { x.TenantId, x.SourceEntryId, x.RawRetrievalId })
            .HasDatabaseName("ix_tenant_fetch_attempts_tenant_source_raw_retrieval");

        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantSourceRegistryEntry>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SourceEntryId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .HasConstraintName("fk_tenant_fetch_attempts_tenant_source_entry")
            .OnDelete(DeleteBehavior.Restrict);

        // Composite link: same tenant AND same source as the attempt. With a
        // NULL raw_retrieval_id (failed attempt) the FK is not enforced.
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantRawRetrieval>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SourceEntryId, x.RawRetrievalId })
            .HasPrincipalKey(x => new { x.TenantId, x.SourceEntryId, x.Id })
            .HasConstraintName("fk_tenant_fetch_attempts_tenant_source_raw_retrieval")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantParseRunConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantParseRun>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantParseRun> builder)
    {
        builder.ToTable("tenant_parse_runs", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_run_key_not_blank",
                "length(btrim(run_key)) > 0");
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_parser_name_identity",
                "parser_name ~ '^[a-z0-9][a-z0-9._-]*$'");
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_parser_version_identity",
                "parser_version ~ '^[a-z0-9][a-z0-9._-]*$'");
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_outcome",
                "outcome IN ('failed', 'parsed_unverified')");
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_failure_class",
                "failure_class IS NULL OR failure_class IN ('unsupported_format', 'malformed', 'oversized', 'parser_error')");
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_outcome_shape",
                "(outcome = 'failed' AND failure_class IS NOT NULL) OR (outcome = 'parsed_unverified' AND failure_class IS NULL)");
            // Only VER-P0-07's versioned parser may populate or verify this slot,
            // through its own migration: no pre-parser ev1: reference.
            table.HasCheckConstraint(
                "ck_tenant_parse_runs_no_pre_parser_evidence_reference",
                "evidence_reference IS NULL");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_parse_runs");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.RawRetrievalId).HasColumnName("raw_retrieval_id").IsRequired();
        builder.Property(x => x.RunKey)
            .HasColumnName("run_key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantParseRunLimits.MaxRunKeyLength)
            .IsRequired();
        builder.Property(x => x.ParserName)
            .HasColumnName("parser_name")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantParseRunLimits.MaxParserIdentityLength)
            .IsRequired();
        builder.Property(x => x.ParserVersion)
            .HasColumnName("parser_version")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantParseRunLimits.MaxParserIdentityLength)
            .IsRequired();
        builder.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(24).IsRequired();
        builder.Property(x => x.FailureClass).HasColumnName("failure_class").HasMaxLength(32);
        builder.Property(x => x.EvidenceReference).HasColumnName("evidence_reference").HasMaxLength(128);
        builder.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.RunKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_parse_runs_tenant_run_key");
        builder.HasIndex(x => new { x.TenantId, x.RawRetrievalId, x.StartedAtUtc })
            .HasDatabaseName("ix_tenant_parse_runs_tenant_raw_retrieval_started_at");

        // Composite key: a run can only point at its own tenant's retrieval.
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantRawRetrieval>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.RawRetrievalId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .HasConstraintName("fk_tenant_parse_runs_tenant_raw_retrieval")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantEvidenceChunkConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantEvidenceChunk>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantEvidenceChunk> builder)
    {
        builder.ToTable("tenant_evidence_chunks", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_evidence_chunks_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_evidence_chunks_parent_evidence_ref_shape",
                "parent_evidence_ref ~ '^ev1:[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_tenant_evidence_chunks_ordinal", "ordinal >= 0");
            table.HasCheckConstraint(
                "ck_tenant_evidence_chunks_element_id_not_blank",
                "length(btrim(element_id)) > 0");
            table.HasCheckConstraint(
                "ck_tenant_evidence_chunks_text_not_blank",
                "length(btrim(text)) > 0");
            table.HasCheckConstraint(
                "ck_tenant_evidence_chunks_text_sha256_shape",
                "text_sha256 ~ '^[0-9a-f]{64}$'");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_evidence_chunks");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.ParseRunId).HasColumnName("parse_run_id").IsRequired();
        builder.Property(x => x.RawRetrievalId).HasColumnName("raw_retrieval_id").IsRequired();
        builder.Property(x => x.ParentEvidenceRef).HasColumnName("parent_evidence_ref").HasMaxLength(68).IsRequired();
        builder.Property(x => x.Ordinal).HasColumnName("ordinal").IsRequired();
        builder.Property(x => x.ElementId).HasColumnName("element_id").HasMaxLength(256).IsRequired();
        builder.Property(x => x.Text).HasColumnName("text").IsRequired();
        builder.Property(x => x.TextSha256).HasColumnName("text_sha256").HasMaxLength(64).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.ParseRunId, x.Ordinal })
            .IsUnique()
            .HasDatabaseName("ux_tenant_evidence_chunks_tenant_run_ordinal");
        builder.HasIndex(x => new { x.TenantId, x.ParseRunId, x.ElementId })
            .IsUnique()
            .HasDatabaseName("ux_tenant_evidence_chunks_tenant_run_element");

        // Composite key: a chunk can only point at its own tenant's parse run.
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantParseRun>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ParseRunId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .HasConstraintName("fk_tenant_evidence_chunks_tenant_parse_run")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantEvidenceVerificationConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantEvidenceVerification>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantEvidenceVerification> builder)
    {
        builder.ToTable("tenant_evidence_verifications", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_evidence_verifications_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_evidence_verifications_parent_evidence_ref_shape",
                "parent_evidence_ref ~ '^ev1:[0-9a-f]{64}$'");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_evidence_verifications");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.ParseRunId).HasColumnName("parse_run_id").IsRequired();
        builder.Property(x => x.RawRetrievalId).HasColumnName("raw_retrieval_id").IsRequired();
        builder.Property(x => x.AttestationId).HasColumnName("attestation_id").IsRequired();
        builder.Property(x => x.ParentEvidenceRef).HasColumnName("parent_evidence_ref").HasMaxLength(68).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.ParseRunId })
            .IsUnique()
            .HasDatabaseName("ux_tenant_evidence_verifications_tenant_run");

        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantParseRun>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ParseRunId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .HasConstraintName("fk_tenant_evidence_verifications_tenant_parse_run")
            .OnDelete(DeleteBehavior.Restrict);
        // No FK to the attestation: a FK would turn TRUNCATE of the append-only attestations
        // table into a 0A000 error; the insert guard trigger checks the attestation instead.
    }
}

public sealed class TenantRetrievalAttestationConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantRetrievalAttestation>
{
    // Stored exactly as given: not blank, no surrounding whitespace and no
    // control characters (C0, DEL, C1).
    private static string ExactText(string column) =>
        $"length({column}) > 0 AND {column} = btrim({column}) AND {column} !~ '[\\x01-\\x1f\\x7f-\\x9f]'";

    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantRetrievalAttestation> builder)
    {
        builder.ToTable("tenant_retrieval_attestations", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_attestation_key_shape",
                ExactText("attestation_key"));
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_retriever_identity_shape",
                ExactText("retriever_identity"));
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_publisher_identity_shape",
                ExactText("publisher_identity"));
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_binding_reference_shape",
                ExactText("binding_reference"));
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_binding_mechanism",
                "binding_mechanism IN ('source_registry', 'publisher_signature')");
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_authentication_result",
                "authentication_result IN ('authenticated', 'unauthenticated', 'failed')");
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_jurisdiction_code",
                "jurisdiction ~ '^[a-z0-9][a-z0-9._-]*$'");
            table.HasCheckConstraint(
                "ck_tenant_retrieval_attestations_source_type",
                "source_type IN ('court_record', 'statute', 'regulation', 'register', 'filing', 'other_public_record')");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_retrieval_attestations");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.RawRetrievalId).HasColumnName("raw_retrieval_id").IsRequired();
        builder.Property(x => x.AttestationKey)
            .HasColumnName("attestation_key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRetrievalAttestationLimits.MaxAttestationKeyLength)
            .IsRequired();
        builder.Property(x => x.RetrieverIdentity)
            .HasColumnName("retriever_identity")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRetrievalAttestationLimits.MaxIdentityLength)
            .IsRequired();
        builder.Property(x => x.PublisherIdentity)
            .HasColumnName("publisher_identity")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRetrievalAttestationLimits.MaxIdentityLength)
            .IsRequired();
        builder.Property(x => x.BindingMechanism).HasColumnName("binding_mechanism").HasMaxLength(32).IsRequired();
        builder.Property(x => x.BindingReference)
            .HasColumnName("binding_reference")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRetrievalAttestationLimits.MaxBindingReferenceLength)
            .IsRequired();
        builder.Property(x => x.AuthenticationResult).HasColumnName("authentication_result").HasMaxLength(24).IsRequired();
        builder.Property(x => x.Jurisdiction)
            .HasColumnName("jurisdiction")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRetrievalAttestationLimits.MaxJurisdictionLength)
            .IsRequired();
        builder.Property(x => x.SourceType).HasColumnName("source_type").HasMaxLength(32).IsRequired();
        builder.Property(x => x.AttestedAtUtc).HasColumnName("attested_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.AttestationKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_retrieval_attestations_tenant_attestation_key");
        builder.HasIndex(x => new { x.TenantId, x.RawRetrievalId, x.AttestedAtUtc })
            .HasDatabaseName("ix_tenant_retrieval_attestations_tenant_raw_retrieval_attested_at");

        // Composite key: an attestation can only point at its own tenant's retrieval.
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantRawRetrieval>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.RawRetrievalId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .HasConstraintName("fk_tenant_retrieval_attestations_tenant_raw_retrieval")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantInvestigationEvidenceItemConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationEvidenceItem>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationEvidenceItem> builder)
    {
        builder.ToTable("tenant_investigation_evidence_items", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigation_evidence_items_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            // Stored exactly as given: not blank, no surrounding whitespace, no control characters.
            table.HasCheckConstraint(
                "ck_tenant_investigation_evidence_items_note_shape",
                "note IS NULL OR (length(note) > 0 AND note = btrim(note) AND note !~ '[\\x01-\\x1f\\x7f-\\x9f]')");
            table.HasCheckConstraint(
                "ck_tenant_investigation_evidence_items_collected_by_shape",
                "length(btrim(collected_by_subject)) > 0 AND collected_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_investigation_evidence_items");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.InvestigationId).HasColumnName("investigation_id").IsRequired();
        builder.Property(x => x.EvidenceVerificationId).HasColumnName("evidence_verification_id").IsRequired();
        builder.Property(x => x.Note)
            .HasColumnName("note")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationEvidenceLimits.MaxNoteLength);
        builder.Property(x => x.CollectedBySubject)
            .HasColumnName("collected_by_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.InvestigationId, x.EvidenceVerificationId })
            .IsUnique()
            .HasDatabaseName("ux_tenant_investigation_evidence_items_collected");
        // No FKs: a FK would turn TRUNCATE of the append-only parents into a 0A000 error;
        // the insert guard trigger checks both references instead.
    }
}

public sealed class TenantInvestigationAnnotationConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationAnnotation>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationAnnotation> builder)
    {
        builder.ToTable("tenant_investigation_annotations", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigation_annotations_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            // Stored exactly as given: not blank, no surrounding whitespace, only newlines as control characters.
            table.HasCheckConstraint(
                "ck_tenant_investigation_annotations_text_shape",
                "length(text) > 0 AND text = btrim(text) AND text !~ '[\\x01-\\x09\\x0b-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_investigation_annotations_text_sha256_shape",
                "text_sha256 ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint(
                "ck_tenant_investigation_annotations_author_shape",
                "length(btrim(author_subject)) > 0 AND author_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_investigation_annotations");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.InvestigationId).HasColumnName("investigation_id").IsRequired();
        builder.Property(x => x.EvidenceItemId).HasColumnName("evidence_item_id").IsRequired();
        builder.Property(x => x.Text)
            .HasColumnName("text")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationAnnotationLimits.MaxTextLength)
            .IsRequired();
        builder.Property(x => x.TextSha256)
            .HasColumnName("text_sha256")
            .HasMaxLength(64)
            .IsFixedLength()
            .IsRequired();
        builder.Property(x => x.AuthorSubject)
            .HasColumnName("author_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.EvidenceItemId, x.AuthorSubject, x.TextSha256 })
            .IsUnique()
            .HasDatabaseName("ux_tenant_investigation_annotations_replay");
        builder.HasIndex(x => new { x.TenantId, x.EvidenceItemId, x.CreatedAtUtc })
            .HasDatabaseName("ix_tenant_investigation_annotations_item");
        // No FKs (append-only parents): the insert guard trigger checks the item reference.
    }
}

public sealed class TenantInvestigationBookmarkConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationBookmark>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationBookmark> builder)
    {
        builder.ToTable("tenant_investigation_bookmarks", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigation_bookmarks_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_investigation_bookmarks_subject_shape",
                "length(btrim(subject)) > 0 AND subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.EvidenceItemId, x.Subject }).HasName("pk_tenant_investigation_bookmarks");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.EvidenceItemId).HasColumnName("evidence_item_id").IsRequired();
        builder.Property(x => x.Subject)
            .HasColumnName("subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.InvestigationId).HasColumnName("investigation_id").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.InvestigationId, x.Subject, x.CreatedAtUtc })
            .HasDatabaseName("ix_tenant_investigation_bookmarks_subject");
        // No FKs (append-only parents): the insert guard trigger checks the item reference.
    }
}

public sealed class TenantInvestigationTagConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationTag>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationTag> builder)
    {
        builder.ToTable("tenant_investigation_tags", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigation_tags_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_investigation_tags_subject_shape",
                "length(btrim(subject)) > 0 AND subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_investigation_tags_tag_shape",
                "tag ~ '^[a-z0-9][a-z0-9_.-]*$'");
        });

        builder.HasKey(x => new { x.TenantId, x.InvestigationId, x.Subject, x.Tag }).HasName("pk_tenant_investigation_tags");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.InvestigationId).HasColumnName("investigation_id").IsRequired();
        builder.Property(x => x.Subject)
            .HasColumnName("subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.Tag)
            .HasColumnName("tag")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationTagLimits.MaxTagLength)
            .IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.Subject, x.Tag, x.InvestigationId })
            .HasDatabaseName("ix_tenant_investigation_tags_by_tag");
        // No FKs (append-only parents): the insert guard trigger checks the investigation reference.
    }
}

public sealed class TenantInvestigationShareConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationShare>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationShare> builder)
    {
        builder.ToTable("tenant_investigation_shares", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigation_shares_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_investigation_shares_subject_shape",
                "length(btrim(grantee_subject)) > 0 AND grantee_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]' AND length(btrim(granted_by_subject)) > 0 AND granted_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_investigation_shares_not_self",
                "grantee_subject <> granted_by_subject");
            table.HasCheckConstraint(
                "ck_tenant_investigation_shares_revocation_shape",
                "(revoked_at_utc IS NULL) = (revoked_by_subject IS NULL) AND (revoked_by_subject IS NULL OR (length(btrim(revoked_by_subject)) > 0 AND revoked_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'))");
        });

        builder.HasKey(x => new { x.TenantId, x.InvestigationId, x.GranteeSubject }).HasName("pk_tenant_investigation_shares");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.InvestigationId).HasColumnName("investigation_id").IsRequired();
        builder.Property(x => x.GranteeSubject)
            .HasColumnName("grantee_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.GrantedBySubject)
            .HasColumnName("granted_by_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.GrantedAtUtc).HasColumnName("granted_at_utc").IsRequired();
        builder.Property(x => x.RevokedAtUtc).HasColumnName("revoked_at_utc");
        builder.Property(x => x.RevokedBySubject)
            .HasColumnName("revoked_by_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength);

        builder.HasIndex(x => new { x.TenantId, x.GranteeSubject, x.InvestigationId })
            .HasDatabaseName("ix_tenant_investigation_shares_grantee");
        // No FKs (append-only parents): the insert guard trigger checks the investigation and its creator.
    }
}

public sealed class TenantInvestigationStateEventConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationStateEvent>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationStateEvent> builder)
    {
        builder.ToTable("tenant_investigation_state_events", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigation_state_events_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_investigation_state_events_version_positive",
                "version >= 1");
            table.HasCheckConstraint(
                "ck_tenant_investigation_state_events_state",
                "state IN ('closed', 'open')");
            table.HasCheckConstraint(
                "ck_tenant_investigation_state_events_actor_subject_shape",
                "length(btrim(actor_subject)) > 0 AND actor_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.InvestigationId, x.Version })
            .HasName("pk_tenant_investigation_state_events");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.InvestigationId).HasColumnName("investigation_id").IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").IsRequired();
        builder.Property(x => x.State).HasColumnName("state").HasMaxLength(10).IsRequired();
        builder.Property(x => x.ActorSubject)
            .HasColumnName("actor_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        // No FKs (append-only parents): the insert guard trigger checks the investigation and the version chain.
    }
}

public sealed class TenantRetentionRecordConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantRetentionRecord>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantRetentionRecord> builder)
    {
        builder.ToTable("tenant_raw_retrieval_retention_records", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_raw_retrieval_retention_records_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrieval_retention_records_version_positive",
                "version >= 1");
            table.HasCheckConstraint(
                "ck_tenant_raw_retrieval_retention_records_actor_subject_shape",
                "length(btrim(actor_subject)) > 0 AND actor_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.RawRetrievalId, x.Version })
            .HasName("pk_tenant_raw_retrieval_retention_records");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RawRetrievalId).HasColumnName("raw_retrieval_id").IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").IsRequired();
        builder.Property(x => x.LegalHold).HasColumnName("legal_hold").IsRequired();
        builder.Property(x => x.RetainUntilUtc).HasColumnName("retain_until_utc");
        builder.Property(x => x.ActorSubject)
            .HasColumnName("actor_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantAuditEventLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        // No FK (raw retrievals are immutable parents): the insert guard trigger checks the retrieval and the chain.
    }
}

public sealed class TenantInvestigationConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigation>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigation> builder)
    {
        builder.ToTable("tenant_investigations", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigations_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_investigations_creation_key_not_blank",
                "length(btrim(creation_key)) > 0");
            // Stored exactly as given: not blank, no surrounding whitespace and
            // no control characters (C0, DEL, C1).
            table.HasCheckConstraint(
                "ck_tenant_investigations_title_shape",
                "length(title) > 0 AND title = btrim(title) AND title !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_investigations_created_by_subject_not_blank",
                "length(btrim(created_by_subject)) > 0");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_investigations");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.CreationKey)
            .HasColumnName("creation_key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxCreationKeyLength)
            .IsRequired();
        builder.Property(x => x.Title)
            .HasColumnName("title")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxTitleLength)
            .IsRequired();
        builder.Property(x => x.CreatedBySubject)
            .HasColumnName("created_by_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.CreationKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_investigations_tenant_creation_key");
        builder.HasIndex(x => new { x.TenantId, x.CreatedAtUtc })
            .HasDatabaseName("ix_tenant_investigations_tenant_created_at");
    }
}

public sealed class TenantAuditEventConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantAuditEvent>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantAuditEvent> builder)
    {
        builder.ToTable("tenant_audit_events", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_audit_events_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_audit_events_event_key_not_blank",
                "length(btrim(event_key)) > 0");
            // Lowercase dotted identifiers only: no free text in the audit trail.
            table.HasCheckConstraint(
                "ck_tenant_audit_events_action_shape",
                "action ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$'");
            table.HasCheckConstraint(
                "ck_tenant_audit_events_entity_type_shape",
                "entity_type ~ '^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$'");
            table.HasCheckConstraint(
                "ck_tenant_audit_events_entity_id_shape",
                "length(btrim(entity_id)) > 0 AND entity_id !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_audit_events_actor_subject_shape",
                "length(btrim(actor_subject)) > 0 AND actor_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_audit_events");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.EventKey)
            .HasColumnName("event_key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantAuditEventLimits.MaxEventKeyLength)
            .IsRequired();
        builder.Property(x => x.Action)
            .HasColumnName("action")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantAuditEventLimits.MaxActionLength)
            .IsRequired();
        builder.Property(x => x.EntityType)
            .HasColumnName("entity_type")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantAuditEventLimits.MaxEntityTypeLength)
            .IsRequired();
        builder.Property(x => x.EntityId)
            .HasColumnName("entity_id")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantAuditEventLimits.MaxEntityIdLength)
            .IsRequired();
        builder.Property(x => x.ActorSubject)
            .HasColumnName("actor_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantAuditEventLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.EventKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_audit_events_tenant_event_key");
        builder.HasIndex(x => new { x.TenantId, x.EntityType, x.EntityId, x.OccurredAtUtc })
            .HasDatabaseName("ix_tenant_audit_events_tenant_entity_occurred_at");
    }
}

/// <summary>
/// VER-P0-04 slice 5a (#119): append-only fetch policy revisions per tenant
/// source registry entry. Shapes match <c>SourceFetchPolicyAdmission</c>;
/// rules that need the previous revision (version bump, no re-classification,
/// approved widening) belong to the registry service.
/// </summary>
public sealed class TenantSourceFetchPolicyConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantSourceFetchPolicy>
{
    public const int MaxCodeLength = 64;

    // One-dimensional, non-empty and without NULL elements (ALL() over a NULL
    // element is NULL, which a CHECK would let through).
    private static string DenseArray(string column) =>
        $"array_ndims({column}) = 1 AND cardinality({column}) >= 1 AND array_position({column}, NULL) IS NULL";

    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantSourceFetchPolicy> builder)
    {
        builder.ToTable("tenant_source_fetch_policies", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_tenant_source_fetch_policies_revision_positive", "revision >= 1");
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_policy_version_shape",
                "policy_version ~ '^[a-z0-9][a-z0-9._-]{0,63}$'");
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_jurisdiction_shape",
                "jurisdiction ~ '^[a-z0-9][a-z0-9-]{0,63}$'");
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_source_type_shape",
                "source_type ~ '^[a-z][a-z0-9_]{0,63}$'");
            // Exact lowercase DNS names only; the full host rules (labels, IP
            // literals, local-only suffixes, duplicates) are admission's.
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_allowed_hosts",
                DenseArray("allowed_hosts")
                + " AND cardinality(allowed_hosts) <= 32"
                + " AND array_to_string(allowed_hosts, ',') ~ '^[a-z0-9][a-z0-9.-]*(,[a-z0-9][a-z0-9.-]*)*$'"
                // No element may smuggle a separator (two hosts in one entry).
                + " AND cardinality(string_to_array(array_to_string(allowed_hosts, ','), ',')) = cardinality(allowed_hosts)");
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_allowed_schemes",
                DenseArray("allowed_schemes")
                + " AND cardinality(allowed_schemes) <= 2"
                + " AND allowed_schemes <@ ARRAY['https', 'http']::text[]");
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_http_requires_exception",
                "NOT ('http' = ANY (allowed_schemes)) OR plaintext_http_exception");
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_allowed_ports",
                DenseArray("allowed_ports") + " AND 1 <= ALL (allowed_ports) AND 65535 >= ALL (allowed_ports)");
            table.HasCheckConstraint(
                "ck_tenant_source_fetch_policies_max_redirects_range",
                "max_redirects BETWEEN 0 AND 10");
        });

        builder.HasKey(x => new { x.TenantId, x.Id })
            .HasName("pk_tenant_source_fetch_policies");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.SourceRegistryEntryId).HasColumnName("source_registry_entry_id").IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsRequired();
        builder.Property(x => x.PolicyVersion).HasColumnName("policy_version").HasMaxLength(MaxCodeLength).IsRequired();
        builder.Property(x => x.Jurisdiction).HasColumnName("jurisdiction").HasMaxLength(MaxCodeLength).IsRequired();
        builder.Property(x => x.SourceType).HasColumnName("source_type").HasMaxLength(MaxCodeLength).IsRequired();
        builder.Property(x => x.AllowedHosts).HasColumnName("allowed_hosts").HasColumnType("text[]").IsRequired();
        builder.Property(x => x.AllowedSchemes).HasColumnName("allowed_schemes").HasColumnType("text[]").IsRequired();
        builder.Property(x => x.AllowedPorts).HasColumnName("allowed_ports").HasColumnType("integer[]").IsRequired();
        builder.Property(x => x.MaxRedirects).HasColumnName("max_redirects").IsRequired();
        builder.Property(x => x.PlaintextHttpException).HasColumnName("plaintext_http_exception").IsRequired();
        builder.Property(x => x.WideningApproved).HasColumnName("widening_approved").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.SourceRegistryEntryId, x.Revision })
            .IsUnique()
            .HasDatabaseName("ux_tenant_source_fetch_policies_tenant_source_revision");
        builder.HasIndex(x => new { x.TenantId, x.SourceRegistryEntryId, x.PolicyVersion })
            .IsUnique()
            .HasDatabaseName("ux_tenant_source_fetch_policies_tenant_source_policy_version");

        // Composite key: a policy can only belong to its own tenant's source.
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantSourceRegistryEntry>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SourceRegistryEntryId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .HasConstraintName("fk_tenant_source_fetch_policies_tenant_source_registry_entry")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantRetrievalCheckpointConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantRetrievalCheckpoint>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantRetrievalCheckpoint> builder)
    {
        builder.ToTable("tenant_retrieval_checkpoints", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_retrieval_checkpoints_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_tenant_retrieval_checkpoints_sequence_positive", "sequence >= 1");
            table.HasCheckConstraint(
                "ck_tenant_retrieval_checkpoints_key_not_blank",
                "length(btrim(key)) > 0");
        });

        builder.HasKey(x => new { x.TenantId, x.SourceEntryId })
            .HasName("pk_tenant_retrieval_checkpoints");

        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.SourceEntryId).HasColumnName("source_entry_id").IsRequired();
        builder.Property(x => x.Sequence).HasColumnName("sequence").IsRequired();
        builder.Property(x => x.RawRetrievalId).HasColumnName("raw_retrieval_id").IsRequired();
        builder.Property(x => x.Key)
            .HasColumnName("key")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantRawRetrievalLimits.MaxIdempotencyKeyLength)
            .IsRequired();
        builder.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc").IsRequired();

        // Same tenant, same source, and an existing stored raw retrieval: the checkpoint can never
        // point ahead of persistence or at another tenant's or source's retrieval.
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantRawRetrieval>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SourceEntryId, x.RawRetrievalId })
            .HasPrincipalKey(x => new { x.TenantId, x.SourceEntryId, x.Id })
            .HasConstraintName("fk_tenant_retrieval_checkpoints_tenant_source_raw_retrieval")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantPublicationRevisionConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantPublicationRevision>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantPublicationRevision> builder)
    {
        builder.ToTable("tenant_publication_revisions", table =>
        {
            table.HasCheckConstraint("ck_tenant_publication_revisions_tenant_id_not_empty", "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_tenant_publication_revisions_state", "state IN ('Draft','Submitted','ChangesRequested','Approved','Published','Withdrawn')");
            table.HasCheckConstraint("ck_tenant_publication_revisions_version_nonnegative", "version >= 0");
            table.HasCheckConstraint("ck_tenant_publication_revisions_author_not_blank", "length(btrim(author_id)) > 0");
            table.HasCheckConstraint("ck_tenant_publication_revisions_digest_not_blank", "length(btrim(content_digest)) > 0");
            // Publication authority needs the approved digest to exist and equal the content digest.
            table.HasCheckConstraint("ck_tenant_publication_revisions_published_bound",
                "state NOT IN ('Approved','Published') OR (approved_digest IS NOT NULL AND approved_digest = content_digest)");
            table.HasCheckConstraint("ck_tenant_publication_revisions_published_permitted",
                "state <> 'Published' OR policy_permits_public_display");
            table.HasCheckConstraint("ck_tenant_publication_revisions_evidence_currency",
                "evidence_currency IN ('Current','NonCurrent','Unknown')");
            table.HasCheckConstraint("ck_tenant_publication_revisions_facts_version_nonnegative", "facts_version >= 0");
            // Outside the Approved/Published line the public-reader facts are always the restrictive defaults.
            table.HasCheckConstraint("ck_tenant_publication_revisions_facts_restrictive",
                "state IN ('Approved','Published') OR (restricted AND NOT superseded AND expires_at_utc IS NULL AND freshness_required AND evidence_currency = 'Unknown' AND NOT historical_label_present AND public_citations IS NULL)");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_publication_revisions");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").IsRequired();
        builder.Property(x => x.AuthorId).HasColumnName("author_id").HasMaxLength(200).IsRequired();
        builder.Property(x => x.ContentDigest).HasColumnName("content_digest").HasMaxLength(200).IsRequired();
        builder.Property(x => x.ApprovedDigest).HasColumnName("approved_digest").HasMaxLength(200);
        builder.Property(x => x.PolicyPermitsPublicDisplay).HasColumnName("policy_permits_public_display").IsRequired();
        builder.Property(x => x.State).HasColumnName("state").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").IsRequired();
        builder.Property(x => x.LastOperationId).HasColumnName("last_operation_id").HasMaxLength(200);
        builder.Property(x => x.LastAction).HasColumnName("last_action").HasMaxLength(20);
        builder.Property(x => x.Restricted).HasColumnName("restricted").HasDefaultValue(true).IsRequired();
        builder.Property(x => x.Superseded).HasColumnName("superseded").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
        builder.Property(x => x.FreshnessRequired).HasColumnName("freshness_required").HasDefaultValue(true).IsRequired();
        builder.Property(x => x.EvidenceCurrency).HasColumnName("evidence_currency").HasMaxLength(20).HasDefaultValue("Unknown").IsRequired();
        builder.Property(x => x.HistoricalLabelPresent).HasColumnName("historical_label_present").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.PublicCitationsJson).HasColumnName("public_citations").HasColumnType("jsonb");
        builder.Property(x => x.FactsVersion).HasColumnName("facts_version").HasDefaultValue(0L).IsRequired();
    }
}

public sealed class TenantPublicationTransitionConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantPublicationTransition>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantPublicationTransition> builder)
    {
        builder.ToTable("tenant_publication_transitions", table =>
        {
            table.HasCheckConstraint("ck_tenant_publication_transitions_version_positive", "version >= 1");
            table.HasCheckConstraint("ck_tenant_publication_transitions_text_not_blank",
                "length(btrim(operation_id)) > 0 AND length(btrim(actor_id)) > 0 AND length(btrim(actor_role)) > 0");
        });

        builder.HasKey(x => new { x.TenantId, x.RevisionId, x.Version }).HasName("pk_tenant_publication_transitions");
        builder.HasIndex(x => new { x.TenantId, x.RevisionId, x.OperationId }).IsUnique()
            .HasDatabaseName("ux_tenant_publication_transitions_operation");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RevisionId).HasColumnName("revision_id").IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").IsRequired();
        builder.Property(x => x.OperationId).HasColumnName("operation_id").HasMaxLength(200).IsRequired();
        builder.Property(x => x.Action).HasColumnName("action").HasMaxLength(20).IsRequired();
        builder.Property(x => x.FromState).HasColumnName("from_state").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ToState).HasColumnName("to_state").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ActorId).HasColumnName("actor_id").HasMaxLength(200).IsRequired();
        builder.Property(x => x.ActorRole).HasColumnName("actor_role").HasMaxLength(20).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantPublicationRevision>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.RevisionId })
            .HasConstraintName("fk_tenant_publication_transitions_tenant_revision")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantPublicationVisibilityChangeConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantPublicationVisibilityChange>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantPublicationVisibilityChange> builder)
    {
        builder.ToTable("tenant_publication_visibility_changes", table =>
        {
            table.HasCheckConstraint("ck_tenant_publication_visibility_changes_versions", "facts_version >= 1 AND revision_version >= 0");
            table.HasCheckConstraint("ck_tenant_publication_visibility_changes_kind", "kind IN ('Set','Reset')");
            table.HasCheckConstraint("ck_tenant_publication_visibility_changes_text_not_blank",
                "length(btrim(operation_id)) > 0 AND length(btrim(actor_id)) > 0 AND length(btrim(actor_role)) > 0");
            table.HasCheckConstraint("ck_tenant_publication_visibility_changes_digest", "request_digest ~ '^[0-9a-f]{64}$'");
        });

        builder.HasKey(x => new { x.TenantId, x.RevisionId, x.FactsVersion }).HasName("pk_tenant_publication_visibility_changes");
        builder.HasIndex(x => new { x.TenantId, x.RevisionId, x.OperationId }).IsUnique()
            .HasDatabaseName("ux_tenant_publication_visibility_changes_operation");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RevisionId).HasColumnName("revision_id").IsRequired();
        builder.Property(x => x.FactsVersion).HasColumnName("facts_version").IsRequired();
        builder.Property(x => x.RevisionVersion).HasColumnName("revision_version").IsRequired();
        builder.Property(x => x.OperationId).HasColumnName("operation_id").HasMaxLength(220).IsRequired();
        builder.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(10).IsRequired();
        builder.Property(x => x.RequestDigest).HasColumnName("request_digest").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ActorId).HasColumnName("actor_id").HasMaxLength(200).IsRequired();
        builder.Property(x => x.ActorRole).HasColumnName("actor_role").HasMaxLength(20).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantPublicationRevision>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.RevisionId })
            .HasConstraintName("fk_tenant_publication_visibility_changes_tenant_revision")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TenantSavedSearchConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantSavedSearch>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantSavedSearch> builder)
    {
        builder.ToTable("tenant_saved_searches", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_saved_searches_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_saved_searches_subject_shape",
                "length(btrim(subject)) > 0 AND subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_saved_searches_name_shape",
                "length(btrim(name)) > 0 AND name = btrim(name) AND name !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_saved_searches_query_shape",
                "length(btrim(query)) > 0 AND query !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_saved_searches_freshness_known",
                "freshness IS NULL OR freshness IN ('Current', 'Stale', 'Unknown', 'Superseded')");
            table.HasCheckConstraint("ck_tenant_saved_searches_version_positive", "version >= 1");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_saved_searches");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").IsRequired();
        builder.Property(x => x.Subject)
            .HasColumnName("subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.Name)
            .HasColumnName("name")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantSavedSearchLimits.MaxNameLength)
            .IsRequired();
        builder.Property(x => x.Query)
            .HasColumnName("query")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxQueryLength)
            .IsRequired();
        builder.Property(x => x.SourceEntryId).HasColumnName("source_entry_id");
        builder.Property(x => x.Jurisdiction).HasColumnName("jurisdiction")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.SourceType).HasColumnName("source_type")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.Freshness).HasColumnName("freshness").HasMaxLength(16);
        builder.Property(x => x.ParserName).HasColumnName("parser_name")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.ParserVersion).HasColumnName("parser_version")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.SubjectTerm).HasColumnName("subject_term")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").HasDefaultValue(1).IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.Subject, x.Name })
            .IsUnique()
            .HasDatabaseName("ux_tenant_saved_searches_name");
        builder.HasIndex(x => new { x.TenantId, x.Subject, x.CreatedAtUtc })
            .HasDatabaseName("ix_tenant_saved_searches_subject");
    }
}

public sealed class TenantSavedSearchVersionConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantSavedSearchVersion>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantSavedSearchVersion> builder)
    {
        builder.ToTable("tenant_saved_search_versions", table =>
        {
            table.HasCheckConstraint("ck_tenant_saved_search_versions_version_positive", "version >= 1");
            table.HasCheckConstraint(
                "ck_tenant_saved_search_versions_freshness_known",
                "freshness IS NULL OR freshness IN ('Current', 'Stale', 'Unknown', 'Superseded')");
            table.HasCheckConstraint(
                "ck_tenant_saved_search_versions_name_shape",
                "length(btrim(name)) > 0 AND name = btrim(name) AND name !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_saved_search_versions_query_shape",
                "length(btrim(query)) > 0 AND query !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.SavedSearchId, x.Version }).HasName("pk_tenant_saved_search_versions");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.SavedSearchId).HasColumnName("saved_search_id").IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantSavedSearchLimits.MaxNameLength).IsRequired();
        builder.Property(x => x.Query).HasColumnName("query")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxQueryLength).IsRequired();
        builder.Property(x => x.SourceEntryId).HasColumnName("source_entry_id");
        builder.Property(x => x.Jurisdiction).HasColumnName("jurisdiction")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.SourceType).HasColumnName("source_type")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.Freshness).HasColumnName("freshness").HasMaxLength(16);
        builder.Property(x => x.ParserName).HasColumnName("parser_name")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.ParserVersion).HasColumnName("parser_version")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.SubjectTerm).HasColumnName("subject_term")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.EvidenceSearchLimits.MaxFilterLength);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantSavedSearch>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SavedSearchId })
            .HasConstraintName("fk_tenant_saved_search_versions_saved_search")
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class TenantInvestigationFolderConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationFolder>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantInvestigationFolder> builder)
    {
        builder.ToTable("tenant_investigation_folders", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_investigation_folders_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_investigation_folders_subject_shape",
                "length(btrim(subject)) > 0 AND subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_investigation_folders_name_shape",
                "name ~ '^[A-Za-z0-9_.-]+( [A-Za-z0-9_.-]+)*$'");
        });

        builder.HasKey(x => new { x.TenantId, x.InvestigationId, x.Subject }).HasName("pk_tenant_investigation_folders");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.InvestigationId).HasColumnName("investigation_id").IsRequired();
        builder.Property(x => x.Subject)
            .HasColumnName("subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.Name)
            .HasColumnName("name")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationFolderLimits.MaxNameLength)
            .IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        // No FKs (append-only parents): the guard trigger checks the investigation reference.
    }
}

public sealed class TenantPublicationReviewerAssignmentConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantPublicationReviewerAssignment>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantPublicationReviewerAssignment> builder)
    {
        builder.ToTable("tenant_publication_reviewer_assignments", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_publication_reviewer_assignments_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_publication_reviewer_assignments_reviewer_shape",
                "length(btrim(reviewer_subject)) > 0 AND reviewer_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_publication_reviewer_assignments_assigned_by_shape",
                "length(btrim(assigned_by)) > 0 AND assigned_by !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.RevisionId }).HasName("pk_tenant_publication_reviewer_assignments");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RevisionId).HasColumnName("revision_id").IsRequired();
        builder.Property(x => x.ReviewerSubject)
            .HasColumnName("reviewer_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.AssignedBy)
            .HasColumnName("assigned_by")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.AssignedAtUtc).HasColumnName("assigned_at_utc").IsRequired();
        // No FK (append-only parents): the guard trigger checks the revision reference.
    }
}

public sealed class TenantPublicationCommentConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantPublicationComment>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantPublicationComment> builder)
    {
        builder.ToTable("tenant_publication_comments", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_publication_comments_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_publication_comments_client_key_not_empty",
                "client_key <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_publication_comments_author_shape",
                "length(btrim(author_subject)) > 0 AND author_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_publication_comments_body_shape",
                "length(btrim(body)) > 0 AND char_length(body) <= 2000 AND body !~ '[\\x01-\\x08\\x0b\\x0c\\x0e-\\x1f\\x7f-\\x9f]'");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_publication_comments");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").IsRequired();
        builder.Property(x => x.RevisionId).HasColumnName("revision_id").IsRequired();
        builder.Property(x => x.ClientKey).HasColumnName("client_key").IsRequired();
        builder.Property(x => x.AuthorSubject)
            .HasColumnName("author_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.Body)
            .HasColumnName("body")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantPublicationCommentRules.MaxBodyLength)
            .IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.HasIndex(x => new { x.TenantId, x.RevisionId, x.ClientKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_publication_comments_revision_client_key");
        builder.HasIndex(x => new { x.TenantId, x.RevisionId, x.CreatedAtUtc })
            .HasDatabaseName("ix_tenant_publication_comments_revision_created");
        // No FK (append-only parents): the guard trigger checks the revision reference.
    }
}

public sealed class TenantPublicationDisputeConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantPublicationDispute>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantPublicationDispute> builder)
    {
        builder.ToTable("tenant_publication_disputes", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_publication_disputes_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_publication_disputes_client_key_not_empty",
                "client_key <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_publication_disputes_decision_version_positive",
                "decision_version > 0");
            table.HasCheckConstraint(
                "ck_tenant_publication_disputes_subjects_shape",
                "length(btrim(opened_by_subject)) > 0 AND opened_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]' AND (resolved_by_subject IS NULL OR (length(btrim(resolved_by_subject)) > 0 AND resolved_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'))");
            table.HasCheckConstraint(
                "ck_tenant_publication_disputes_text_shape",
                "length(btrim(reason)) > 0 AND char_length(reason) <= 2000 AND reason !~ '[\\x01-\\x08\\x0b\\x0c\\x0e-\\x1f\\x7f-\\x9f]' AND (resolution_note IS NULL OR (length(btrim(resolution_note)) > 0 AND char_length(resolution_note) <= 2000 AND resolution_note !~ '[\\x01-\\x08\\x0b\\x0c\\x0e-\\x1f\\x7f-\\x9f]'))");
            table.HasCheckConstraint(
                "ck_tenant_publication_disputes_resolution_all_or_none",
                "(resolved_by_subject IS NULL) = (resolution_note IS NULL) AND (resolved_by_subject IS NULL) = (resolved_at_utc IS NULL) AND (resolved_by_subject IS NULL OR resolved_by_subject <> opened_by_subject)");
        });

        builder.HasKey(x => new { x.TenantId, x.Id }).HasName("pk_tenant_publication_disputes");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Id).HasColumnName("id").IsRequired();
        builder.Property(x => x.RevisionId).HasColumnName("revision_id").IsRequired();
        builder.Property(x => x.ClientKey).HasColumnName("client_key").IsRequired();
        builder.Property(x => x.DecisionVersion).HasColumnName("decision_version").IsRequired();
        builder.Property(x => x.OpenedBySubject)
            .HasColumnName("opened_by_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength)
            .IsRequired();
        builder.Property(x => x.Reason)
            .HasColumnName("reason")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantPublicationCommentRules.MaxBodyLength)
            .IsRequired();
        builder.Property(x => x.OpenedAtUtc).HasColumnName("opened_at_utc").IsRequired();
        builder.Property(x => x.ResolvedBySubject)
            .HasColumnName("resolved_by_subject")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantInvestigationLimits.MaxSubjectLength);
        builder.Property(x => x.ResolutionNote)
            .HasColumnName("resolution_note")
            .HasMaxLength(VeritasAtlas.Application.Interfaces.TenantPublicationCommentRules.MaxBodyLength);
        builder.Property(x => x.ResolvedAtUtc).HasColumnName("resolved_at_utc");
        builder.HasIndex(x => new { x.TenantId, x.RevisionId, x.ClientKey })
            .IsUnique()
            .HasDatabaseName("ux_tenant_publication_disputes_revision_client_key");
        builder.HasIndex(x => new { x.TenantId, x.RevisionId, x.OpenedAtUtc })
            .HasDatabaseName("ix_tenant_publication_disputes_revision_opened");
        // No FK (append-only parents): the guard trigger checks the revision and decision reference.
    }
}

public sealed class TenantPublicationRevisionEvidenceConfiguration : IEntityTypeConfiguration<VeritasAtlas.Infrastructure.Persistence.TenantPublicationRevisionEvidence>
{
    public void Configure(EntityTypeBuilder<VeritasAtlas.Infrastructure.Persistence.TenantPublicationRevisionEvidence> builder)
    {
        builder.ToTable("tenant_publication_revision_evidence", table =>
        {
            table.HasCheckConstraint(
                "ck_tenant_publication_revision_evidence_tenant_id_not_empty",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint(
                "ck_tenant_publication_revision_evidence_ref_shape",
                "evidence_ref ~ '^ev1:[0-9a-f]{64}$'");
            table.HasCheckConstraint(
                "ck_tenant_publication_revision_evidence_subject_shape",
                "length(btrim(added_by_subject)) > 0 AND added_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
            table.HasCheckConstraint(
                "ck_tenant_publication_revision_evidence_policy_shape",
                "historical_evidence_allowed OR NOT historical_time_context_preserved");
        });

        builder.HasKey(x => new { x.TenantId, x.RevisionId, x.EvidenceRef }).HasName("pk_tenant_publication_revision_evidence");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RevisionId).HasColumnName("revision_id").IsRequired();
        builder.Property(x => x.EvidenceRef).HasColumnName("evidence_ref").HasMaxLength(VeritasAtlas.Application.Interfaces.PublicationEvidenceLimits.EvidenceRefLength).IsRequired();
        builder.Property(x => x.FreshnessRequired).HasColumnName("freshness_required").IsRequired();
        builder.Property(x => x.HistoricalEvidenceAllowed).HasColumnName("historical_evidence_allowed").IsRequired();
        builder.Property(x => x.HistoricalTimeContextPreserved).HasColumnName("historical_time_context_preserved").IsRequired();
        builder.Property(x => x.AddedBySubject).HasColumnName("added_by_subject").HasMaxLength(200).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.HasOne<VeritasAtlas.Infrastructure.Persistence.TenantPublicationRevision>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.RevisionId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_tenant_publication_revision_evidence_revision");
        // The evidence reference itself has no FK (verification rows are append-only and keyed by id): the guard trigger checks
        // that it is a verified reference of the same tenant.
    }
}
