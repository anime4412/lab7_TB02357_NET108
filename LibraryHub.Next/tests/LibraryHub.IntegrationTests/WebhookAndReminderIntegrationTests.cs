using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using LibraryHub.Application;
using LibraryHub.Domain;
using LibraryHub.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace LibraryHub.IntegrationTests;

public sealed class WebhookAndReminderIntegrationTests : IAsyncLifetime
{
    private static readonly string Connection =
        Environment.GetEnvironmentVariable("LIBRARYHUB_TEST_CONNECTION")
        ?? "Server=.;Database=LibraryHubNext_IntegrationTests;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True;Encrypt=False;Connect Timeout=60";

    private const string WebhookKey = "lh_test_webhook_secret_key_2026";
    private LocalDbWebFactory factory = null!;

    public async ValueTask InitializeAsync()
    {
        await using (var migrationDb = NewDb())
            await migrationDb.Database.MigrateAsync(TestContext.Current.CancellationToken);

        factory = new LocalDbWebFactory(Connection, WebhookKey);
        _ = factory.Services;
    }

    public async ValueTask DisposeAsync() => await factory.DisposeAsync();

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SePay_webhook_validates_apikey_and_settles_fine_with_audit_and_email()
    {
        var ct = TestContext.Current.CancellationToken;
        var fineCode = $"FN-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..21].ToUpperInvariant();
        var (readerId, readerAccountId, fineId) = await SeedOpenFineAsync(fineCode, 45_000m, ct);

        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var extId = Random.Shared.NextInt64(100_000, 999_999);
        var badAuth = new HttpRequestMessage(HttpMethod.Post, "/webhooks/sepay")
        {
            Content = JsonContent.Create(new
            {
                id = extId,
                gateway = "MBBank",
                transferType = "in",
                transferAmount = 45000,
                content = $"THANHTOAN {fineCode}",
                referenceCode = $"FT{extId}"
            })
        };
        badAuth.Headers.TryAddWithoutValidation("Authorization", "Apikey wrong_key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(badAuth, ct)).StatusCode);

        var okRequest = new HttpRequestMessage(HttpMethod.Post, "/webhooks/sepay")
        {
            Content = JsonContent.Create(new
            {
                id = extId,
                gateway = "MBBank",
                transferType = "in",
                transferAmount = 45000,
                content = $"NGUYEN VAN A THANHTOAN {fineCode}",
                referenceCode = $"FT{extId}"
            })
        };
        okRequest.Headers.TryAddWithoutValidation("Authorization", $"Apikey {WebhookKey}");
        var okResponse = await anonymous.SendAsync(okRequest, ct);
        Assert.Equal(HttpStatusCode.OK, okResponse.StatusCode);

        var payload = await JsonSerializer.DeserializeAsync<JsonElement>(
            await okResponse.Content.ReadAsStreamAsync(ct),
            cancellationToken: ct);
        Assert.Equal("MatchedPaid", payload.GetProperty("status").GetString());
        Assert.Equal(fineCode, payload.GetProperty("fineCode").GetString());
        Assert.Equal(45_000m, payload.GetProperty("appliedAmount").GetDecimal());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
        var fine = await db.Fines.AsNoTracking().SingleAsync(x => x.Id == fineId, ct);
        Assert.Equal(FineStatus.Paid, fine.Status);
        Assert.Equal(45_000m, fine.PaidAmount);

        Assert.True(await db.AuditLogs.AsNoTracking()
            .AnyAsync(x => x.Action == "Fine.AutoReconcile" && x.EntityId == fineCode, ct));
        Assert.True(await db.Notifications.AsNoTracking()
            .AnyAsync(x => x.RecipientAccountId == readerAccountId && x.Type == NotificationType.FinePaid, ct));
        Assert.True(await db.EmailDispatchLogs.AsNoTracking()
            .AnyAsync(x => x.FineId == fineId && x.TemplateKind == EmailReminderKind.FineAutoPaid, ct));
        Assert.True(readerId > 0);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Casso_webhook_authenticates_secure_token_and_processes_batch()
    {
        var ct = TestContext.Current.CancellationToken;
        var fineCode = $"FN-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..21].ToUpperInvariant();
        var (_, _, fineId) = await SeedOpenFineAsync(fineCode, 30_000m, ct);

        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var cassoId = Random.Shared.NextInt64(1_000_000, 9_999_999);
        var req = new HttpRequestMessage(HttpMethod.Post, "/webhooks/casso")
        {
            Content = JsonContent.Create(new
            {
                error = 0,
                data = new object[]
                {
                    new
                    {
                        id = cassoId,
                        tid = $"CAS{cassoId}",
                        description = $"THANHTOAN {fineCode.Replace("-", "")}",
                        amount = 30000m
                    }
                }
            })
        };
        req.Headers.TryAddWithoutValidation("secure-token", WebhookKey);

        var resp = await anonymous.SendAsync(req, ct);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
        var fine = await db.Fines.AsNoTracking().SingleAsync(x => x.Id == fineId, ct);
        Assert.Equal(FineStatus.Paid, fine.Status);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Admin_settings_simulator_and_reminder_sweep_work_end_to_end()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = await LoginAsAdminAsync(ct);

        var settingsPage = await admin.GetAsync("/admin/settings", ct);
        Assert.Equal(HttpStatusCode.OK, settingsPage.StatusCode);
        var html = await settingsPage.Content.ReadAsStringAsync(ct);
        Assert.Contains("SePay", html);
        Assert.Contains("Casso", html);

        var fineCode = $"FN-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..21].ToUpperInvariant();
        var (_, _, fineId) = await SeedOpenFineAsync(fineCode, 20_000m, ct);

        var simResp = await admin.PostAsJsonAsync("/api/v1/admin/webhooks/simulate", new
        {
            provider = "SePay",
            amount = 20000,
            content = $"THANHTOAN {fineCode}",
            referenceCode = $"FT-ADMIN-{Random.Shared.Next(1000, 9999)}"
        }, ct);
        Assert.Equal(HttpStatusCode.OK, simResp.StatusCode);

        var sweepResp = await admin.PostAsync("/api/v1/admin/reminders/run", null, ct);
        Assert.Equal(HttpStatusCode.OK, sweepResp.StatusCode);

        var testMailResp = await admin.PostAsJsonAsync("/api/v1/admin/reminders/test-email", new
        {
            recipientEmail = "reader@library.com"
        }, ct);
        Assert.Equal(HttpStatusCode.OK, testMailResp.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
        var settled = await db.Fines.AsNoTracking().SingleAsync(x => x.Id == fineId, ct);
        Assert.Equal(FineStatus.Paid, settled.Status);
        Assert.True(await db.EmailDispatchLogs.AsNoTracking()
            .AnyAsync(x => x.RecipientEmail == "reader@library.com" && x.TemplateKind == EmailReminderKind.ManualTest, ct));
    }

    private async Task<(int ReaderId, Guid AccountId, int FineId)> SeedOpenFineAsync(
        string fineCode,
        decimal amount,
        CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
        var reader = await db.Readers.AsNoTracking().OrderBy(x => x.Id).FirstAsync(x => !x.IsDeleted, ct);
        var slip = new BorrowSlip
        {
            Code = $"BR-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..21].ToUpperInvariant(),
            ReaderId = reader.Id,
            TotalBooks = 1,
            RequestedAt = DateTimeOffset.UtcNow.AddDays(-5),
            BorrowedAt = DateTimeOffset.UtcNow.AddDays(-5),
            DueAt = DateTimeOffset.UtcNow.AddDays(-1),
            Status = BorrowStatus.Overdue,
            CreatedByAccountId = reader.UserAccountId,
            IdempotencyKey = $"it-slip-{Guid.NewGuid():N}"
        };
        db.BorrowSlips.Add(slip);
        await db.SaveChangesAsync(ct);

        var fine = new Fine
        {
            Code = fineCode,
            BorrowSlipId = slip.Id,
            ReaderId = reader.Id,
            Type = FineType.Late,
            Amount = amount,
            PaidAmount = 0m,
            Reason = "Integration test late fine",
            Status = FineStatus.Unpaid
        };
        db.Fines.Add(fine);
        await db.SaveChangesAsync(ct);
        return (reader.Id, reader.UserAccountId, fine.Id);
    }

    private async Task<HttpClient> LoginAsAdminAsync(CancellationToken ct)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        client.DefaultRequestHeaders.Add("X-LibraryHub-Request", "XMLHttpRequest");

        var page = await client.GetStringAsync("/login", ct);
        var match = Regex.Match(
            page,
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"",
            RegexOptions.IgnoreCase);
        Assert.True(match.Success);

        var resp = await client.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(match.Groups[1].Value),
            ["Email"] = "admin@library.com",
            ["Password"] = "Admin@123"
        }), ct);
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        return client;
    }

    private static LibraryDbContext NewDb() =>
        new(new DbContextOptionsBuilder<LibraryDbContext>()
            .UseSqlServer(Connection, sql => sql.EnableRetryOnFailure())
            .Options);

    private sealed class RecordingEmailSender : IEmailSender
    {
        public Task<EmailDeliveryResult> SendAsync(string recipient, string subject, string htmlBody, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailDeliveryResult(true, true));
    }

    private sealed class LocalDbWebFactory(string connection, string webhookKey) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Payments:VietQr:WebhookApiKey"] = webhookKey
                });
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<LibraryDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<LibraryDbContext>>();
                services.RemoveAll<LibraryDbContext>();
                services.AddDbContext<LibraryDbContext>(options =>
                    options.UseSqlServer(connection, sql => sql.EnableRetryOnFailure()));
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender, RecordingEmailSender>();
            });
        }
    }
}
