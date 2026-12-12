using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Domain.Entities;
using VeritasAtlas.Infrastructure.Configurations;

namespace VeritasAtlas.Infrastructure.Persistence;

public sealed class VeritasAtlasDbContext : DbContext
{
    public VeritasAtlasDbContext(DbContextOptions<VeritasAtlasDbContext> options) : base(options)
    {
    }

    public DbSet<Person> Persons => Set<Person>();
    public DbSet<Alias> Aliases => Set<Alias>();
    public DbSet<Source> Sources => Set<Source>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<Evidence> Evidences => Set<Evidence>();
    public DbSet<Statement> Statements => Set<Statement>();
    public DbSet<Claim> Claims => Set<Claim>();
    public DbSet<Contradiction> Contradictions => Set<Contradiction>();
    public DbSet<Case> Cases => Set<Case>();
    public DbSet<ConfidenceScore> ConfidenceScores => Set<ConfidenceScore>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Publication> Publications => Set<Publication>();
    public DbSet<RevokedAccessToken> RevokedAccessTokens => Set<RevokedAccessToken>();
    public DbSet<TenantSourceRegistryEntry> TenantSourceRegistryEntries => Set<TenantSourceRegistryEntry>();

    public DbSet<TenantRawRetrieval> TenantRawRetrievals => Set<TenantRawRetrieval>();

    public DbSet<TenantFetchAttempt> TenantFetchAttempts => Set<TenantFetchAttempt>();

    public DbSet<TenantParseRun> TenantParseRuns => Set<TenantParseRun>();

    public DbSet<TenantEvidenceChunk> TenantEvidenceChunks => Set<TenantEvidenceChunk>();
    public DbSet<TenantEvidenceVerification> TenantEvidenceVerifications => Set<TenantEvidenceVerification>();

    public DbSet<TenantRetrievalAttestation> TenantRetrievalAttestations => Set<TenantRetrievalAttestation>();

    public DbSet<TenantRetrievalCheckpoint> TenantRetrievalCheckpoints => Set<TenantRetrievalCheckpoint>();

    public DbSet<TenantSourceFetchPolicy> TenantSourceFetchPolicies => Set<TenantSourceFetchPolicy>();

    public DbSet<TenantInvestigation> TenantInvestigations => Set<TenantInvestigation>();

    public DbSet<TenantInvestigationEvidenceItem> TenantInvestigationEvidenceItems => Set<TenantInvestigationEvidenceItem>();

    public DbSet<TenantInvestigationAnnotation> TenantInvestigationAnnotations => Set<TenantInvestigationAnnotation>();

    public DbSet<TenantInvestigationBookmark> TenantInvestigationBookmarks => Set<TenantInvestigationBookmark>();
    public DbSet<TenantInvestigationTag> TenantInvestigationTags => Set<TenantInvestigationTag>();
    public DbSet<TenantInvestigationFolder> TenantInvestigationFolders => Set<TenantInvestigationFolder>();
    public DbSet<TenantPublicationReviewerAssignment> TenantPublicationReviewerAssignments => Set<TenantPublicationReviewerAssignment>();
    public DbSet<TenantPublicationComment> TenantPublicationComments => Set<TenantPublicationComment>();
    public DbSet<TenantPublicationDispute> TenantPublicationDisputes => Set<TenantPublicationDispute>();
    public DbSet<TenantPublicationRevisionEvidence> TenantPublicationRevisionEvidence => Set<TenantPublicationRevisionEvidence>();
    public DbSet<TenantSavedSearch> TenantSavedSearches => Set<TenantSavedSearch>();
    public DbSet<TenantSavedSearchVersion> TenantSavedSearchVersions => Set<TenantSavedSearchVersion>();
    public DbSet<TenantInvestigationShare> TenantInvestigationShares => Set<TenantInvestigationShare>();
    public DbSet<TenantInvestigationStateEvent> TenantInvestigationStateEvents => Set<TenantInvestigationStateEvent>();
    public DbSet<TenantRetentionRecord> TenantRetentionRecords => Set<TenantRetentionRecord>();

    public DbSet<TenantAuditEvent> TenantAuditEvents => Set<TenantAuditEvent>();

    public DbSet<TenantPublicationRevision> TenantPublicationRevisions => Set<TenantPublicationRevision>();

    public DbSet<TenantPublicationTransition> TenantPublicationTransitions => Set<TenantPublicationTransition>();

    public DbSet<TenantPublicationVisibilityChange> TenantPublicationVisibilityChanges => Set<TenantPublicationVisibilityChange>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new PersonConfiguration());
        modelBuilder.ApplyConfiguration(new AliasConfiguration());
        modelBuilder.ApplyConfiguration(new SourceConfiguration());
        modelBuilder.ApplyConfiguration(new DocumentConfiguration());
        modelBuilder.ApplyConfiguration(new EvidenceConfiguration());
        modelBuilder.ApplyConfiguration(new StatementConfiguration());
        modelBuilder.ApplyConfiguration(new ClaimConfiguration());
        modelBuilder.ApplyConfiguration(new ContradictionConfiguration());
        modelBuilder.ApplyConfiguration(new CaseConfiguration());
        modelBuilder.ApplyConfiguration(new ConfidenceScoreConfiguration());
        modelBuilder.ApplyConfiguration(new AgentRunConfiguration());
        modelBuilder.ApplyConfiguration(new ReviewConfiguration());
        modelBuilder.ApplyConfiguration(new PublicationConfiguration());
        modelBuilder.ApplyConfiguration(new RevokedAccessTokenConfiguration());
        modelBuilder.ApplyConfiguration(new TenantSourceRegistryEntryConfiguration());
        modelBuilder.ApplyConfiguration(new TenantRawRetrievalConfiguration());
        modelBuilder.ApplyConfiguration(new TenantFetchAttemptConfiguration());
        modelBuilder.ApplyConfiguration(new TenantParseRunConfiguration());
        modelBuilder.ApplyConfiguration(new TenantEvidenceChunkConfiguration());
        modelBuilder.ApplyConfiguration(new TenantEvidenceVerificationConfiguration());
        modelBuilder.ApplyConfiguration(new TenantRetrievalAttestationConfiguration());
        modelBuilder.ApplyConfiguration(new TenantRetrievalCheckpointConfiguration());
        modelBuilder.ApplyConfiguration(new TenantSourceFetchPolicyConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationEvidenceItemConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationAnnotationConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationBookmarkConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationTagConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationFolderConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPublicationReviewerAssignmentConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPublicationCommentConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPublicationDisputeConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPublicationRevisionEvidenceConfiguration());
        modelBuilder.ApplyConfiguration(new TenantSavedSearchConfiguration());
        modelBuilder.ApplyConfiguration(new TenantSavedSearchVersionConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationShareConfiguration());
        modelBuilder.ApplyConfiguration(new TenantInvestigationStateEventConfiguration());
        modelBuilder.ApplyConfiguration(new TenantRetentionRecordConfiguration());
        modelBuilder.ApplyConfiguration(new TenantAuditEventConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPublicationRevisionConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPublicationTransitionConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPublicationVisibilityChangeConfiguration());

        base.OnModelCreating(modelBuilder);
    }
}
