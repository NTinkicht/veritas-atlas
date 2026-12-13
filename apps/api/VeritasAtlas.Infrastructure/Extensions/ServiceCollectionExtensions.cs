using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Parsing;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddVeritasAtlasInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' was not found.");

        services.AddDbContext<VeritasAtlasDbContext>(options =>
            options.UseNpgsql(connectionString));

        services.AddScoped<IPersonService, PersonService>();
        services.AddScoped<ISourceService, SourceService>();
        services.AddScoped<IDocumentService, DocumentService>();
        services.AddScoped<IEvidenceService, EvidenceService>();
        services.AddScoped<IStatementService, StatementService>();
        services.AddScoped<StatementService>();
        services.AddScoped<IClaimService, ClaimService>();
        services.AddScoped<ContradictionSliceService>();
        services.AddScoped<WorkflowTransitionService>();
        services.AddSingleton<PersistentWorkflowAuditService>();
        services.AddSingleton<ScenarioPersistenceService>();
        services.AddSingleton<WorkflowAuditStore>();
        services.AddSingleton<WorkflowIntegrityService>();
        services.AddScoped<WorkflowOrchestratorService>();
        services.AddScoped<ClaimSliceService>();
        services.AddScoped<IContradictionService, ContradictionService>();
        services.AddScoped<ICaseService, CaseService>();
        services.AddScoped<IAgentRunService, AgentRunService>();
        services.AddScoped<IReviewService, ReviewService>();
        services.AddScoped<IPublicationService, PublicationService>();
        services.AddScoped<IAccessTokenRevocationStore, EfAccessTokenRevocationStore>();
        services.AddScoped<ITenantSourceRegistry, EfTenantSourceRegistry>();
        services.AddScoped<ITenantSourceFetchPolicyRegistry, EfTenantSourceFetchPolicyRegistry>();
        services.AddScoped<ITenantRawRetrievalLedger, EfTenantRawRetrievalLedger>();
        services.AddScoped<ITenantFetchAttemptLedger, EfTenantFetchAttemptLedger>();
        services.AddSingleton<IHostAddressResolver, SystemHostAddressResolver>();
        services.AddSingleton<RawSourceHttpClient>(sp =>
        {
            var resolver = sp.GetRequiredService<IHostAddressResolver>();
            return new RawSourceHttpClient(new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectCallback = async (context, ct) =>
                    await GuardedConnect.ConnectAsync(context.DnsEndPoint, resolver, ct),
            }) { Timeout = Timeout.InfiniteTimeSpan });
        });
        services.AddScoped<IRawSourceFetcher>(sp => new HttpRawSourceFetcher(
            sp.GetRequiredService<RawSourceHttpClient>().Client,
            sp.GetRequiredService<IHostAddressResolver>(),
            sp.GetRequiredService<ITenantSourceFetchPolicyRegistry>(),
            sp.GetRequiredService<ITenantFetchAttemptLedger>(),
            sp.GetRequiredService<ITenantRawRetrievalLedger>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<IRefreshCandidateStore, EfRefreshCandidateStore>();
        services.AddScoped<ITenantParseRunLedger, EfTenantParseRunLedger>();
        services.AddScoped<IEvidenceParseService>(sp => new EfEvidenceParseService(
            sp.GetRequiredService<VeritasAtlasDbContext>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<ITenantRetrievalAttestationLedger, EfTenantRetrievalAttestationLedger>();
        services.AddSingleton<IPublisherBindingVerifier, FailClosedPublisherBindingVerifier>();
        services.AddScoped<IEvidenceVerificationService>(sp => new EfEvidenceVerificationService(
            sp.GetRequiredService<VeritasAtlasDbContext>(),
            sp.GetRequiredService<IPublisherBindingVerifier>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<ITenantRetrievalCheckpointStore, EfTenantRetrievalCheckpointStore>();
        services.AddScoped<ITenantPublicationRevisionStore>(sp => new EfTenantPublicationRevisionStore(
            sp.GetRequiredService<VeritasAtlasDbContext>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<IPublicationEvidenceRevalidator>()));
        services.AddScoped<IPublicationEvidenceRevalidator, EfPublicationEvidenceRevalidator>();
        services.AddScoped<IPublicPublicationReader>(sp => new EfPublicPublicationReader(
            sp.GetRequiredService<VeritasAtlasDbContext>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<IPublicationEvidenceRevalidator>()));
        services.AddScoped<ITenantInvestigationStore, EfTenantInvestigationStore>();
        services.AddScoped<ITenantRetentionRecordStore, EfTenantRetentionRecordStore>();
        services.AddScoped<ITenantRawRetrievalPurgeStore, EfTenantRawRetrievalPurgeStore>();
        services.AddScoped<ITenantInvestigationEvidenceStore, EfTenantInvestigationEvidenceStore>();
        services.AddScoped<ITenantInvestigationAnnotationStore, EfTenantInvestigationAnnotationStore>();
        services.AddScoped<ITenantInvestigationBookmarkStore, EfTenantInvestigationBookmarkStore>();
        services.AddScoped<ITenantInvestigationTagStore, EfTenantInvestigationTagStore>();
        services.AddScoped<ITenantInvestigationFolderStore, EfTenantInvestigationFolderStore>();
        services.AddScoped<ITenantPublicationReviewerAssignmentStore, EfTenantPublicationReviewerAssignmentStore>();
        services.AddScoped<ITenantPublicationCommentStore, EfTenantPublicationCommentStore>();
        services.AddScoped<ITenantPublicationDisputeStore, EfTenantPublicationDisputeStore>();
        services.AddScoped<ITenantPublicationEvidenceStore>(sp => new EfTenantPublicationEvidenceStore(
            sp.GetRequiredService<VeritasAtlasDbContext>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<ITenantPublicationDecisionStore, EfTenantPublicationDecisionStore>();
        services.AddScoped<ITenantQualitySummaryStore, EfTenantQualitySummaryStore>();
        services.AddScoped<IUnsupportedClaimRateService, EfUnsupportedClaimRateService>();
        services.AddScoped<ITenantSourceRevisionChangeStore, EfTenantSourceRevisionChangeStore>();
        services.AddScoped<ITenantSavedSearchStore, EfTenantSavedSearchStore>();
        services.AddScoped<ITenantInvestigationShareStore, EfTenantInvestigationShareStore>();
        services.AddSingleton<ISourceFreshnessPolicyResolver, FailClosedSourceFreshnessPolicyResolver>();
        services.AddSingleton<ISourceRevisionEvidenceProvider, FailClosedSourceRevisionEvidenceProvider>();
        services.AddScoped<IEvidenceFreshnessService>(sp => new EfEvidenceFreshnessService(
            sp.GetRequiredService<VeritasAtlasDbContext>(),
            sp.GetRequiredService<ISourceFreshnessPolicyResolver>(),
            sp.GetRequiredService<ISourceRevisionEvidenceProvider>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<IEvidenceSearchService, EfEvidenceSearchService>();
        services.AddScoped<IEvidenceDetailService, EfEvidenceDetailService>();
        services.AddSingleton<IClaimExtractor, ClaimExtractionV1>();
        services.AddScoped<IClaimCandidateService, EfClaimCandidateService>();
        services.AddScoped<IStatementClassificationService, EfStatementClassificationService>();
        services.AddScoped<IClaimEvidenceValidationService, EfClaimEvidenceValidationService>();
        services.AddScoped<ITenantAuditEventStore, EfTenantAuditEventStore>();

        return services;
    }
}


