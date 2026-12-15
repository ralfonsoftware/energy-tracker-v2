using EnergyTracker.Domain;
using EnergyTracker.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EnergyTracker.Api.Tests;

/// <summary>
/// A real Postgres-backed host (via Testcontainers) with the OIDC handshake swapped for
/// <see cref="TestAuthHandler"/> — no bundled local OIDC provider exists for dev/test, so
/// AC verification uses a principal with known iss/sub claims instead of a live handshake.
/// </summary>
public class EnergyTrackerApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgresTestDatabase _container = new();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();

        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<EnergyTrackerDbContext>();
        await dbContext.Database.MigrateAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        // Host first: a job still running when its database disappears faults its BackgroundService, and since .NET 11 the
        // host rethrows that from StopAsync.
        await base.DisposeAsync();
        await _container.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:Provider", "Postgres");
        builder.UseSetting("ConnectionStrings:Default", _container.GetConnectionString());

        builder.ConfigureTestServices(services =>
        {
            services
                .AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        });
    }

    // Story 11.8 (AD-27): every /api mutation needs X-Requested-With, so an authenticated client sends it
    // by default, as the SPA's shared client does. Pass sendRequestedWith: false to prove its absence.
    public HttpClient CreateAuthenticatedClient(
        string subject, string? issuer = null, string? name = null, string? email = null, bool sendRequestedWith = true)
    {
        var client = CreateClient();
        if (sendRequestedWith)
        {
            client.DefaultRequestHeaders.Add("X-Requested-With", "fetch");
        }

        client.DefaultRequestHeaders.Add(TestAuthHandler.SubjectHeader, subject);
        client.DefaultRequestHeaders.Add(TestAuthHandler.IssuerHeader, issuer ?? TestAuthHandler.DefaultIssuer);
        if (name is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.NameHeader, name);
        }
        if (email is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.EmailHeader, email);
        }

        return client;
    }

    // AD-3's query filter needs an HttpContext-bound CurrentHouseholdAccessor, absent in this raw
    // scope — IgnoreQueryFilters is required to count/read directly against the table. Shared here
    // (not duplicated per test class) since both StatusEndpointsTests and MeterReadingEndpointsTests
    // need it.
    public async Task<int> CountStatusSnapshotRowsAsync(Guid householdId)
    {
        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<EnergyTrackerDbContext>();
        return await dbContext.StatusSnapshots.IgnoreQueryFilters()
            .CountAsync(s => s.HouseholdId == householdId, TestContext.Current.CancellationToken);
    }

    public async Task<StatusSnapshot> GetLatestStatusSnapshotAsync(Guid householdId)
    {
        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<EnergyTrackerDbContext>();
        return await dbContext.StatusSnapshots.IgnoreQueryFilters()
            .Where(s => s.HouseholdId == householdId)
            .OrderByDescending(s => s.ComputedAtUtc)
            .FirstAsync(TestContext.Current.CancellationToken);
    }

    // Bulk-seeds directly via the DbContext, bypassing the smart-plug file-import pipeline (not
    // the surface under test) — used only by HouseholdExportEndpointsTests' incident-volume
    // reproducer, which needs enough rows to force HouseholdExportReader's keyset pagination
    // through many page round trips.
    public async Task SeedSmartPlugReadingsAsync(Guid householdId, int count)
    {
        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<EnergyTrackerDbContext>();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < count; i++)
        {
            dbContext.SmartPlugReadings.Add(new SmartPlugReading
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                RoomName = "Kitchen",
                PowerPointName = "Outlet",
                DeviceName = "Kettle",
                IntervalStart = now.AddMinutes(-i),
                IntervalEnd = now.AddMinutes(-i).AddMinutes(15),
                KwhValue = 0.1m,
            });
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // Seeds a BackgroundJob row straight into the table so a test can put a job in a state the
    // real in-process queue would never leave one in (an orphaned Queued/Processing row, a stale
    // heartbeat). Story 11.2.
    public async Task<Guid> SeedBackgroundJobAsync(
        Guid householdId, string jobType, BackgroundJobStatus status, DateTimeOffset createdAtUtc,
        DateTimeOffset? startedAtUtc = null, DateTimeOffset? heartbeatAtUtc = null)
    {
        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<EnergyTrackerDbContext>();
        var job = new BackgroundJob
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            JobType = jobType,
            Status = status,
            CreatedAtUtc = createdAtUtc,
            StartedAtUtc = startedAtUtc,
            HeartbeatAtUtc = heartbeatAtUtc,
        };
        dbContext.BackgroundJobs.Add(job);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return job.Id;
    }
}
