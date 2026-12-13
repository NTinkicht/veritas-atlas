using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-01 search consistency (#537): a saved search stores only criteria, so running it means replaying
/// the stored definition through the normal evidence search. Over the real API and real PostgreSQL
/// (<c>VERITAS_TEST_POSTGRES</c>, own <c>*_svreplay</c> database), every stored criterion read back from
/// <c>GET /api/v1/tenant-saved-searches</c> must yield exactly the hits of the direct search with the
/// criteria originally submitted. Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SavedSearchReplayEquivalenceTests
{
    // Same key as TenantInvestigationEvidenceItemTests.Sign, whose tokens these tests reuse.
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string SavedPath = "/api/v1/tenant-saved-searches";
    private const string SearchPath = "/api/v1/tenant-evidence/search";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");

    private sealed record Saved(
        Guid Id, string Name, string Query, Guid? SourceEntryId, string? Jurisdiction, string? SourceType,
        string? Freshness, string? ParserName, string? ParserVersion, string? SubjectTerm, int Version);

    private sealed record SavedList(List<Saved> Items);

    [TestMethod]
    public async Task EveryStoredCriterionReplaysToExactlyTheDirectSearchHitsOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            await EvidenceSearchTests.SeedAsync(db, TenantA, "r1", "alpha", verify: true);
            await EvidenceSearchTests.SeedAsync(db, TenantA, "r2", "beta", verify: true);
            await EvidenceSearchTests.SeedAsync(db, TenantA, "r3", "gamma", verify: true);
            await EvidenceSearchTests.SeedAsync(db, TenantA, "r4", "alpha", verify: false);
            await EvidenceSearchTests.SeedAsync(db, TenantB, "r5", "alpha", verify: true);
        }

        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var alice = TenantInvestigationEvidenceItemTests.Sign("synthetic-alice", ["analyst"], [TenantA.ToString("D")]);

        // Positive control: the unfiltered search sees exactly the three verified tenant-A records.
        var all = await DirectAsync(client, alice, new() { ["q"] = "section" });
        Assert.AreEqual(3, all.Count, "only tenant A's verified evidence is searchable");
        // The "alpha" record anchors the narrowing criteria, so each expected count below is known.
        var (alphaRef, alphaHit) = (await DirectAsync(client, alice, new() { ["q"] = "section", ["subject"] = "alpha" })).Single();
        Assert.IsTrue(all.ContainsKey(alphaRef));
        var source = alphaHit.GetProperty("sourceEntryId").GetGuid();
        var freshness = FreshnessName(alphaHit.GetProperty("freshness"));
        var parser = alphaHit.GetProperty("parserName").GetString()!;
        var parserVersion = alphaHit.GetProperty("parserVersion").GetString()!;

        // One saved search per criterion, plus one combining all of them; each narrows to a known, non-empty set.
        var cases = new (string Name, object Body, Dictionary<string, string?> Direct, int Expected)[]
        {
            ("query only", new { name = "query only", query = "section" },
                new() { ["q"] = "section" }, 3),
            ("by source", new { name = "by source", query = "section", sourceEntryId = source },
                new() { ["q"] = "section", ["source"] = source.ToString("D") }, 1),
            ("by jurisdiction and type", new { name = "by jurisdiction and type", query = "section", jurisdiction = "GB-UK", sourceType = "Statute" },
                new() { ["q"] = "section", ["jurisdiction"] = "GB-UK", ["type"] = "Statute" }, 3),
            ("by freshness", new { name = "by freshness", query = "section", freshness },
                new() { ["q"] = "section", ["freshness"] = freshness }, all.Values.Count(h => FreshnessName(h.GetProperty("freshness")) == freshness)),
            ("by parser", new { name = "by parser", query = "section", parserName = parser, parserVersion },
                new() { ["q"] = "section", ["parser"] = parser, ["parser_version"] = parserVersion }, 3),
            ("by subject", new { name = "by subject", query = "section", subjectTerm = "alpha" },
                new() { ["q"] = "section", ["subject"] = "alpha" }, 1),
            ("everything", new
                {
                    name = "everything", query = "section", sourceEntryId = source, jurisdiction = "GB-UK", sourceType = "Statute",
                    freshness, parserName = parser, parserVersion, subjectTerm = "alpha"
                },
                new()
                {
                    ["q"] = "section", ["source"] = source.ToString("D"), ["jurisdiction"] = "GB-UK", ["type"] = "Statute",
                    ["freshness"] = freshness, ["parser"] = parser, ["parser_version"] = parserVersion, ["subject"] = "alpha"
                },
                1),
            ("no match", new { name = "no match", query = "section", subjectTerm = "nonexistent" },
                new() { ["q"] = "section", ["subject"] = "nonexistent" }, 0),
        };

        foreach (var c in cases)
        {
            using var created = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Post, SavedPath, alice, c.Body);
            Assert.AreEqual(HttpStatusCode.Created, created.StatusCode, c.Name);
        }

        using var listed = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, SavedPath, alice);
        Assert.AreEqual(HttpStatusCode.OK, listed.StatusCode);
        var stored = (await listed.Content.ReadFromJsonAsync<SavedList>())!.Items.ToDictionary(s => s.Name);
        Assert.AreEqual(cases.Length, stored.Count);

        foreach (var c in cases)
        {
            var direct = await DirectAsync(client, alice, c.Direct);
            var replay = Replay(stored[c.Name]);

            // The stored definition round-trips every submitted criterion and adds none: several criteria do not
            // narrow this fixture, so hit equality alone would not prove they survive storage.
            var present = replay.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value);
            CollectionAssert.AreEquivalent(c.Direct.Keys.ToList(), present.Keys.ToList(), $"{c.Name}: stored criteria");
            foreach (var (key, value) in c.Direct)
            {
                var comparison = key == "freshness" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                Assert.IsTrue(string.Equals(value, present[key], comparison), $"{c.Name}: {key} '{present[key]}' != '{value}'");
            }

            var replayed = await DirectAsync(client, alice, replay);
            Assert.AreEqual(c.Expected, direct.Count, $"{c.Name}: the direct search returns the expected set");
            CollectionAssert.AreEquivalent(direct.Keys.ToList(), replayed.Keys.ToList(), $"{c.Name}: replay equals direct search");
        }

        Assert.AreEqual(alphaRef, (await DirectAsync(client, alice, Replay(stored["everything"]))).Keys.Single());

        // Tenant B's identically worded evidence never appears in tenant A's results, and replaying the same
        // definition as tenant B yields only tenant B's own record. Evidence refs are content-derived and can
        // coincide across tenants, so isolation is asserted on the tenant-owned source entry ids.
        var aliceB = TenantInvestigationEvidenceItemTests.Sign("synthetic-alice", ["analyst"], [TenantB.ToString("D")]);
        var foreign = await DirectAsync(client, aliceB, Replay(stored["by subject"]));
        Assert.AreEqual(1, foreign.Count);
        var tenantASources = all.Values.Select(h => h.GetProperty("sourceEntryId").GetGuid()).ToHashSet();
        Assert.AreEqual(3, tenantASources.Count);
        Assert.IsFalse(tenantASources.Contains(foreign.Values.Single().GetProperty("sourceEntryId").GetGuid()));
    }

    /// <summary>Maps a stored definition onto the evidence-search query exactly as a replay must.</summary>
    private static Dictionary<string, string?> Replay(Saved s) => new()
    {
        ["q"] = s.Query,
        ["source"] = s.SourceEntryId?.ToString("D"),
        ["jurisdiction"] = s.Jurisdiction,
        ["type"] = s.SourceType,
        ["freshness"] = s.Freshness,
        ["parser"] = s.ParserName,
        ["parser_version"] = s.ParserVersion,
        ["subject"] = s.SubjectTerm,
    };

    private static string FreshnessName(JsonElement value) => value.ValueKind == JsonValueKind.Number
        ? ((FreshnessState)value.GetInt32()).ToString()
        : value.GetString()!;

    /// <summary>Runs every page of one search and returns the hits keyed by evidence reference.</summary>
    private static async Task<Dictionary<string, JsonElement>> DirectAsync(
        HttpClient client, string bearer, Dictionary<string, string?> query)
    {
        var hits = new Dictionary<string, JsonElement>();
        string? cursor = null;
        do
        {
            var parts = query.Where(p => p.Value is not null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}").ToList();
            parts.Add("limit=2");
            if (cursor is not null) parts.Add("cursor=" + Uri.EscapeDataString(cursor));
            using var response = await TenantInvestigationEvidenceItemTests.Send(
                client, HttpMethod.Get, SearchPath + "?" + string.Join('&', parts), bearer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            foreach (var hit in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                Assert.IsTrue(hits.TryAdd(hit.GetProperty("evidenceRef").GetString()!, hit.Clone()), "no hit is returned twice");
            }

            cursor = doc.RootElement.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        return hits;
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
        builder.Database += "_svreplay";
        return builder.ConnectionString;
    }

    private sealed class ApiFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0537");
            builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
            builder.ConfigureTestServices(services =>
                services.AddSingleton<IAccessTokenRevocationStore>(new InMemoryAccessTokenRevocationStore()));
        }
    }
}
