using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Api.Infrastructure;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-03 slice 1 (#477): optional scheduled refresh (off by default) and the admin refresh-now
/// endpoint. SYNTHETIC data only; the fetcher is a recording double, no test reaches a network.
/// Database-backed tests need <c>VERITAS_TEST_POSTGRES</c> (own <c>*_refresh</c> database).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ScheduledRefreshTests
{
    private const string SigningSecret = "scheduled-refresh-test-only-key-not-for-production-01";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid S1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid S2 = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid S3 = Guid.Parse("00000000-0000-0000-0000-000000000003");

    private static RefreshDueInput In(Guid s, DateTime? last, long? max = null, Guid? tenant = null) =>
        new(tenant ?? TenantA, s, last, max);

    // ---- pure selector (fake clock = explicit instant) ----

    [TestMethod]
    public void NeverRetrievedIsDueFirstThenOldestAndTheAgeBoundaryIsExact()
    {
        var day = 86400L;
        var due = ScheduledRefreshSelector.SelectDue(
            [In(S1, Now.AddSeconds(-day)), In(S2, null), In(S3, Now.AddSeconds(-day - 10))], Now, day, 10);
        CollectionAssert.AreEqual(new[] { S2, S3, S1 }, due.Select(d => d.SourceId).ToArray());

        // One second younger than the maximum age is not due; positive control above shows exactly-at-age is.
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue([In(S1, Now.AddSeconds(-day + 1))], Now, day, 10).Count);
    }

    [TestMethod]
    public void AFailingSourceYieldsToAnUnattemptedOneUnderASmallBatch()
    {
        var day = 86400L;
        // S1 sorts first and was never retrieved but failed 2h ago; S2 was never attempted at all.
        var failing = new RefreshDueInput(TenantA, S1, null, null, null, Now.AddHours(-2));
        var fresh = In(S2, null);
        Assert.AreEqual(S2, ScheduledRefreshSelector.SelectDue([failing, fresh], Now, day, 1).Single().SourceId);
        Assert.AreEqual(S2, ScheduledRefreshSelector.SelectDue([fresh, failing], Now, day, 1).Single().SourceId);
        // Positive control: once both were attempted, the least recently attempted goes first.
        var older = new RefreshDueInput(TenantA, S3, null, null, null, Now.AddHours(-5));
        Assert.AreEqual(S3, ScheduledRefreshSelector.SelectDue([failing, older], Now, day, 1).Single().SourceId);
    }

    [TestMethod]
    public async Task TheRunnerOrdersByFailureRecencySoAFailingNeverRetrievedSourceDoesNotStarveOthers()
    {
        var failing = Cand(TenantA, S1, null) with { LastFailureAtUtc = Now.AddHours(-2), ConsecutiveFailures = 1, LastFailureHttpStatus = 503 };
        var untouched = Cand(TenantA, S2, null);
        var fetcher = new RecordingFetcher();
        await Runner(new FakeStore(failing, untouched), fetcher)
            .RunOnceAsync(new ScheduledRefreshOptions(true, 3600, 1, 86400), default);
        Assert.AreEqual(S2, fetcher.Calls.Single().Request.SourceEntryId);
    }

    [TestMethod]
    public void ThePolicyAgeOverridesTheDefaultAndSelectionIsOrderIndependent()
    {
        var fresh = Now.AddSeconds(-7200);
        Assert.AreEqual(1, ScheduledRefreshSelector.SelectDue([In(S1, fresh, max: 3600)], Now, 86400, 5).Count);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue([In(S1, fresh, max: 86400)], Now, 3600 * 24, 5).Count);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue([In(S1, fresh)], Now, 86400, 5).Count);

        var inputs = new[] { In(S3, null), In(S1, null), In(S2, null, tenant: TenantB), In(Guid.Parse("00000000-0000-0000-0000-000000000009"), null) };
        var a = ScheduledRefreshSelector.SelectDue(inputs, Now, 86400, 10).Select(d => (d.TenantId, d.SourceId)).ToArray();
        var b = ScheduledRefreshSelector.SelectDue(inputs.Reverse(), Now, 86400, 10).Select(d => (d.TenantId, d.SourceId)).ToArray();
        CollectionAssert.AreEqual(a, b);
        Assert.AreEqual(4, a.Length);
    }

    [TestMethod]
    public void TheBatchBoundAndFailClosedInputsAreRespected()
    {
        var many = Enumerable.Range(1, 20).Select(i => In(Guid.Parse($"00000000-0000-0000-0000-{i:D12}"), null)).ToArray();
        Assert.AreEqual(3, ScheduledRefreshSelector.SelectDue(many, Now, 86400, 3).Count);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue(many, Now, 86400, 0).Count);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue(many, Now, 0, 3).Count);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue(many, DateTime.SpecifyKind(Now, DateTimeKind.Unspecified), 86400, 3).Count);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue(null, Now, 86400, 3).Count);
        // A last retrieval of unknown zone cannot be compared: never due.
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue(
            [In(S1, DateTime.SpecifyKind(Now.AddDays(-30), DateTimeKind.Unspecified))], Now, 86400, 3).Count);
    }

    [TestMethod]
    public void ARetryDeadlineBlocksEvenANeverRetrievedSourceUntilItPasses()
    {
        var future = Now.AddSeconds(300);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue(
            [new RefreshDueInput(TenantA, S1, null, null, future)], Now, 86400, 5).Count);
        Assert.AreEqual(0, ScheduledRefreshSelector.SelectDue(
            [new RefreshDueInput(TenantA, S1, Now.AddDays(-9), null, DateTime.SpecifyKind(Now.AddDays(-1), DateTimeKind.Unspecified))],
            Now, 86400, 5).Count, "an unknown-zone deadline fails closed");
        // Positive controls: at the deadline and with no deadline the same source is due.
        Assert.AreEqual(1, ScheduledRefreshSelector.SelectDue(
            [new RefreshDueInput(TenantA, S1, null, null, Now)], Now, 86400, 5).Count);
        Assert.AreEqual(1, ScheduledRefreshSelector.SelectDue(
            [new RefreshDueInput(TenantA, S1, null, null)], Now, 86400, 5).Count);
    }

    [TestMethod]
    public void TheLedgerBackoffFloorFollowsTheExistingRetryPolicy()
    {
        var failed = Now.AddMinutes(-1);
        Assert.AreEqual(failed.AddSeconds(2), ScheduledRefreshBackoff.NotBeforeUtc(failed, 1, 503, null));
        Assert.AreEqual(failed.AddSeconds(4), ScheduledRefreshBackoff.NotBeforeUtc(failed, 2, null, "network"));
        // Not retryable (404) and exhausted attempts still wait the maximum admitted delay, never zero.
        Assert.AreEqual(failed.Add(SourceFetchRetrySchedule.MaxAdmittedDelay), ScheduledRefreshBackoff.NotBeforeUtc(failed, 1, 404, null));
        Assert.AreEqual(failed.Add(SourceFetchRetrySchedule.MaxAdmittedDelay), ScheduledRefreshBackoff.NotBeforeUtc(failed, 3, 503, null));
        Assert.AreEqual(failed.Add(SourceFetchRetrySchedule.MaxAdmittedDelay), ScheduledRefreshBackoff.NotBeforeUtc(failed, 1, null, "policy_denied"));
        Assert.AreEqual(DateTimeKind.Utc, ScheduledRefreshBackoff.NotBeforeUtc(failed, 1, 503, null).Kind);
    }

    // ---- options and registration: off by default ----

    private static IConfiguration Config(params (string, string)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Item1, v => (string?)v.Item2)).Build();

    [TestMethod]
    public void TheSchedulerIsDisabledByDefaultAndByAnyUnparseableSetting()
    {
        Assert.IsFalse(new ScheduledRefreshOptions().Enabled);
        Assert.IsFalse(ScheduledRefresh.ReadOptions(Config()).Enabled);
        Assert.IsFalse(ScheduledRefresh.ReadOptions(Config(("ScheduledRefresh:Enabled", "yes please"))).Enabled);
        Assert.IsFalse(ScheduledRefresh.ReadOptions(Config(("ScheduledRefresh:Enabled", "false"))).Enabled);
        Assert.IsTrue(ScheduledRefresh.ReadOptions(Config(("ScheduledRefresh:Enabled", "true"))).Enabled);
    }

    [TestMethod]
    public void IntervalBatchAndAgeAreBoundedWhateverTheConfiguration()
    {
        var wild = ScheduledRefresh.ReadOptions(Config(
            ("ScheduledRefresh:Enabled", "true"), ("ScheduledRefresh:IntervalSeconds", "1"),
            ("ScheduledRefresh:BatchSize", "100000"), ("ScheduledRefresh:DefaultMaxAgeSeconds", "1")));
        Assert.AreEqual(ScheduledRefreshOptions.MinIntervalSeconds, wild.IntervalSeconds);
        Assert.AreEqual(ScheduledRefreshOptions.MaxBatchSize, wild.BatchSize);
        Assert.AreEqual(ScheduledRefreshOptions.MinDefaultMaxAgeSeconds, wild.DefaultMaxAgeSeconds);
        var huge = ScheduledRefresh.ReadOptions(Config(
            ("ScheduledRefresh:IntervalSeconds", "999999999"), ("ScheduledRefresh:BatchSize", "-4")));
        Assert.AreEqual(ScheduledRefreshOptions.MaxIntervalSeconds, huge.IntervalSeconds);
        Assert.AreEqual(1, huge.BatchSize);
    }

    [TestMethod]
    public void TheHostedServiceIsRegisteredOnlyWhenEnabled()
    {
        static bool Has(IConfiguration c)
        {
            var services = new ServiceCollection();
            services.AddScheduledRefresh(c);
            return services.Any(d => d.ServiceType == typeof(IHostedService)
                && d.ImplementationType == typeof(ScheduledRefreshHostedService));
        }

        Assert.IsFalse(Has(Config()));
        Assert.IsFalse(Has(Config(("ScheduledRefresh:Enabled", "false"))));
        Assert.IsTrue(Has(Config(("ScheduledRefresh:Enabled", "true"))), "positive control");
    }

    [TestMethod]
    public void TheApplicationHostsNoSchedulerByDefaultYetKeepsThePreServeFreshnessGate()
    {
        using var factory = new ApiFactory();
        using var scope = factory.Services.CreateScope();
        Assert.IsFalse(factory.Services.GetServices<IHostedService>().Any(h => h is ScheduledRefreshHostedService));
        Assert.IsNotNull(scope.ServiceProvider.GetRequiredService<IEvidenceFreshnessService>());

        // The gate is the pure evaluator at the request instant: a stale item stays ineligible with the
        // scheduler disabled, and the same item is eligible when it is within the policy age (control).
        var policy = new SourceFreshnessPolicy(
            "public-record-source-policy", "1", "registry:public-records", true, 86400, "source-version-id", true,
            "adapter:public-records");
        var evidence = new SourceFreshnessEvidence("2026-10-01T00:00:00Z", true, false, false);
        var stale = SourceFreshnessEvaluator.Evaluate(policy, policy, evidence, "2026-12-01T00:00:00Z");
        Assert.AreEqual(FreshnessState.Stale, stale.State);
        Assert.IsFalse(stale.Eligible);
        var current = SourceFreshnessEvaluator.Evaluate(policy, policy, evidence, "2026-10-01T01:00:00Z");
        Assert.AreEqual(FreshnessState.Current, current.State);
        Assert.IsTrue(current.Eligible);
    }

    // ---- runner ----

    private sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private sealed class FakeStore(params RefreshCandidate[] candidates) : IRefreshCandidateStore
    {
        public int ListCalls;
        public Task<IReadOnlyList<RefreshCandidate>> ListWithPolicyAsync(int limit, CancellationToken ct)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<RefreshCandidate>>(candidates.Where(c => c.PolicyVersion is not null).Take(limit).ToList());
        }

        public Task<RefreshCandidate?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken ct) =>
            Task.FromResult(candidates.FirstOrDefault(c => c.TenantId == tenantId && c.SourceId == sourceId));
    }

    private sealed record Call(Guid Tenant, RawSourceFetchRequest Request, string Actor);

    private sealed class RecordingFetcher(Func<RawSourceFetchRequest, RawSourceFetchResult>? reply = null) : IRawSourceFetcher
    {
        public readonly List<Call> Calls = [];
        public Task<RawSourceFetchResult> FetchAsync(Guid tenantId, RawSourceFetchRequest request, string actor, CancellationToken ct)
        {
            lock (Calls) Calls.Add(new Call(tenantId, request, actor));
            return Task.FromResult(reply?.Invoke(request)
                ?? new RawSourceFetchResult(RawSourceFetchStatus.Stored, null, Guid.NewGuid(), new string('b', 64), null));
        }
    }

    private static RefreshCandidate Cand(Guid tenant, Guid source, DateTime? last, bool policy = true) =>
        new(tenant, source, $"https://records.example.dz/{source:N}", last,
            last is null ? null : $"https://records.example.dz/final/{source:N}",
            policy ? "2026-10.1" : null, policy ? "dz" : null, policy ? "court_record" : null);

    private static SourceRefreshRunner Runner(IRefreshCandidateStore store, IRawSourceFetcher fetcher) =>
        new(store, fetcher, new FailClosedSourceFreshnessPolicyResolver(), new FixedTime(Now));

    [TestMethod]
    public async Task ADisabledRunDoesNothingAndEnabledRunRespectsTheBatchBound()
    {
        var store = new FakeStore(Enumerable.Range(1, 8).Select(i =>
            Cand(TenantA, Guid.Parse($"00000000-0000-0000-0000-{i:D12}"), null)).ToArray());
        var fetcher = new RecordingFetcher();
        var runner = Runner(store, fetcher);

        var off = await runner.RunOnceAsync(new ScheduledRefreshOptions(Enabled: false), CancellationToken.None);
        Assert.AreEqual(new ScheduledRefreshSummary(0, 0, 0, 0), off);
        Assert.AreEqual(0, store.ListCalls, "a disabled run must not even read the registry");
        Assert.AreEqual(0, fetcher.Calls.Count);

        var on = await runner.RunOnceAsync(new ScheduledRefreshOptions(Enabled: true, BatchSize: 3), CancellationToken.None);
        Assert.AreEqual(3, on.Attempted);
        Assert.AreEqual(3, fetcher.Calls.Count);
        Assert.IsTrue(fetcher.Calls.All(c => c.Actor == SourceRefreshRunner.ScheduledActor));
        Assert.AreEqual(3, fetcher.Calls.Select(c => c.Request.AttemptKey).Distinct().Count());
    }

    [TestMethod]
    public async Task OnlyDueSourcesAreFetchedThroughTheRetrievalPathWithRegistryInputs()
    {
        var dueSource = Cand(TenantA, S1, Now.AddDays(-2));
        var freshSource = Cand(TenantA, S2, Now.AddHours(-1));
        var noPolicy = Cand(TenantB, S3, null, policy: false);
        var fetcher = new RecordingFetcher();
        var summary = await Runner(new FakeStore(dueSource, freshSource, noPolicy), fetcher)
            .RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);

        Assert.AreEqual(2, summary.Scanned, "a source without a fetch policy is never scanned");
        Assert.AreEqual(1, summary.Due);
        var call = fetcher.Calls.Single();
        Assert.AreEqual(TenantA, call.Tenant);
        Assert.AreEqual(S1, call.Request.SourceEntryId);
        Assert.IsNotNull(dueSource.LastFinalUri);
        Assert.AreNotEqual(dueSource.CanonicalKey, dueSource.LastFinalUri, "control: the stored final URI differs from the registered locator");
        Assert.AreEqual(dueSource.CanonicalKey, call.Request.RequestedUri, "refresh re-resolves redirects from the registered locator");
        Assert.AreEqual(new FetchExpectation("2026-10.1", "dz", "court_record"), call.Request.Expectation);
        Assert.AreEqual(TenantRawRetrievalLimits.MaxRawBytes, call.Request.Limits.MaxResponseBytes);
    }

    [TestMethod]
    public async Task ANonUrlCanonicalKeyIsNeverHandedToTheFetcherByEitherPath()
    {
        var good = Cand(TenantA, S1, null);
        foreach (var key in new[] { "gazette.example/register", "ftp://records.example.dz/x", "https://user:pw@records.example.dz/x", " https://records.example.dz/x", "urn:isbn:123" })
        {
            var bad = good with { SourceId = S2, CanonicalKey = key };
            Assert.IsNull(bad.RefreshLocator, key);
            var fetcher = new RecordingFetcher();
            var runner = Runner(new FakeStore(good, bad), fetcher);
            var summary = await runner.RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);
            Assert.AreEqual(1, summary.Attempted, key);
            Assert.AreEqual(S1, fetcher.Calls.Single().Request.SourceEntryId, key);

            var now = await runner.RefreshNowAsync(TenantA, S2, "k", "admin", CancellationToken.None);
            Assert.AreEqual(SourceRefreshOutcome.NoRefreshLocator, now.Outcome, key);
            Assert.AreEqual(1, fetcher.Calls.Count, "refresh-now must not fetch a non-URL key either");
        }
        Assert.AreEqual(good.CanonicalKey, good.RefreshLocator);
    }

    [TestMethod]
    public async Task AFailingSourceIsCountedAndDoesNotStopTheBatch()
    {
        var fetcher = new RecordingFetcher(r => r.SourceEntryId == S1
            ? throw new InvalidOperationException("synthetic")
            : new RawSourceFetchResult(RawSourceFetchStatus.Duplicate, null, null, null, null));
        var summary = await Runner(new FakeStore(Cand(TenantA, S1, null), Cand(TenantA, S2, null)), fetcher)
            .RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);
        Assert.AreEqual(1, summary.Failed);
        Assert.AreEqual(1, summary.Attempted);
        Assert.AreEqual(2, fetcher.Calls.Count);
    }

    [TestMethod]
    public async Task AnUnchangedDuplicateRefreshCountsAsRefreshedSoTheSourceIsNotRefetchedEveryTick()
    {
        // Last raw retrieval is 2 days old (due), but a successful attempt 1 hour ago (unchanged bytes) refreshed it.
        var refreshed = Cand(TenantA, S1, Now.AddDays(-2)) with { LastSuccessAtUtc = Now.AddHours(-1) };
        var fetcher = new RecordingFetcher();
        var summary = await Runner(new FakeStore(refreshed), fetcher)
            .RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);
        Assert.AreEqual(0, summary.Due);
        Assert.AreEqual(0, fetcher.Calls.Count);

        // Positive control: without the successful attempt the same source is due.
        var control = new RecordingFetcher();
        await Runner(new FakeStore(Cand(TenantA, S1, Now.AddDays(-2))), control)
            .RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);
        Assert.AreEqual(1, control.Calls.Count);
    }

    [TestMethod]
    public async Task ARetryLaterDeadlineIsHonouredAcrossTicksAndClearedOnSuccess()
    {
        var clock = new MutableTime(Now);
        var deadlines = new RefreshRetryDeadlines();
        var retry = true;
        var fetcher = new RecordingFetcher(_ => retry
            ? new RawSourceFetchResult(RawSourceFetchStatus.RetryLater, "http_503", null, null, new DateTimeOffset(Now.AddSeconds(300), TimeSpan.Zero))
            : new RawSourceFetchResult(RawSourceFetchStatus.Stored, null, Guid.NewGuid(), new string('b', 64), null));
        var runner = new SourceRefreshRunner(
            new FakeStore(Cand(TenantA, S1, null)), fetcher, new FailClosedSourceFreshnessPolicyResolver(), clock, deadlines);
        var options = new ScheduledRefreshOptions(Enabled: true, IntervalSeconds: 60);

        await runner.RunOnceAsync(options, CancellationToken.None);
        Assert.AreEqual(1, fetcher.Calls.Count);
        clock.Utc = Now.AddSeconds(60);
        await runner.RunOnceAsync(options, CancellationToken.None);
        clock.Utc = Now.AddSeconds(299);
        await runner.RunOnceAsync(options, CancellationToken.None);
        Assert.AreEqual(1, fetcher.Calls.Count, "no re-fetch before the publisher's Retry-After deadline");

        retry = false;
        clock.Utc = Now.AddSeconds(300);
        await runner.RunOnceAsync(options, CancellationToken.None);
        Assert.AreEqual(2, fetcher.Calls.Count, "positive control: due again at the deadline");
        Assert.IsNull(deadlines.Get(TenantA, S1), "a success clears the deadline");
    }

    [TestMethod]
    public async Task ARecentFailureFromTheLedgerBacksOffAndAnOldOneDoesNot()
    {
        var failedRecently = Cand(TenantA, S1, null) with
        {
            LastFailureAtUtc = Now.AddSeconds(-10), ConsecutiveFailures = 3, LastFailureHttpStatus = 503,
        };
        var fetcher = new RecordingFetcher();
        var summary = await Runner(new FakeStore(failedRecently), fetcher)
            .RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);
        Assert.AreEqual(0, summary.Due, "exhausted attempts wait the maximum admitted delay");

        // Positive control: the same failure long ago no longer blocks.
        var f = new RecordingFetcher();
        await Runner(new FakeStore(failedRecently with { LastFailureAtUtc = Now.AddHours(-1) }), f)
            .RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);
        Assert.AreEqual(1, f.Calls.Count);

        // A failure older than the last success is not a backoff (control: the source is due only by age).
        var healed = Cand(TenantA, S1, Now.AddDays(-2)) with { LastFailureAtUtc = Now.AddSeconds(-10), LastSuccessAtUtc = Now.AddDays(-2).AddSeconds(5) };
        var g = new RecordingFetcher();
        await Runner(new FakeStore(healed with { LastFailureAtUtc = Now.AddDays(-3) }), g)
            .RunOnceAsync(new ScheduledRefreshOptions(Enabled: true), CancellationToken.None);
        Assert.AreEqual(1, g.Calls.Count);
    }

    private sealed class MutableTime(DateTime utc) : TimeProvider
    {
        public DateTime Utc { get; set; } = utc;
        public override DateTimeOffset GetUtcNow() => new(Utc, TimeSpan.Zero);
    }

    // ---- endpoint ----

    private static string Sign(string? name, string[] roles, Guid? tenant)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")) };
        if (name is not null) claims.Add(new Claim(ClaimTypes.Name, name));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        if (tenant is { } t) claims.Add(new Claim(TenantClaim.Type, t.ToString("D")));
        var now = DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: RuntimeSecurity.DefaultJwtIssuer, audience: RuntimeSecurity.DefaultJwtAudience, claims: claims,
            notBefore: now.AddMinutes(-1), expires: now.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningSecret)), SecurityAlgorithms.HmacSha256)));
    }

    private static async Task<HttpResponseMessage> Post(HttpClient client, Guid source, string? bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenant-sources/{source}/refresh");
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await client.SendAsync(request);
    }

    [TestMethod]
    public async Task OnlyATenantAdminMayRefreshNowAndEveryOtherCallerIsRefusedBeforeTheFetcher()
    {
        var fetcher = new RecordingFetcher();
        using var factory = new ApiFactory(store: new FakeStore(Cand(TenantA, S1, null)), fetcher: fetcher);
        using var client = factory.CreateClient();
        var tokens = factory.Services.GetRequiredService<JwtTokenService>();

        foreach (var role in new[] { "operator", "analyst", "reviewer", "publisher" })
        {
            using var response = await Post(client, S1, tokens.CreateToken("synthetic-" + role, role, TenantA).Token);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, role);
        }
        using (var anonymous = await Post(client, S1, null))
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using (var noTenant = await Post(client, S1, Sign("synthetic-admin", ["admin"], null)))
            Assert.AreEqual(HttpStatusCode.Forbidden, noTenant.StatusCode);
        using (var twoRoles = await Post(client, S1, Sign("synthetic-two", ["admin", "operator"], TenantA)))
            Assert.AreEqual(HttpStatusCode.Forbidden, twoRoles.StatusCode);
        Assert.AreEqual(0, fetcher.Calls.Count, "nothing was fetched for a refused caller");

        // Positive control: the admin of the owning tenant reaches the fetcher with registry-derived inputs.
        using var ok = await Post(client, S1, Sign("synthetic-admin", ["admin"], TenantA));
        Assert.AreEqual(HttpStatusCode.Created, ok.StatusCode, await ok.Content.ReadAsStringAsync());
        var text = await ok.Content.ReadAsStringAsync();
        StringAssert.DoesNotMatch(text, new System.Text.RegularExpressions.Regex("ev1:"));
        Assert.AreEqual(1, fetcher.Calls.Count);
        Assert.AreEqual(TenantA, fetcher.Calls[0].Tenant);
        Assert.AreEqual("synthetic-admin", fetcher.Calls[0].Actor);
    }

    [TestMethod]
    public async Task AnotherTenantsAdminAnUnknownSourceAndAMissingPolicyAreRefusedDistinctly()
    {
        var fetcher = new RecordingFetcher();
        using var factory = new ApiFactory(
            store: new FakeStore(Cand(TenantA, S1, null), Cand(TenantA, S2, null, policy: false)), fetcher: fetcher);
        using var client = factory.CreateClient();
        var adminB = Sign("synthetic-admin-b", ["admin"], TenantB);
        var adminA = Sign("synthetic-admin-a", ["admin"], TenantA);

        using (var foreign = await Post(client, S1, adminB))
            Assert.AreEqual(HttpStatusCode.NotFound, foreign.StatusCode);
        using (var unknown = await Post(client, Guid.NewGuid(), adminA))
            Assert.AreEqual(HttpStatusCode.NotFound, unknown.StatusCode);
        using (var noPolicy = await Post(client, S2, adminA))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, noPolicy.StatusCode);
            StringAssert.Contains(await noPolicy.Content.ReadAsStringAsync(), "fetch_policy_required");
        }
        Assert.AreEqual(0, fetcher.Calls.Count);
    }

    // ---- real PostgreSQL candidate store ----

    private static string? Database()
    {
        var connectionString = Environment.GetEnvironmentVariable("VERITAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Inconclusive("VERITAS_TEST_POSTGRES is not set.");
            return null;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Database += "_refresh";
        return builder.ConnectionString;
    }

    [TestMethod]
    public async Task TheCandidateStoreIsTenantScopedOrderedAndSkipsSourcesWithoutPolicy()
    {
        var cs = Database();
        if (cs is null) return;
        var options = new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(cs).Options;
        await using (var reset = new VeritasAtlasDbContext(options))
        {
            await reset.Database.EnsureDeletedAsync();
            await reset.Database.MigrateAsync();
        }

        var tenantAuditSubject = "synthetic-admin";
        await using (var db = new VeritasAtlasDbContext(options))
        {
            var sources = new EfTenantSourceRegistry(db, TimeProvider.System);
            var policies = new EfTenantSourceFetchPolicyRegistry(db, TimeProvider.System);
            var never = await sources.CreateAsync(TenantA, "https://records.example.dz/never", tenantAuditSubject, default);
            var old = await sources.CreateAsync(TenantA, "https://records.example.dz/old", tenantAuditSubject, default);
            var bare = await sources.CreateAsync(TenantA, "https://records.example.dz/bare", tenantAuditSubject, default);
            var other = await sources.CreateAsync(TenantB, "https://records.example.org/other", tenantAuditSubject, default);
            foreach (var (tenant, id) in new[] { (TenantA, never!.Id), (TenantA, old!.Id), (TenantB, other!.Id) })
            {
                var proposal = await policies.ProposeAsync(tenant, id, new SourceFetchPolicy(
                    "2026-10.1", "dz", "court_record", ["records.example.dz"], ["https"], [443], 1), true, tenantAuditSubject, default);
                Assert.AreEqual(SourceFetchPolicyProposalOutcome.Created, proposal.Outcome);
            }
            var ledger = new EfTenantRawRetrievalLedger(db, TimeProvider.System);
            var bytes = "synthetic"u8.ToArray();
            var recorded = await ledger.RecordAsync(TenantA, new RawRetrievalInput(
                old.Id, "k1", "https://records.example.dz/old/final", Now.AddDays(-3), bytes), tenantAuditSubject, default);
            Assert.AreEqual(RawRetrievalRecordOutcome.Recorded, recorded.Outcome);
            _ = bare;
            var attempts = new EfTenantFetchAttemptLedger(db, TimeProvider.System);
            Assert.AreEqual(FetchAttemptRecordOutcome.Recorded, (await attempts.RecordAsync(TenantA, new FetchAttemptInput(
                old.Id, "ok1", "https://records.example.dz/old", Now.AddHours(-2), FetchAttemptOutcome.Succeeded, null, null,
                recorded.Record!.Id), tenantAuditSubject, default)).Outcome);
            foreach (var (key, at) in new[] { ("f1", Now.AddMinutes(-30)), ("f2", Now.AddMinutes(-20)) })
                Assert.AreEqual(FetchAttemptRecordOutcome.Recorded, (await attempts.RecordAsync(TenantA, new FetchAttemptInput(
                    old.Id, key, "https://records.example.dz/old", at, FetchAttemptOutcome.Failed, FetchFailureClass.HttpStatus, 503,
                    null), tenantAuditSubject, default)).Outcome);
        }

        await using var read = new VeritasAtlasDbContext(options);
        var store = new EfRefreshCandidateStore(read);
        var list = await store.ListWithPolicyAsync(10, default);
        Assert.AreEqual(3, list.Count, "the source without a policy is skipped");
        Assert.AreEqual("https://records.example.dz/never", list[0].CanonicalKey, "never-retrieved first");
        Assert.IsNull(list[0].LastRetrievedAtUtc);
        var oldRow = list.Single(c => c.CanonicalKey.EndsWith("/old"));
        Assert.AreEqual("https://records.example.dz/old/final", oldRow.LastFinalUri);
        Assert.AreEqual(Now.AddDays(-3), oldRow.LastRetrievedAtUtc);
        Assert.AreEqual("2026-10.1", oldRow.PolicyVersion);
        Assert.AreEqual(Now.AddHours(-2), oldRow.LastSuccessAtUtc, "successful attempts advance recency");
        Assert.AreEqual(Now.AddMinutes(-20), oldRow.LastFailureAtUtc);
        Assert.AreEqual(2, oldRow.ConsecutiveFailures, "only failures after the last success count");
        Assert.AreEqual(503, oldRow.LastFailureHttpStatus);
        Assert.AreEqual("http_status", oldRow.LastFailureClass);
        Assert.IsNull(list[0].LastSuccessAtUtc);
        Assert.AreEqual(0, list[0].ConsecutiveFailures);
        Assert.AreEqual(1, (await store.ListWithPolicyAsync(1, default)).Count, "the limit is honoured");

        // Rotation: failing never-retrieved sources must not monopolise a bounded scan window.
        var failing = new List<Guid>();
        await using (var db = new VeritasAtlasDbContext(options))
        {
            var sources = new EfTenantSourceRegistry(db, TimeProvider.System);
            var policies = new EfTenantSourceFetchPolicyRegistry(db, TimeProvider.System);
            var attempts = new EfTenantFetchAttemptLedger(db, TimeProvider.System);
            for (var i = 0; i < 3; i++)
            {
                var f = await sources.CreateAsync(TenantB, $"https://records.example.org/failing{i}", tenantAuditSubject, default);
                await policies.ProposeAsync(TenantB, f!.Id, new SourceFetchPolicy(
                    "2026-10.1", "dz", "court_record", ["records.example.org"], ["https"], [443], 1), true, tenantAuditSubject, default);
                await attempts.RecordAsync(TenantB, new FetchAttemptInput(
                    f.Id, $"fx{i}", "https://records.example.org/x", Now.AddMinutes(-10 - i), FetchAttemptOutcome.Failed,
                    FetchFailureClass.HttpStatus, 503, null), tenantAuditSubject, default);
                failing.Add(f.Id);
            }
            var upper = await sources.CreateAsync(TenantB, "HTTPS://records.example.org/Upper", tenantAuditSubject, default);
            await policies.ProposeAsync(TenantB, upper!.Id, new SourceFetchPolicy(
                "2026-10.1", "dz", "court_record", ["records.example.org"], ["https"], [443], 1), true, tenantAuditSubject, default);
            var plain = await sources.CreateAsync(TenantB, "gazette.example/register", tenantAuditSubject, default);
            await policies.ProposeAsync(TenantB, plain!.Id, new SourceFetchPolicy(
                "2026-10.1", "dz", "court_record", ["gazette.example"], ["https"], [443], 1), true, tenantAuditSubject, default);
        }
        await using var read2 = new VeritasAtlasDbContext(options);
        var window = await new EfRefreshCandidateStore(read2).ListWithPolicyAsync(5, default);
        Assert.IsFalse(window.Any(c => c.CanonicalKey == "gazette.example/register"), "non-URL keys are excluded before the limit");
        var wide = await new EfRefreshCandidateStore(read2).ListWithPolicyAsync(50, default);
        var up = wide.SingleOrDefault(c => c.CanonicalKey == "HTTPS://records.example.org/Upper");
        Assert.IsNotNull(up, "an upper-case scheme is eligible exactly as SourceRefreshLocator accepts it (path case preserved)");
        Assert.AreEqual("HTTPS://records.example.org/Upper", up.RefreshLocator);
        Assert.AreEqual(5, window.Count);
        Assert.AreEqual("https://records.example.dz/never", window[0].CanonicalKey, "never-attempted source first");
        Assert.IsFalse(window.Take(1).Any(c => failing.Contains(c.SourceId)));
        var tight = await new EfRefreshCandidateStore(read2).ListWithPolicyAsync(2, default);
        Assert.IsFalse(tight.Any(c => failing.Contains(c.SourceId)),
            "recently failed never-retrieved sources rank behind sources that were never attempted or are older");

        Assert.IsNotNull(await store.GetAsync(TenantA, oldRow.SourceId, default));
        Assert.IsNull(await store.GetAsync(TenantB, oldRow.SourceId, default), "another tenant's source is a missing one");
    }

    [TestMethod]
    public async Task InvalidLocatorKeysCannotMonopolizeTheCandidateWindow()
    {
        var cs = Database();
        if (cs is null) return;
        var options = new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(cs).Options;
        await using (var reset = new VeritasAtlasDbContext(options))
        {
            await reset.Database.EnsureDeletedAsync();
            await reset.Database.MigrateAsync();
        }

        Guid validId;
        await using (var db = new VeritasAtlasDbContext(options))
        {
            var sources = new EfTenantSourceRegistry(db, TimeProvider.System);
            var policies = new EfTenantSourceFetchPolicyRegistry(db, TimeProvider.System);
            // Smaller tenant id and never attempted: the invalid keys sort ahead of the valid one.
            for (var i = 0; i < 3; i++)
            {
                var bad = await sources.CreateAsync(TenantA, $"https://user:pw@records.example.org/{i}", "synthetic-admin", default);
                Assert.IsNotNull(bad, "the registry accepts the key, so the store must cope with it");
                await policies.ProposeAsync(TenantA, bad.Id, new SourceFetchPolicy(
                    "2026-10.1", "dz", "court_record", ["records.example.org"], ["https"], [443], 1), true, "synthetic-admin", default);
            }
            var good = await sources.CreateAsync(TenantB, "https://records.example.org/good", "synthetic-admin", default);
            validId = good!.Id;
            await policies.ProposeAsync(TenantB, validId, new SourceFetchPolicy(
                "2026-10.1", "dz", "court_record", ["records.example.org"], ["https"], [443], 1), true, "synthetic-admin", default);
        }

        await using var read = new VeritasAtlasDbContext(options);
        var list = await new EfRefreshCandidateStore(read).ListWithPolicyAsync(2, default);
        Assert.AreEqual(validId, list.Single().SourceId, "the valid source behind the invalid keys is reached");
        Assert.IsTrue(list.All(c => c.RefreshLocator is not null));
    }

    private sealed class ApiFactory(IRefreshCandidateStore? store = null, IRawSourceFetcher? fetcher = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0007");
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=2");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IAccessTokenRevocationStore>(new InMemoryAccessTokenRevocationStore());
                if (store is not null) services.AddSingleton(store);
                if (fetcher is not null) services.AddSingleton(fetcher);
            });
        }
    }
}
