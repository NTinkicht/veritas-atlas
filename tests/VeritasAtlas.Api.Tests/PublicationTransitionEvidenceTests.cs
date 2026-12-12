using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;
using static VeritasAtlas.Api.Tests.PublicationEvidenceRevalidationTests;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-16 gap 2 (#513), over real PostgreSQL: Approve and Publish revalidate the evidence bound to the revision in the caller's
/// tenant and refuse (no state change, no transition row) when it is invalid, or, for Publish of a freshness-required revision,
/// when it is missing or not current. Every refusal is proven to be for the evidence reason: the same row then succeeds once the
/// evidence is valid again (the clock, the source revision or the bytes are restored through the same code path).
/// </summary>
[TestClass]
public sealed class PublicationTransitionEvidenceTests
{
    private static EfTenantPublicationRevisionStore Store(VeritasAtlasDbContext db, DateTime now, bool replaced = false)
    {
        var time = new FixedTime(now);
        var validator = new EfClaimEvidenceValidationService(
            db, new EfEvidenceFreshnessService(db, new FixedPolicies(Policy), new Revisions(replaced), time));
        return new EfTenantPublicationRevisionStore(db, time, new EfPublicationEvidenceRevalidator(db, validator));
    }

    private static async Task<Guid> DraftAsync(
        VeritasAtlasDbContext db, params (string Ref, bool Historical)[] evidence)
    {
        var id = (await Store(db, Fresh).CreateDraftAsync(TenantA, "author", new string('a', 64), true, default)).Id;
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        foreach (var (reference, historical) in evidence)
        {
            db.TenantPublicationRevisionEvidence.Add(new TenantPublicationRevisionEvidence
            {
                TenantId = TenantA, RevisionId = id, EvidenceRef = reference, FreshnessRequired = !historical,
                HistoricalEvidenceAllowed = historical, HistoricalTimeContextPreserved = historical,
                AddedBySubject = "author", CreatedAtUtc = At
            });
        }

        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = origin");
        db.ChangeTracker.Clear();
        return id;
    }

    private static async Task<PublicationTransitionResult> StepAsync(
        EfTenantPublicationRevisionStore store, Guid id, LifecycleAction action, long version, string op)
    {
        var (actor, role) = action switch
        {
            LifecycleAction.Submit => ("author", LifecycleRole.Analyst),
            LifecycleAction.Approve => ("reviewer", LifecycleRole.Reviewer),
            _ => ("publisher", LifecycleRole.Publisher)
        };
        return await store.TransitionAsync(TenantA, id, actor, role, action, version, op, default);
    }

    private static async Task<Guid> ApprovedAsync(VeritasAtlasDbContext db, bool freshnessRequired, params (string, bool)[] evidence)
    {
        var id = await DraftAsync(db, evidence);
        var store = Store(db, Fresh);
        Assert.AreEqual(PublicationTransitionOutcome.Applied, (await StepAsync(store, id, LifecycleAction.Submit, 0, "s")).Outcome);
        var approved = await StepAsync(store, id, LifecycleAction.Approve, 1, "a");
        Assert.AreEqual(PublicationTransitionOutcome.Applied, approved.Outcome);
        if (!freshnessRequired)
        {
            // Legal only on the Approved/Published line (facts_restrictive check): the publisher's fact that freshness is not required.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE tenant_publication_revisions SET freshness_required = false WHERE id = {0}", id);
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = origin");
        }

        return id;
    }

    private static async Task AssertUnchangedAsync(VeritasAtlasDbContext db, Guid id, string state, long version, int audit)
    {
        db.ChangeTracker.Clear();
        var row = await db.TenantPublicationRevisions.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.AreEqual(state, row.State);
        Assert.AreEqual(version, row.Version);
        Assert.AreEqual(audit, await db.TenantPublicationTransitions.CountAsync(x => x.RevisionId == id));
    }

    private static void AssertRefused(PublicationTransitionResult result, string code)
    {
        Assert.AreEqual(PublicationTransitionOutcome.Denied, result.Outcome);
        Assert.AreEqual(code, result.DenialCode);
    }

    [TestMethod]
    public async Task ApproveIsRefusedForSupersededAgedOrTamperedEvidenceAndSucceedsOnceItIsValid()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");

        foreach (var (label, now, replaced) in new[] { ("superseded", Fresh, true), ("aged", Aged, false) })
        {
            var id = await DraftAsync(db, (ev, false));
            Assert.AreEqual(PublicationTransitionOutcome.Applied,
                (await StepAsync(Store(db, now, replaced), id, LifecycleAction.Submit, 0, "s")).Outcome, label);
            AssertRefused(await StepAsync(Store(db, now, replaced), id, LifecycleAction.Approve, 1, "a1"), PublicationEvidenceDenials.EvidenceInvalid);
            await AssertUnchangedAsync(db, id, "Submitted", 1, 1);
            // Same row, same version, new operation: valid evidence is the only difference.
            var ok = await StepAsync(Store(db, Fresh), id, LifecycleAction.Approve, 1, "a2");
            Assert.AreEqual(PublicationTransitionOutcome.Applied, ok.Outcome, label);
            Assert.AreEqual(LifecycleState.Approved, ok.Revision!.State);
        }

        var tampered = await DraftAsync(db, (ev, false));
        await StepAsync(Store(db, Fresh), tampered, LifecycleAction.Submit, 0, "s");
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE tenant_raw_retrievals DISABLE TRIGGER tr_tenant_raw_retrievals_immutable");
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE tenant_raw_retrievals DROP CONSTRAINT ck_tenant_raw_retrievals_content_sha256_matches_bytes");
        await db.Database.ExecuteSqlRawAsync("UPDATE tenant_raw_retrievals SET raw_bytes = convert_to(repeat('A', byte_length::int), 'UTF8')");
        AssertRefused(await StepAsync(Store(db, Fresh), tampered, LifecycleAction.Approve, 1, "a1"), PublicationEvidenceDenials.EvidenceInvalid);
        await AssertUnchangedAsync(db, tampered, "Submitted", 1, 1);
    }

    [TestMethod]
    public async Task PublishIsRefusedWhenTheEvidenceTurnedInvalidAfterApprovalAndSucceedsOnceItIsValid()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");

        foreach (var (label, now, replaced) in new[] { ("superseded", Fresh, true), ("aged", Aged, false) })
        {
            var id = await ApprovedAsync(db, true, (ev, false));
            AssertRefused(await StepAsync(Store(db, now, replaced), id, LifecycleAction.Publish, 2, "p1"), PublicationEvidenceDenials.EvidenceInvalid);
            await AssertUnchangedAsync(db, id, "Approved", 2, 2);
            var ok = await StepAsync(Store(db, Fresh), id, LifecycleAction.Publish, 2, "p2");
            Assert.AreEqual(PublicationTransitionOutcome.Applied, ok.Outcome, label);
            Assert.AreEqual(LifecycleState.Published, ok.Revision!.State);
        }
    }

    [TestMethod]
    public async Task PublishOfAFreshnessRequiredRevisionNeedsCurrentEvidenceWhileApproveDoesNot()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var ev = await SeedAsync(db, TenantA, "r1", "alpha");

        // Approve with no bound evidence is allowed (only invalid evidence refuses it); Publish is not.
        var bare = await ApprovedAsync(db, true);
        AssertRefused(await StepAsync(Store(db, Fresh), bare, LifecycleAction.Publish, 2, "p1"), PublicationEvidenceDenials.EvidenceNotCurrent);
        await AssertUnchangedAsync(db, bare, "Approved", 2, 2);
        // The same row publishes once current evidence is bound.
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        db.TenantPublicationRevisionEvidence.Add(new TenantPublicationRevisionEvidence
        {
            TenantId = TenantA, RevisionId = bare, EvidenceRef = ev, FreshnessRequired = true,
            HistoricalEvidenceAllowed = false, HistoricalTimeContextPreserved = false, AddedBySubject = "author", CreatedAtUtc = At
        });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = origin");
        Assert.AreEqual(PublicationTransitionOutcome.Applied, (await StepAsync(Store(db, Fresh), bare, LifecycleAction.Publish, 2, "p2")).Outcome);

        // Historical (non-current) evidence under an explicit historical policy: refused when freshness is required, allowed when not.
        var required = await ApprovedAsync(db, true, (ev, true));
        AssertRefused(await StepAsync(Store(db, Aged), required, LifecycleAction.Publish, 2, "p1"), PublicationEvidenceDenials.EvidenceNotCurrent);
        var relaxed = await ApprovedAsync(db, false, (ev, true));
        Assert.AreEqual(PublicationTransitionOutcome.Applied, (await StepAsync(Store(db, Aged), relaxed, LifecycleAction.Publish, 2, "p1")).Outcome);
        var none = await ApprovedAsync(db, false);
        Assert.AreEqual(PublicationTransitionOutcome.Applied, (await StepAsync(Store(db, Fresh), none, LifecycleAction.Publish, 2, "p1")).Outcome);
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
        builder.Database += "_pubtrans";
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
