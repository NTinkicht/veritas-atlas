using System.Net.Http;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Extensions;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-06 verification (#476): the production wiring of the raw retriever. TLS certificate and
/// hostname validation must be the platform default (no callback that could accept anything), the
/// handler must not follow redirects itself, and the shipped publisher-binding verifier must never
/// say "verified" so a stored attestation alone cannot make raw bytes answerable. No database or
/// network is touched: the container is built but only singletons are resolved.
/// </summary>
[TestClass]
public sealed class RawRetrievalTrustWiringTests
{
    private static ServiceProvider Build()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=127.0.0.1;Database=unused;Username=u;Password=p",
            })
            .Build();
        return new ServiceCollection().AddVeritasAtlasInfrastructure(configuration).BuildServiceProvider();
    }

    /// <summary>The handler under an <see cref="HttpClient"/>, read through the framework's private field.</summary>
    private static SocketsHttpHandler HandlerOf(HttpClient client)
    {
        var field = typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(field, "HttpMessageInvoker._handler not found; update this probe for the new runtime");
        var handler = field.GetValue(client) as SocketsHttpHandler;
        Assert.IsNotNull(handler, "the raw retriever must sit on a SocketsHttpHandler");
        return handler;
    }

    /// <summary>The weaknesses a retriever handler must not have; empty when sound.</summary>
    private static IReadOnlyList<string> Weaknesses(SocketsHttpHandler h)
    {
        var problems = new List<string>();
        if (h.SslOptions.RemoteCertificateValidationCallback is not null)
            problems.Add("custom certificate validation callback");
        if (h.AllowAutoRedirect) problems.Add("automatic redirects");
        if (h.UseProxy) problems.Add("proxy");
        if (h.UseCookies) problems.Add("cookies");
        if (h.ConnectCallback is null) problems.Add("no connect-time address guard");
        if (h.Credentials is not null || h.PreAuthenticate) problems.Add("ambient credentials");
        return problems;
    }

    [TestMethod]
    public void TheProductionRetrieverUsesDefaultTlsValidationAndTheGuardedConnect()
    {
        using var provider = Build();
        var client = provider.GetRequiredService<RawSourceHttpClient>().Client;
        Assert.AreEqual(0, Weaknesses(HandlerOf(client)).Count, string.Join("; ", Weaknesses(HandlerOf(client))));
    }

    [TestMethod]
    public void TheProbeDetectsAWeakenedHandler()
    {
        using var weak = new SocketsHttpHandler { AllowAutoRedirect = true, UseProxy = true, UseCookies = true };
        weak.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        using var client = new HttpClient(weak);
        var problems = Weaknesses(HandlerOf(client));
        CollectionAssert.AreEquivalent(new[]
        {
            "custom certificate validation callback", "automatic redirects", "proxy", "cookies",
            "no connect-time address guard",
        }, problems.ToArray());
    }

    [TestMethod]
    public async Task TheShippedPublisherBindingVerifierNeverVerifiesEvenAFullyMatchingClaim()
    {
        using var provider = Build();
        var verifier = provider.GetRequiredService<IPublisherBindingVerifier>();
        Assert.IsInstanceOfType<FailClosedPublisherBindingVerifier>(verifier);

        var retrieved = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        var digest = new string('0', 63) + "1";
        var claim = new AttestationClaim(
            "retriever-1", "publisher-1", "source_registry", "registry-v7", "authenticated",
            digest, "https://registry.example.gov/records/42", "dz", "register", retrieved, retrieved.AddMinutes(1));
        var result = await verifier.VerifyAsync(claim, CancellationToken.None);
        Assert.IsFalse(result.Verified);

        // Positive control: the binding rule does accept the same claim once a verifier says verified,
        // so the refusal above is caused by the verifier and not by a malformed claim.
        var retrieval = new AttestedRetrieval(digest, claim.FinalUri!, retrieved);
        var expectation = new AttestationExpectation("dz", "register", retrieved.AddHours(2));
        var verifiedByRegistry = new PublisherBindingVerification(
            "publisher-1", "source_registry", "registry-v7", claim.FinalUri, digest, true);
        Assert.IsTrue(RetrievalAttestationBinding.Evaluate(claim, retrieval, expectation, verifiedByRegistry).Bound);
        Assert.IsFalse(RetrievalAttestationBinding.Evaluate(claim, retrieval, expectation, result).Bound);
    }
}
