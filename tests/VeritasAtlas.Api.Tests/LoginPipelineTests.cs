using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-02 (#470): drive <c>POST /api/v1/auth/login</c> over HTTP through the real Program.cs
/// pipeline in Production, so the rate limiter wiring, the per-account lockout, the bootstrap
/// credential check and the dev-fixture refusal are proven end to end and not only as units.
/// Synthetic credentials only; no database.
/// </summary>
[TestClass]
public sealed class LoginPipelineTests
{
    private const string SigningSecret = "login-pipeline-test-only-key-not-for-production-0123456789";
    private const string BootstrapUser = "synthetic-bootstrap-operator";
    private const string BootstrapPassword = "synthetic-bootstrap-password-not-real-0001";

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string user, string password) =>
        await client.PostAsJsonAsync("/api/v1/auth/login", new { username = user, password });

    private static async Task<string> CodeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString()!;
    }

    [TestMethod]
    public async Task BootstrapLoginIssuesATokenTheMeEndpointAccepts()
    {
        await using var app = new ApiFactory();
        using var client = app.CreateClient();

        using var login = await LoginAsync(client, BootstrapUser, BootstrapPassword);

        Assert.AreEqual(HttpStatusCode.OK, login.StatusCode);
        using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.AreEqual("Bearer", body.RootElement.GetProperty("tokenType").GetString());
        Assert.AreEqual("admin", body.RootElement.GetProperty("role").GetString());
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        me.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", body.RootElement.GetProperty("accessToken").GetString());
        using var meResponse = await client.SendAsync(me);
        Assert.AreEqual(HttpStatusCode.OK, meResponse.StatusCode);
    }

    [TestMethod]
    [DataRow(BootstrapUser, "wrong-password-value")]
    [DataRow("unknown-user", "whatever-password-value")]
    public async Task WrongOrUnknownCredentialsGetTheSameGeneric401WithoutAToken(string user, string password)
    {
        await using var app = new ApiFactory();
        using var client = app.CreateClient();

        using var response = await LoginAsync(client, user, password);

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.AreEqual("invalid_credentials", await CodeAsync(response));
        Assert.IsFalse(text.Contains("accessToken", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(text.Contains(BootstrapPassword, StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("operator1", "password123")]
    [DataRow("reviewer1", "password123")]
    [DataRow("publisher1", "password123")]
    [DataRow("admin1", "password123")]
    public async Task DevelopmentFixtureAccountsAreRefusedOverHttpInProduction(string user, string password)
    {
        await using var app = new ApiFactory();
        using var client = app.CreateClient();

        using var response = await LoginAsync(client, user, password);

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.AreEqual("invalid_credentials", await CodeAsync(response));
    }

    [TestMethod]
    public async Task AccountLockoutAnswers429EvenForTheCorrectPassword()
    {
        await using var app = new ApiFactory();
        using var client = app.CreateClient();
        for (var i = 0; i < LoginAttemptGuard.MaxFailures; i++)
        {
            using var failed = await LoginAsync(client, BootstrapUser, "wrong-password-value");
            Assert.AreEqual(HttpStatusCode.Unauthorized, failed.StatusCode, $"failure {i + 1}");
        }

        // MaxFailures + this request equals the limiter permit, so the lockout answers, not the limiter.
        using var locked = await LoginAsync(client, BootstrapUser, BootstrapPassword);

        Assert.AreEqual((HttpStatusCode)429, locked.StatusCode);
        Assert.AreEqual("login_temporarily_locked", await CodeAsync(locked));
    }

    [TestMethod]
    public async Task PerClientRateLimiterRejectsTheRequestAfterThePermitIsSpent()
    {
        await using var app = new ApiFactory();
        using var client = app.CreateClient();
        // Different unknown usernames so the per-account lockout can never be the cause.
        for (var i = 0; i < LoginRateLimiting.PermitLimit; i++)
        {
            using var allowed = await LoginAsync(client, $"probe-user-{i}", "some-password-value");
            Assert.AreEqual(HttpStatusCode.Unauthorized, allowed.StatusCode, $"request {i + 1}");
        }

        using var limited = await LoginAsync(client, "probe-user-last", "some-password-value");

        Assert.AreEqual((HttpStatusCode)429, limited.StatusCode);
        Assert.AreNotEqual("login_temporarily_locked", await TryCodeAsync(limited),
            "the limiter, not the account lockout, must answer");
    }

    private static async Task<string?> TryCodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (text.Length == 0) return null;
        try
        {
            using var json = JsonDocument.Parse(text);
            return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed class ApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", BootstrapUser);
            builder.UseSetting("Auth:Bootstrap:Password", BootstrapPassword);
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused");
            builder.ConfigureTestServices(services =>
                services.AddSingleton<IAccessTokenRevocationStore, InMemoryAccessTokenRevocationStore>());
        }
    }
}
