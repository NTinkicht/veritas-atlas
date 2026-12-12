using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-19 (#522): restart drills over the real <c>Program.cs</c> pipeline in
/// Production against a real PostgreSQL (<c>VERITAS_TEST_POSTGRES</c>), with
/// the durable EF revocation store (no test doubles). Proves that readiness
/// follows a database stop/start on the same API host, and that security state
/// written before an API restart is honoured by the restarted host.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ApiRestartRecoveryDrillTests
{
    private const string SigningSecret = "restart-drill-test-only-key-must-not-be-used-in-production-01";
    private const string Me = "/api/v1/auth/me";
    private const string Logout = "/api/v1/auth/logout";

    [TestMethod]
    public async Task ReadinessFollowsADatabaseStopStartWithoutRestartingTheApi()
    {
        var target = await MigratedDatabase();
        using var relay = new PostgresRelay(target.Host!, target.Port);
        var viaRelay = new NpgsqlConnectionStringBuilder(target.ConnectionString)
        {
            Host = "127.0.0.1",
            Port = relay.Port,
            Timeout = 2
        }.ConnectionString;

        using var factory = new ApiFactory(viaRelay);
        using var client = factory.CreateClient();

        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode,
            "positive control: ready while the database is reachable");

        relay.Stop();
        using (var down = await client.GetAsync("/health/ready"))
        {
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, down.StatusCode, "database stopped");
        }
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode,
            "liveness stays independent of the database outage");

        relay.Start();
        // Same host, no restart: readiness must come back once the database
        // is reachable again (bounded attempts for stale pooled connections).
        var recovered = HttpStatusCode.ServiceUnavailable;
        for (var attempt = 0; attempt < 5 && recovered != HttpStatusCode.OK; attempt++)
        {
            using var ready = await client.GetAsync("/health/ready");
            recovered = ready.StatusCode;
        }
        Assert.AreEqual(HttpStatusCode.OK, recovered, "readiness recovered after the database restarted");
    }

    [TestMethod]
    public async Task ARevokedBearerStaysRevokedAfterTheApiRestarts()
    {
        var target = await MigratedDatabase();
        string revoked;

        using (var before = new ApiFactory(target.ConnectionString))
        using (var client = before.CreateClient())
        {
            revoked = before.Services.GetRequiredService<JwtTokenService>()
                .CreateToken("synthetic-reviewer", "reviewer").Token;
            Assert.AreEqual(HttpStatusCode.OK, await Send(client, HttpMethod.Get, Me, revoked));
            Assert.AreEqual(HttpStatusCode.NoContent, await Send(client, HttpMethod.Post, Logout, revoked));
            Assert.AreEqual(HttpStatusCode.Unauthorized, await Send(client, HttpMethod.Get, Me, revoked));
        }

        // A new process-equivalent host: fresh DI container, caches and pools.
        using var after = new ApiFactory(target.ConnectionString);
        using var restarted = after.CreateClient();

        Assert.AreEqual(HttpStatusCode.OK, (await restarted.GetAsync("/health/ready")).StatusCode);
        var fresh = after.Services.GetRequiredService<JwtTokenService>()
            .CreateToken("synthetic-reviewer", "reviewer").Token;
        Assert.AreEqual(HttpStatusCode.OK, await Send(restarted, HttpMethod.Get, Me, fresh),
            "positive control: the restarted host accepts a valid bearer for the same user");
        Assert.AreEqual(HttpStatusCode.Unauthorized, await Send(restarted, HttpMethod.Get, Me, revoked),
            "a logout recorded before the restart must still be enforced after it");
        Assert.AreEqual(HttpStatusCode.Unauthorized, await Send(restarted, HttpMethod.Post, Logout, revoked));
    }

    private static async Task<NpgsqlConnectionStringBuilder> MigratedDatabase()
    {
        var connectionString = Environment.GetEnvironmentVariable("VERITAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Inconclusive("VERITAS_TEST_POSTGRES is not set.");
        }

        var options = new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(connectionString).Options;
        await using (var setup = new VeritasAtlasDbContext(options))
        {
            await setup.Database.EnsureDeletedAsync();
            await setup.Database.MigrateAsync();
        }
        NpgsqlConnection.ClearAllPools();
        return new NpgsqlConnectionStringBuilder(connectionString);
    }

    private static async Task<HttpStatusCode> Send(HttpClient client, HttpMethod method, string path, string bearer)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private sealed class ApiFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0003");
            builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        }
    }

    /// <summary>
    /// Loopback TCP relay standing in for the database host. <see cref="Stop"/>
    /// cuts every live connection and refuses new ones (a stopped database);
    /// <see cref="Start"/> serves again on the same port (the database is back).
    /// </summary>
    private sealed class PostgresRelay : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _host;
        private readonly int _port;
        private readonly CancellationTokenSource _stopping = new();
        private readonly List<TcpClient> _open = [];
        private volatile bool _up = true;

        public PostgresRelay(string host, int port)
        {
            _host = host;
            _port = port;
            _listener.Start();
            _ = AcceptLoop();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public void Stop()
        {
            _up = false;
            lock (_open)
            {
                foreach (var socket in _open)
                {
                    socket.Dispose();
                }
                _open.Clear();
            }
        }

        public void Start() => _up = true;

        public void Dispose()
        {
            Stop();
            _stopping.Cancel();
            _listener.Stop();
            NpgsqlConnection.ClearAllPools();
        }

        private async Task AcceptLoop()
        {
            while (!_stopping.IsCancellationRequested)
            {
                TcpClient inbound;
                try
                {
                    inbound = await _listener.AcceptTcpClientAsync(_stopping.Token);
                }
                catch (Exception) when (_stopping.IsCancellationRequested)
                {
                    return;
                }

                if (!_up)
                {
                    inbound.Dispose();
                    continue;
                }

                _ = Pipe(inbound);
            }
        }

        private async Task Pipe(TcpClient inbound)
        {
            var outbound = new TcpClient();
            try
            {
                await outbound.ConnectAsync(_host, _port);
                lock (_open)
                {
                    _open.Add(inbound);
                    _open.Add(outbound);
                }
                var a = inbound.GetStream().CopyToAsync(outbound.GetStream());
                var b = outbound.GetStream().CopyToAsync(inbound.GetStream());
                await Task.WhenAny(a, b);
            }
            catch (Exception)
            {
                // A cut connection is the point of the drill.
            }
            finally
            {
                inbound.Dispose();
                outbound.Dispose();
            }
        }
    }
}
