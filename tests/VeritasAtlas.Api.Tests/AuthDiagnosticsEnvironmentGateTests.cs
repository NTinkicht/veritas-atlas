using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeritasAtlas.Api.Controllers;
using VeritasAtlas.Api.Infrastructure.Auth;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-02 (#450): the auth diagnostics endpoints echo token claims and
/// issuer/audience and must exist only in Development.
/// </summary>
[TestClass]
public sealed class AuthDiagnosticsEnvironmentGateTests
{
    private const string SigningSecret = "auth-diagnostics-gate-test-only-key-not-for-production-0123456";

    [TestMethod]
    public void DevelopmentServesBothEndpointsPositiveControl()
    {
        var controller = Controller("Development");
        Assert.IsInstanceOfType<OkObjectResult>(controller.Public());
        Assert.IsInstanceOfType<OkObjectResult>(controller.Protected());
    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Staging")]
    [DataRow("")]
    public void NonDevelopmentRefusesBothEndpointsWithNotFound(string environment)
    {
        var controller = Controller(environment);
        Assert.IsInstanceOfType<NotFoundResult>(controller.Public());
        Assert.IsInstanceOfType<NotFoundResult>(controller.Protected());
    }

    [TestMethod]
    public async Task ProductionPipelineHidesPublicDiagnosticsAndRequiresAuthForProtected()
    {
        await using var factory = new ProductionFactory();
        using var client = factory.CreateClient();

        using var publicResponse = await client.GetAsync("/api/v1/auth-diagnostics/public");
        Assert.AreEqual(HttpStatusCode.NotFound, publicResponse.StatusCode);
        var body = await publicResponse.Content.ReadAsStringAsync();
        Assert.IsFalse(body.Contains("JwtIssuer", StringComparison.OrdinalIgnoreCase), "diagnostics payload leaked");
        Assert.IsFalse(body.Contains("\"public\"", StringComparison.Ordinal), "diagnostics payload leaked");

        using var protectedResponse = await client.GetAsync("/api/v1/auth-diagnostics/protected");
        Assert.AreEqual(HttpStatusCode.Unauthorized, protectedResponse.StatusCode);
    }

    private static AuthDiagnosticsController Controller(string environment) =>
        new(
            new AuthRequestContext(),
            new ConfigurationBuilder().Build(),
            new TestHostEnvironment(environment))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

    private sealed class ProductionFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0003");
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused");
        }
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public TestHostEnvironment(string name) => EnvironmentName = name;
        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "VeritasAtlas.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
