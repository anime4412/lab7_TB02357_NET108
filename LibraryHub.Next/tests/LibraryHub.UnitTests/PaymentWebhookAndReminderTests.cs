using LibraryHub.Application;
using LibraryHub.Domain;
using LibraryHub.Infrastructure;
using LibraryHub.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LibraryHub.UnitTests;

public sealed class PaymentWebhookAndReminderTests
{
    [Fact]
    public async Task SePay_webhook_matches_fine_code_without_hyphens_and_is_idempotent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = Db(nameof(SePay_webhook_matches_fine_code_without_hyphens_and_is_idempotent));
        var (reader, fine) = await SeedFineAsync(db, "FN-20261128-ABCD1234", 50_000m, ct);
        var clock = new TestClock(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));
        var notifications = new RecordingNotifications();
        var emailSender = new RecordingEmailSender();
        var reminders = CreateReminderService(db, emailSender, clock);
        var service = new VietQrWebhookService(db, notifications, reminders, clock, NullLogger<VietQrWebhookService>.Instance);

        var first = await service.ProcessTransferAsync(new NormalizedBankTransfer(
            "SePay",
            "sepay:1001",
            "FT261128999",
            "0987654321",
            50_000m,
            "NGUYEN VAN AN THANHTOAN FN20261128ABCD1234",
            true,
            "127.0.0.1"), ct);

        Assert.Equal(WebhookMatchStatus.MatchedPaid, first.Status);
        Assert.Equal(fine.Id, first.FineId);
        Assert.Equal(50_000m, first.AppliedAmount);
        Assert.Equal(0m, first.RemainingAmount);

        var storedFine = await db.Fines.SingleAsync(x => x.Id == fine.Id, ct);
        Assert.Equal(FineStatus.Paid, storedFine.Status);
        Assert.Equal(50_000m, storedFine.PaidAmount);
        Assert.Equal("FT261128999", storedFine.TransactionCode);
        Assert.Contains(await db.AuditLogs.ToListAsync(ct), x => x.Action == "Fine.AutoReconcile" && x.EntityId == fine.Code);
        Assert.Contains(notifications.Items, x => x.AccountId == reader.UserAccountId && x.Type == NotificationType.FinePaid);
        Assert.Single(emailSender.SentMessages);
        Assert.Contains(fine.Code, emailSender.SentMessages[0].Subject);

        var replay = await service.ProcessTransferAsync(new NormalizedBankTransfer(
            "SePay",
            "sepay:1001",
            "FT261128999",
            "0987654321",
            50_000m,
            "NGUYEN VAN AN THANHTOAN FN20261128ABCD1234",
            true,
            "127.0.0.1"), ct);

        Assert.Equal(WebhookMatchStatus.IgnoredDuplicate, replay.Status);
        Assert.Equal(1, await db.PaymentWebhookLogs.CountAsync(ct));
    }

    [Fact]
    public async Task SePay_webhook_ignores_outgoing_transfer_and_records_partial_payment()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = Db(nameof(SePay_webhook_ignores_outgoing_transfer_and_records_partial_payment));
        var (_, fine) = await SeedFineAsync(db, "FN-20261128-PART0001", 80_000m, ct);
        var clock = new TestClock(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var service = new VietQrWebhookService(
            db,
            new RecordingNotifications(),
            CreateReminderService(db, new RecordingEmailSender(), clock),
            clock,
            NullLogger<VietQrWebhookService>.Instance);

        var outgoing = await service.ProcessTransferAsync(new NormalizedBankTransfer(
            "SePay",
            "sepay:2001",
            "FT-OUT",
            "0987654321",
            80_000m,
            "THANHTOAN FN-20261128-PART0001",
            false,
            null), ct);
        Assert.Equal(WebhookMatchStatus.IgnoredOutgoing, outgoing.Status);
        Assert.Equal(FineStatus.Unpaid, (await db.Fines.SingleAsync(x => x.Id == fine.Id, ct)).Status);

        var partial = await service.ProcessTransferAsync(new NormalizedBankTransfer(
            "SePay",
            "sepay:2002",
            "FT-PART1",
            "0987654321",
            30_000m,
            "THANHTOAN FN-20261128-PART0001",
            true,
            null), ct);
        Assert.Equal(WebhookMatchStatus.MatchedPartial, partial.Status);
        Assert.Equal(30_000m, partial.AppliedAmount);
        Assert.Equal(50_000m, partial.RemainingAmount);
        var reloaded = await db.Fines.SingleAsync(x => x.Id == fine.Id, ct);
        Assert.Equal(FineStatus.PartiallyPaid, reloaded.Status);
        Assert.Equal(30_000m, reloaded.PaidAmount);
    }

    [Fact]
    public async Task Casso_transfer_handles_unmatched_and_already_settled_fines()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = Db(nameof(Casso_transfer_handles_unmatched_and_already_settled_fines));
        var (_, fine) = await SeedFineAsync(db, "FN-20261128-CASS0001", 25_000m, ct);
        fine.Status = FineStatus.Paid;
        fine.PaidAmount = 25_000m;
        await db.SaveChangesAsync(ct);

        var clock = new TestClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var service = new VietQrWebhookService(
            db,
            new RecordingNotifications(),
            CreateReminderService(db, new RecordingEmailSender(), clock),
            clock,
            NullLogger<VietQrWebhookService>.Instance);

        var unmatched = await service.ProcessTransferAsync(new NormalizedBankTransfer(
            "Casso",
            "casso:3001",
            "TID-3001",
            null,
            25_000m,
            "CHUYEN KHOAN UNG HO",
            true,
            null), ct);
        Assert.Equal(WebhookMatchStatus.Unmatched, unmatched.Status);

        var settled = await service.ProcessTransferAsync(new NormalizedBankTransfer(
            "Casso",
            "casso:3002",
            "TID-3002",
            null,
            25_000m,
            "THANHTOAN FN-20261128-CASS0001",
            true,
            null), ct);
        Assert.Equal(WebhookMatchStatus.AlreadySettled, settled.Status);
        Assert.Equal(fine.Code, settled.FineCode);
    }

    [Fact]
    public async Task Borrow_reminder_sweep_sends_due_soon_and_overdue_once_per_window()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = Db(nameof(Borrow_reminder_sweep_sends_due_soon_and_overdue_once_per_window));
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestClock(now);
        var reader = new Reader
        {
            UserAccountId = Guid.NewGuid(),
            ReaderCode = "DG900",
            FullName = "Trần Minh Anh",
            Email = "minh.anh@example.test",
            RegisteredOn = new(2026, 1, 1),
            ExpiresOn = new(2027, 1, 1)
        };
        var book = new Book
        {
            Isbn = "9780000009001",
            Title = "Designing Data-Intensive Applications",
            Language = "en",
            TotalQuantity = 5,
            AvailableQuantity = 3,
            Price = 300_000m,
            Status = BookStatus.Available
        };
        var dueSoonSlip = new BorrowSlip
        {
            Code = "BR-20261128-SOON01",
            Reader = reader,
            ReaderId = reader.Id,
            TotalBooks = 1,
            RequestedAt = now.AddDays(-13),
            BorrowedAt = now.AddDays(-13),
            DueAt = now.AddHours(20),
            Status = BorrowStatus.Borrowing,
            CreatedByAccountId = reader.UserAccountId,
            IdempotencyKey = "rem-soon-1",
            Details = [new BorrowDetail { Book = book, Quantity = 1, BorrowPrice = 300_000m, DueAt = now.AddHours(20) }]
        };
        var overdueSlip = new BorrowSlip
        {
            Code = "BR-20261128-OVER01",
            Reader = reader,
            ReaderId = reader.Id,
            TotalBooks = 1,
            RequestedAt = now.AddDays(-18),
            BorrowedAt = now.AddDays(-18),
            DueAt = now.AddDays(-2),
            Status = BorrowStatus.Overdue,
            CreatedByAccountId = reader.UserAccountId,
            IdempotencyKey = "rem-over-1",
            Details = [new BorrowDetail { Book = book, Quantity = 1, BorrowPrice = 300_000m, DueAt = now.AddDays(-2) }]
        };

        db.AddRange(new SystemSettings
        {
            EnableAutoEmailReminders = true,
            DueSoonReminderHours = 48,
            OverdueReminderIntervalDays = 3,
            LateFeePerDay = 5_000m
        }, reader, book, dueSoonSlip, overdueSlip);
        await db.SaveChangesAsync(ct);

        var emailSender = new RecordingEmailSender();
        var service = CreateReminderService(db, emailSender, clock);

        var first = await service.RunSweepAsync(ct);
        Assert.Equal(1, first.DueSoonSent);
        Assert.Equal(1, first.OverdueSent);
        Assert.Equal(2, emailSender.SentMessages.Count);

        var second = await service.RunSweepAsync(ct);
        Assert.Equal(0, second.DueSoonSent);
        Assert.Equal(0, second.OverdueSent);
        Assert.Equal(2, second.SkippedDisabledOrDuplicate);
        Assert.Equal(2, emailSender.SentMessages.Count);

        // Advance 3 days -> overdueSlip enters its second 3-day bucket AND dueSoonSlip becomes overdue
        clock.Advance(TimeSpan.FromDays(3));
        var third = await service.RunSweepAsync(ct);
        Assert.Equal(0, third.DueSoonSent);
        Assert.Equal(2, third.OverdueSent);
        Assert.Equal(4, emailSender.SentMessages.Count);
    }

    [Fact]
    public async Task Borrow_reminder_sweep_respects_disabled_setting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = Db(nameof(Borrow_reminder_sweep_respects_disabled_setting));
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        db.Add(new SystemSettings { EnableAutoEmailReminders = false });
        await db.SaveChangesAsync(ct);

        var emailSender = new RecordingEmailSender();
        var service = CreateReminderService(db, emailSender, new TestClock(now));
        var summary = await service.RunSweepAsync(ct);

        Assert.Equal(0, summary.DueSoonSent);
        Assert.Equal(0, summary.OverdueSent);
        Assert.Equal(1, summary.SkippedDisabledOrDuplicate);
        Assert.Empty(emailSender.SentMessages);
    }

    private static BorrowReminderEmailService CreateReminderService(
        LibraryDbContext db,
        RecordingEmailSender sender,
        TestClock clock)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:PublicBaseUrl"] = "http://localhost:5080",
                ["Email:Smtp:Host"] = "smtp.test",
                ["Email:Smtp:Port"] = "587",
                ["Email:Smtp:Username"] = "noreply@library.test",
                ["Email:Smtp:Password"] = "test-only-placeholder",
                ["Email:Smtp:FromAddress"] = "noreply@library.test"
            })
            .Build();
        return new BorrowReminderEmailService(db, sender, clock, config, NullLogger<BorrowReminderEmailService>.Instance);
    }

    private static async Task<(Reader Reader, Fine Fine)> SeedFineAsync(
        LibraryDbContext db,
        string fineCode,
        decimal amount,
        CancellationToken ct)
    {
        var reader = new Reader
        {
            UserAccountId = Guid.NewGuid(),
            ReaderCode = "DG888",
            FullName = "Nguyễn Văn Test",
            Email = "reader.test@example.test",
            RegisteredOn = new(2026, 1, 1),
            ExpiresOn = new(2027, 1, 1)
        };
        var book = new Book
        {
            Isbn = $"9780000{Random.Shared.Next(100000, 999999)}",
            Title = "Test Book",
            TotalQuantity = 2,
            AvailableQuantity = 2,
            Price = 100_000m,
            Status = BookStatus.Available
        };
        var slip = new BorrowSlip
        {
            Code = $"BR-{Guid.NewGuid():N}"[..16],
            Reader = reader,
            TotalBooks = 1,
            RequestedAt = DateTimeOffset.UtcNow.AddDays(-5),
            Status = BorrowStatus.Returned,
            CreatedByAccountId = reader.UserAccountId,
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
        db.AddRange(reader, book, slip);
        await db.SaveChangesAsync(ct);

        var fine = new Fine
        {
            Code = fineCode,
            BorrowSlipId = slip.Id,
            ReaderId = reader.Id,
            Type = FineType.Late,
            Amount = amount,
            PaidAmount = 0m,
            Status = FineStatus.Unpaid,
            Reason = "Test late fee"
        };
        db.Fines.Add(fine);
        await db.SaveChangesAsync(ct);
        return (reader, fine);
    }

    private static LibraryDbContext Db(string name) =>
        new(new DbContextOptionsBuilder<LibraryDbContext>().UseInMemoryDatabase(name).Options);

    private sealed class TestClock(DateTimeOffset initial) : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = initial;
        public void Advance(TimeSpan delta) => UtcNow += delta;
    }

    private sealed class RecordingNotifications : INotificationPublisher
    {
        public List<(Guid AccountId, NotificationType Type, string Title)> Items { get; } = [];
        public Task PublishAsync(Guid accountId, NotificationType type, string title, string message,
            string? link, string? correlationId, CancellationToken cancellationToken)
        {
            Items.Add((accountId, type, title));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingEmailSender : IEmailSender
    {
        public List<(string Recipient, string Subject, string Body)> SentMessages { get; } = [];
        public Task<EmailDeliveryResult> SendAsync(string recipient, string subject, string htmlBody, CancellationToken cancellationToken)
        {
            SentMessages.Add((recipient, subject, htmlBody));
            return Task.FromResult(new EmailDeliveryResult(true, true));
        }
    }
}
