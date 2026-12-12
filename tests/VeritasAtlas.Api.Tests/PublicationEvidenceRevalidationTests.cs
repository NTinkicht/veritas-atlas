using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-16 gap 1, slice 2 (#511), over real PostgreSQL: the public reader revalidates the evidence bound to a published
/// revision at every serve and derives currency on the server clock instead of trusting the publisher-supplied fact.
/// Every hidden case is compared with a positive control on the same kind of row.
/// </summary>
[TestClass]
public sealed class PublicationEvidenceRevalidationTests
{
    internal static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    internal static readonly DateTime At = new(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);
    internal static readonly DateTime Fresh = At.AddMinutes(30);
    internal static readonly DateTime Aged = At.AddHours(3);
    private const string Uri = "https://www.legislation.gov.uk/synthetic/act/1/data.xml";
    internal static readonly SourceFreshnessPolicy Policy = new("p1", "v1", "synthetic", true, 3600, "etag", false, "registry");

    internal sealed class FixedPolicies(SourceFreshnessPolicy? policy) : ISourceFreshnessPolicyResolver
    {
        public Task<SourceFreshnessPolicyResolution?> ResolveAsync(Guid t, Guid s, CancellationToken ct) =>
            Task.FromResult<SourceFreshnessPolicyResolution?>(policy is null ? null : new(policy, policy));
    }

    internal sealed class Revisions(bool replaced) : ISourceRevisionEvidenceProvider
    {
        public Task<SourceRevisionEvidence> GetAsync(Guid t, Guid r, CancellationToken ct) =>
            Task.FromResult(new SourceRevisionEvidence(replaced, replaced, replaced));
    }

    internal sealed class EchoVerifier : IPublisherBindingVerifier
    {
        public Task<PublisherBindingVerification> VerifyAsync(AttestationClaim c, CancellationToken ct) =>
            Task.FromResult(new PublisherBindingVerification(
                c.PublisherIdentity, c.BindingMechanism, c.BindingReference, c.FinalUri, c.ContentSha256, true));
    }

    internal sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private static EfPublicPublicationReader Reader(VeritasAtlasDbContext db, DateTime now, bool replaced = false)
    {
        var time = new FixedTime(now);
        var validator = new EfClaimEvidenceValidationService(
            db, new EfEvidenceFreshnessService(db, new FixedPolicies(Policy), new Revisions(replaced), time));
        return new EfPublicPublicationReader(db, time, new EfPublicationEvidenceRevalidator(db, validator));
    }

    [TestMethod]
    public async Task CurrentEvidenceIsServedUntilTheFakeClockAgesItPastThePolicy()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");
        var id = await PublishedAsync(db, TenantA, freshnessRequired: true, historicalLabel: false, (ev, true, false, false));

        var served = await Reader(db, Fresh).GetAsync(id, CancellationToken.None);
        Assert.IsNotNull(served);
        Assert.AreEqual("current", served.FreshnessLabel);
        // Stored evidence_currency still says Current: only the server-derived currency can hide it.
        Assert.IsNull(await Reader(db, Aged).GetAsync(id, CancellationToken.None));
    }

    [TestMethod]
    public async Task AFreshnessRequiredRevisionWithoutBoundEvidenceIsHiddenDespiteAStoredCurrentFact()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");
        var bare = await PublishedAsync(db, TenantA, freshnessRequired: true, historicalLabel: false);
        var bound = await PublishedAsync(db, TenantA, freshnessRequired: true, historicalLabel: false, (ev, true, false, false));

        Assert.IsNull(await Reader(db, Fresh).GetAsync(bare, CancellationToken.None));
        Assert.IsNotNull(await Reader(db, Fresh).GetAsync(bound, CancellationToken.None));
    }

    [TestMethod]
    public async Task EvidenceSupersededAfterPublishHidesTheRevision()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");
        var id = await PublishedAsync(db, TenantA, freshnessRequired: true, historicalLabel: false, (ev, true, false, false));

        Assert.IsNotNull(await Reader(db, Fresh, replaced: false).GetAsync(id, CancellationToken.None));
        Assert.IsNull(await Reader(db, Fresh, replaced: true).GetAsync(id, CancellationToken.None));
    }

    [TestMethod]
    public async Task TamperedEvidenceBytesHideTheRevision()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");
        var id = await PublishedAsync(db, TenantA, freshnessRequired: true, historicalLabel: false, (ev, true, false, false));
        Assert.IsNotNull(await Reader(db, Fresh).GetAsync(id, CancellationToken.None));

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE tenant_raw_retrievals DISABLE TRIGGER tr_tenant_raw_retrievals_immutable");
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE tenant_raw_retrievals DROP CONSTRAINT ck_tenant_raw_retrievals_content_sha256_matches_bytes");
        await db.Database.ExecuteSqlRawAsync("UPDATE tenant_raw_retrievals SET raw_bytes = convert_to(repeat('A', byte_length::int), 'UTF8')");

        Assert.IsNull(await Reader(db, Fresh).GetAsync(id, CancellationToken.None));
    }

    [TestMethod]
    public async Task AReferenceVerifiedOnlyInAnotherTenantHidesTheRevision()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var own = await SeedAsync(db, TenantA, "r1", "alpha");
        var foreign = await SeedAsync(db, TenantB, "r2", "beta");
        var control = await PublishedAsync(db, TenantA, freshnessRequired: true, historicalLabel: false, (own, true, false, false));
        // The schema refuses this binding; it is forced here to prove the serve-time check is tenant-scoped on its own.
        var crossed = await PublishedAsync(db, TenantA, freshnessRequired: true, historicalLabel: false, (foreign, true, false, false));

        Assert.IsNotNull(await Reader(db, Fresh).GetAsync(control, CancellationToken.None));
        Assert.IsNull(await Reader(db, Fresh).GetAsync(crossed, CancellationToken.None));
    }

    [TestMethod]
    public async Task AgedEvidenceUnderAHistoricalPolicyIsServedOnlyWithTheHistoricalLabel()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");
        var labelled = await PublishedAsync(db, TenantA, freshnessRequired: false, historicalLabel: true, (ev, false, true, true));
        var unlabelled = await PublishedAsync(db, TenantA, freshnessRequired: false, historicalLabel: false, (ev, false, true, true));
        var notPermitted = await PublishedAsync(db, TenantA, freshnessRequired: false, historicalLabel: true, (ev, false, false, false));

        var served = await Reader(db, Aged).GetAsync(labelled, CancellationToken.None);
        Assert.IsNotNull(served);
        Assert.AreEqual("historical", served.FreshnessLabel);
        // Stored currency says Current; the aged evidence makes it NonCurrent, which needs the historical label.
        Assert.IsNull(await Reader(db, Aged).GetAsync(unlabelled, CancellationToken.None));
        // Without the historical claim policy the aged evidence is not eligible at all.
        Assert.IsNull(await Reader(db, Aged).GetAsync(notPermitted, CancellationToken.None));
        Assert.AreEqual("current", (await Reader(db, Fresh).GetAsync(unlabelled, CancellationToken.None))?.FreshnessLabel);
    }

    [TestMethod]
    public async Task AStoredCurrentFactWithoutBoundEvidenceIsNeverServedAsCurrent()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");
        // #517: freshness not required, stored evidence_currency = Current, nothing bound.
        var bareUnlabelled = await PublishedAsync(db, TenantA, freshnessRequired: false, historicalLabel: false);
        var bareLabelled = await PublishedAsync(db, TenantA, freshnessRequired: false, historicalLabel: true);
        var bound = await PublishedAsync(db, TenantA, freshnessRequired: false, historicalLabel: false, (ev, false, false, false));

        // Positive control: the same shape with bound current evidence is served as current.
        Assert.AreEqual("current", (await Reader(db, Fresh).GetAsync(bound, CancellationToken.None))?.FreshnessLabel);
        Assert.IsNull(await Reader(db, Fresh).GetAsync(bareUnlabelled, CancellationToken.None));
        var historical = await Reader(db, Fresh).GetAsync(bareLabelled, CancellationToken.None);
        Assert.IsNotNull(historical);
        Assert.AreEqual("historical", historical.FreshnessLabel);
    }

    private static async Task<Guid> PublishedAsync(
        VeritasAtlasDbContext db, Guid tenant, bool freshnessRequired, bool historicalLabel,
        params (string Ref, bool FreshnessRequired, bool HistoricalAllowed, bool HistoricalContext)[] evidence)
    {
        // Rows are written directly (triggers bypassed) so each test controls exactly the bound evidence of a PUBLISHED
        // revision whose stored, publisher-supplied currency fact claims Current.
        var id = Guid.NewGuid();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        db.TenantPublicationRevisions.Add(new TenantPublicationRevision
        {
            TenantId = tenant, Id = id, AuthorId = "synthetic-author", ContentDigest = new string('a', 64),
            ApprovedDigest = new string('a', 64), PolicyPermitsPublicDisplay = true, State = nameof(LifecycleState.Published),
            Version = 3, Restricted = false, Superseded = false, FreshnessRequired = freshnessRequired, EvidenceCurrency = "Current",
            HistoricalLabelPresent = historicalLabel, PublicCitationsJson = null
        });
        foreach (var e in evidence)
        {
            db.TenantPublicationRevisionEvidence.Add(new TenantPublicationRevisionEvidence
            {
                TenantId = tenant, RevisionId = id, EvidenceRef = e.Ref, FreshnessRequired = e.FreshnessRequired,
                HistoricalEvidenceAllowed = e.HistoricalAllowed, HistoricalTimeContextPreserved = e.HistoricalContext,
                AddedBySubject = "synthetic-author", CreatedAtUtc = At
            });
        }

        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = origin");
        db.ChangeTracker.Clear();
        return id;
    }

    internal static async Task<string> SeedAsync(VeritasAtlasDbContext db, Guid tenant, string key, string word)
    {
        var doc = $"<Legislation SchemaVersion=\"1\"><P1 id=\"s1\">Section {word}.</P1></Legislation>";
        var sourceId = (await new EfTenantSourceRegistry(db, TimeProvider.System)
            .CreateAsync(tenant, "https://example.test/" + key, "synthetic-seeder", CancellationToken.None))!.Id;
        var recorded = await new EfTenantRawRetrievalLedger(db, TimeProvider.System).RecordAsync(
            tenant, new RawRetrievalInput(sourceId, key, Uri, At, Encoding.UTF8.GetBytes(doc)),
            "synthetic-seeder", CancellationToken.None);
        Assert.AreEqual(RawRetrievalRecordOutcome.Recorded, recorded.Outcome);
        var retrieval = recorded.Record!.Id;
        var run = (await new EfEvidenceParseService(db, TimeProvider.System)
            .ParseAsync(tenant, retrieval, "synthetic-seeder", CancellationToken.None)).Run!.Id;
        var attested = await new EfTenantRetrievalAttestationLedger(db, TimeProvider.System).RecordAsync(
            tenant,
            new RetrievalAttestationInput(
                retrieval, "k-" + key, "synthetic-retriever", "synthetic-publisher", PublisherBindingMechanism.SourceRegistry,
                "registry-entry-1", SourceAuthenticationResult.Authenticated, "gb-uk", AttestedSourceType.Statute, At.AddMinutes(5)),
            "synthetic-seeder", CancellationToken.None);
        Assert.AreEqual(RetrievalAttestationRecordOutcome.Recorded, attested.Outcome);
        var verified = await new EfEvidenceVerificationService(db, new EchoVerifier(), new FixedTime(At.AddHours(2)))
            .VerifyAsync(tenant, run, new EvidenceClassificationExpectation("gb-uk", "statute"), "synthetic-verifier", CancellationToken.None);
        Assert.AreEqual(EvidenceVerificationOutcome.Verified, verified.Outcome);
        return verified.Verification!.ParentEvidenceRef;
    }

    private static string? Database()
    {
        var connectionString = Environment.GetEnvironmentVariable("VERITAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Inconclusive("VERITAS_TEST_POSTGRES is not set.");
            return null;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Database += "_pubreval";
        return builder.ConnectionString;
    }

    private static DbContextOptions<VeritasAtlasDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(connectionString).Options;

    private static async Task ResetAsync(string connectionString)
    {
        await using var db = new VeritasAtlasDbContext(Options(connectionString));
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }
}

/// <summary>
/// Test double for suites that pin the stored-facts gate (slices 2/6/7) rather than evidence: it reproduces the pre-#511
/// outcome (a freshness-required revision whose stored fact is Current behaves as if its bound evidence were current; every
/// other revision behaves as if it had none). Evidence revalidation itself is covered by <see cref="PublicationEvidenceRevalidationTests"/>.
/// </summary>
internal sealed class StoredFactsEvidenceRevalidator(VeritasAtlasDbContext db) : IPublicationEvidenceRevalidator
{
    public async Task<PublicationEvidenceStanding> RevalidateAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        var current = await db.TenantPublicationRevisions.AsNoTracking().AnyAsync(
            x => x.TenantId == tenantId && x.Id == revisionId && x.FreshnessRequired && x.EvidenceCurrency == "Current",
            cancellationToken);
        return current ? PublicationEvidenceStanding.Current : PublicationEvidenceStanding.NoEvidence;
    }
}

/// <summary>Test double for suites that pin lifecycle mechanics rather than evidence: every revision's bound evidence is current. Evidence gating of Approve/Publish is covered by <see cref="PublicationTransitionEvidenceTests"/>.</summary>
internal sealed class AlwaysCurrentEvidenceRevalidator : IPublicationEvidenceRevalidator
{
    public Task<PublicationEvidenceStanding> RevalidateAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken) =>
        Task.FromResult(PublicationEvidenceStanding.Current);
}
