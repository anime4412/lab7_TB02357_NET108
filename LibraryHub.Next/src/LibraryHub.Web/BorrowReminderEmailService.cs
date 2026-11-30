using System.Globalization;
using System.Net;
using System.Text;
using LibraryHub.Application;
using LibraryHub.Domain;
using LibraryHub.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LibraryHub.Web;

public sealed record ReminderSweepSummary(
    int DueSoonSent,
    int OverdueSent,
    int SkippedDisabledOrDuplicate,
    int Failed,
    bool SmtpConfigured);

public sealed class BorrowReminderEmailService(
    LibraryDbContext db,
    IEmailSender emailSender,
    IClock clock,
    IConfiguration config,
    ILogger<BorrowReminderEmailService> logger)
{
    public static bool IsSmtpConfigured(IConfiguration config)
    {
        var o = config.GetSection(SmtpOptions.Section).Get<SmtpOptions>() ?? new SmtpOptions();
        var from = string.IsNullOrWhiteSpace(o.FromAddress) ? o.Username : o.FromAddress;
        return !string.IsNullOrWhiteSpace(o.Host)
            && o.Port is > 0 and <= 65535
            && !string.IsNullOrWhiteSpace(o.Username)
            && !string.IsNullOrWhiteSpace(o.Password)
            && !string.IsNullOrWhiteSpace(from);
    }

    public async Task<ReminderSweepSummary> RunSweepAsync(CancellationToken ct = default)
    {
        var smtpConfigured = IsSmtpConfigured(config);
        var settings = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? new SystemSettings();
        if (!settings.EnableAutoEmailReminders)
            return new ReminderSweepSummary(0, 0, 1, 0, smtpConfigured);

        var now = clock.UtcNow;
        var dueSoonCutoff = now.AddHours(Math.Clamp(settings.DueSoonReminderHours, 1, 168));
        var overdueIntervalDays = Math.Clamp(settings.OverdueReminderIntervalDays, 1, 30);

        var activeSlips = await db.BorrowSlips
            .Include(x => x.Reader)
            .Include(x => x.Details)
            .ThenInclude(d => d.Book)
            .Where(x => x.Status == BorrowStatus.Borrowing
                || x.Status == BorrowStatus.PendingExtension
                || x.Status == BorrowStatus.Overdue)
            .Where(x => x.Details.Any(d => d.ReturnedQuantity < d.Quantity && (d.DueAt ?? x.DueAt) != null))
            .ToListAsync(ct);

        var dueSoonSent = 0;
        var overdueSent = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var slip in activeSlips)
        {
            if (slip.Reader is null || slip.Reader.IsDeleted || string.IsNullOrWhiteSpace(slip.Reader.Email))
            {
                skipped++;
                continue;
            }

            var unreturned = slip.Details.Where(d => d.ReturnedQuantity < d.Quantity).ToList();
            var dueDates = unreturned.Select(d => d.DueAt ?? slip.DueAt).Where(d => d.HasValue).Select(d => d!.Value).ToList();
            if (dueDates.Count == 0)
            {
                skipped++;
                continue;
            }

            var earliestDue = dueDates.Min();
            var isOverdue = earliestDue < now;
            if (!isOverdue && earliestDue > dueSoonCutoff)
                continue;

            var unreturnedQty = unreturned.Sum(d => Math.Max(0, d.Quantity - d.ReturnedQuantity));
            var titles = unreturned
                .Select(d => $"{d.Book?.Title ?? $"Sách #{d.BookId}"} (×{d.Quantity - d.ReturnedQuantity})")
                .ToList();

            string dedupKey;
            EmailReminderKind kind;
            string subject;
            string htmlBody;
            string preview;

            if (isOverdue)
            {
                var overdueDays = Math.Max(1, (int)Math.Ceiling((now - earliestDue).TotalDays));
                var bucket = (overdueDays - 1) / overdueIntervalDays;
                dedupKey = $"overdue:{slip.Id}:b{bucket}";
                kind = EmailReminderKind.BorrowOverdue;
                var estimatedFee = overdueDays * settings.LateFeePerDay * Math.Max(1, unreturnedQty);
                subject = $"[LibraryHub] Nhắc quá hạn trả sách ({overdueDays} ngày) · Phiếu {slip.Code}";
                preview = $"Phiếu {slip.Code} quá hạn {overdueDays} ngày (hạn {earliestDue.ToLocalTime():dd/MM/yyyy HH:mm}). "
                    + $"Sách: {string.Join(", ", titles)}. Phí dự kiến: {estimatedFee:N0}đ.";
                htmlBody = BuildBorrowEmailHtml(
                    "Thông báo sách quá hạn trả",
                    slip.Reader.FullName,
                    $"Phiếu mượn <strong>{WebUtility.HtmlEncode(slip.Code)}</strong> đã quá hạn trả <strong>{overdueDays} ngày</strong> (hạn trả: {earliestDue.ToLocalTime():dd/MM/yyyy HH:mm}). Vui lòng mang sách đến thư viện hoàn trả sớm để tránh tăng thêm phí phạt (ước tính hiện tại khoảng <strong>{estimatedFee:N0}đ</strong>).",
                    titles,
                    "Xem phiếu mượn & trả sách",
                    $"{PublicBaseUrl()}/me/borrows#borrow-{slip.Id}");
            }
            else
            {
                var remainingHours = Math.Max(1, (int)Math.Floor((earliestDue - now).TotalHours));
                dedupKey = $"due-soon:{slip.Id}:{earliestDue.UtcDateTime:yyyyMMdd}";
                kind = EmailReminderKind.BorrowDueSoon;
                subject = $"[LibraryHub] Nhắc sắp đến hạn trả sách · Phiếu {slip.Code}";
                preview = $"Phiếu {slip.Code} còn khoảng {remainingHours} giờ tới hạn ({earliestDue.ToLocalTime():dd/MM/yyyy HH:mm}). "
                    + $"Sách: {string.Join(", ", titles)}.";
                htmlBody = BuildBorrowEmailHtml(
                    "Nhắc sắp đến hạn trả sách",
                    slip.Reader.FullName,
                    $"Phiếu mượn <strong>{WebUtility.HtmlEncode(slip.Code)}</strong> của bạn sẽ đến hạn trả sau khoảng <strong>{remainingHours} giờ</strong> nữa (lúc {earliestDue.ToLocalTime():dd/MM/yyyy HH:mm}). Bạn có thể trả sách đúng hạn hoặc gửi yêu cầu gia hạn trực tuyến nếu đủ điều kiện.",
                    titles,
                    "Xem phiếu & gia hạn trực tuyến",
                    $"{PublicBaseUrl()}/me/borrows#borrow-{slip.Id}");
            }

            var existing = await db.EmailDispatchLogs
                .SingleOrDefaultAsync(x => x.DeduplicationKey == dedupKey, ct);
            if (existing is not null && existing.Status is EmailDispatchStatus.Sent or EmailDispatchStatus.SimulatedNoSmtp)
            {
                skipped++;
                continue;
            }

            var delivery = await emailSender.SendAsync(slip.Reader.Email, subject, htmlBody, ct);
            smtpConfigured = delivery.IsConfigured;
            var status = delivery.IsConfigured
                ? (delivery.Succeeded ? EmailDispatchStatus.Sent : EmailDispatchStatus.Failed)
                : EmailDispatchStatus.SimulatedNoSmtp;
            var errorMsg = status == EmailDispatchStatus.Failed ? "Máy chủ SMTP từ chối hoặc không phản hồi." : null;

            UpsertDispatchLog(existing, slip.Reader.Email, slip.Reader.FullName, kind, slip.Id, null, dedupKey, subject, preview, status, errorMsg, now);
            await db.SaveChangesAsync(ct);

            if (status == EmailDispatchStatus.Failed)
                failed++;
            else if (kind == EmailReminderKind.BorrowOverdue)
                overdueSent++;
            else
                dueSoonSent++;
        }

        if (dueSoonSent + overdueSent > 0)
        {
            logger.LogInformation(
                "Đã xử lý {DueSoon} email nhắc sắp đến hạn và {Overdue} email nhắc quá hạn (SMTP={Smtp}).",
                dueSoonSent, overdueSent, smtpConfigured);
        }

        return new ReminderSweepSummary(dueSoonSent, overdueSent, skipped, failed, smtpConfigured);
    }

    public async Task<EmailDispatchLog?> SendFineAutoPaidEmailAsync(
        int fineId,
        string provider,
        decimal appliedAmount,
        string? txCode,
        CancellationToken ct = default)
    {
        var fine = await db.Fines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fineId, ct);
        if (fine is null) return null;
        var reader = await db.Readers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == fine.ReaderId && !x.IsDeleted, ct);
        if (reader is null || string.IsNullOrWhiteSpace(reader.Email)) return null;

        var now = clock.UtcNow;
        var txPart = string.IsNullOrWhiteSpace(txCode) ? now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : txCode.Trim();
        var dedupKey = Truncate($"fine-paid:{fine.Id}:{txPart}", 160);
        var existing = await db.EmailDispatchLogs.SingleOrDefaultAsync(x => x.DeduplicationKey == dedupKey, ct);
        if (existing is not null && existing.Status is EmailDispatchStatus.Sent or EmailDispatchStatus.SimulatedNoSmtp)
            return existing;

        var remaining = Math.Max(0m, fine.Amount - fine.PaidAmount);
        var subject = $"[LibraryHub] Xác nhận tự động thanh toán VietQR · {fine.Code}";
        var preview = $"Đã nhận {appliedAmount:N0}đ qua {provider} cho khoản phạt {fine.Code} (GD: {txPart}). Còn nợ: {remaining:N0}đ.";
        var htmlBody = BuildBorrowEmailHtml(
            "Biên nhận đối soát VietQR tự động",
            reader.FullName,
            $"Hệ thống LibraryHub đã tự động đối soát giao dịch chuyển khoản qua <strong>{WebUtility.HtmlEncode(provider)}</strong> số tiền <strong>{appliedAmount:N0}đ</strong> cho khoản phạt <strong>{WebUtility.HtmlEncode(fine.Code)}</strong> (Mã GD: <code>{WebUtility.HtmlEncode(txPart)}</code>). Số dư còn lại: <strong>{remaining:N0}đ</strong>.",
            [$"Mã khoản phạt: {fine.Code} · Trạng thái: {fine.Status.ToVietnamese()}"],
            "Xem chi tiết khoản phạt",
            $"{PublicBaseUrl()}/me/fines#fine-{fine.Id}");

        var delivery = await emailSender.SendAsync(reader.Email, subject, htmlBody, ct);
        var status = delivery.IsConfigured
            ? (delivery.Succeeded ? EmailDispatchStatus.Sent : EmailDispatchStatus.Failed)
            : EmailDispatchStatus.SimulatedNoSmtp;
        var errorMsg = status == EmailDispatchStatus.Failed ? "Máy chủ SMTP từ chối hoặc không phản hồi." : null;

        var saved = UpsertDispatchLog(existing, reader.Email, reader.FullName, EmailReminderKind.FineAutoPaid, null, fine.Id, dedupKey, subject, preview, status, errorMsg, now);
        await db.SaveChangesAsync(ct);
        return saved;
    }

    public async Task<EmailDispatchLog> SendTestReminderEmailAsync(
        string recipientEmail,
        string? recipientName,
        CancellationToken ct = default)
    {
        var email = recipientEmail.Trim();
        var now = clock.UtcNow;
        var dedupKey = $"test:{now:yyyyMMddHHmmssfff}:{Guid.NewGuid():N}"[..40];
        var subject = "[LibraryHub] Email thử nghiệm hệ thống nhắc hạn tự động";
        var displayName = string.IsNullOrWhiteSpace(recipientName) ? email : recipientName.Trim();
        var preview = $"Thư kiểm tra gửi tới {email} lúc {now.ToLocalTime():dd/MM/yyyy HH:mm:ss}.";
        var htmlBody = BuildBorrowEmailHtml(
            "Kiểm tra cấu hình Email nhắc hạn LibraryHub",
            displayName,
            $"Đây là email thử nghiệm xác nhận hệ thống gửi thư tự động của <strong>LibraryHub</strong> hoạt động ổn định lúc {now.ToLocalTime():dd/MM/yyyy HH:mm:ss}. Khi có phiếu sắp đến hạn hoặc quá hạn, độc giả sẽ nhận thông báo theo mẫu trình bày này.",
            ["Ví dụ đầu sách: Clean Code — Hạn trả mẫu: " + now.AddDays(2).ToLocalTime().ToString("dd/MM/yyyy HH:mm")],
            "Mở không gian độc giả",
            $"{PublicBaseUrl()}/me/borrows");

        var delivery = await emailSender.SendAsync(email, subject, htmlBody, ct);
        var status = delivery.IsConfigured
            ? (delivery.Succeeded ? EmailDispatchStatus.Sent : EmailDispatchStatus.Failed)
            : EmailDispatchStatus.SimulatedNoSmtp;
        var errorMsg = status == EmailDispatchStatus.Failed ? "Máy chủ SMTP từ chối hoặc không phản hồi." : null;

        var log = UpsertDispatchLog(null, email, displayName, EmailReminderKind.ManualTest, null, null, dedupKey, subject, preview, status, errorMsg, now);
        await db.SaveChangesAsync(ct);
        return log;
    }

    private EmailDispatchLog UpsertDispatchLog(
        EmailDispatchLog? existing,
        string recipientEmail,
        string? recipientName,
        EmailReminderKind kind,
        int? borrowSlipId,
        int? fineId,
        string dedupKey,
        string subject,
        string preview,
        EmailDispatchStatus status,
        string? errorMessage,
        DateTimeOffset sentAt)
    {
        if (existing is not null)
        {
            existing.Subject = Truncate(subject, 250);
            existing.BodyPreview = Truncate(preview, 2000);
            existing.Status = status;
            existing.ErrorMessage = errorMessage is null ? null : Truncate(errorMessage, 400);
            existing.SentAt = sentAt;
            return existing;
        }

        var row = new EmailDispatchLog
        {
            RecipientEmail = Truncate(recipientEmail, 256),
            RecipientName = recipientName is null ? null : Truncate(recipientName, 160),
            TemplateKind = kind,
            BorrowSlipId = borrowSlipId,
            FineId = fineId,
            DeduplicationKey = Truncate(dedupKey, 160),
            Subject = Truncate(subject, 250),
            BodyPreview = Truncate(preview, 2000),
            Status = status,
            ErrorMessage = errorMessage is null ? null : Truncate(errorMessage, 400),
            SentAt = sentAt
        };
        db.EmailDispatchLogs.Add(row);
        return row;
    }

    private string PublicBaseUrl()
    {
        var configured = config["Email:PublicBaseUrl"]?.Trim().TrimEnd('/');
        return string.IsNullOrWhiteSpace(configured) ? "http://localhost:5080" : configured;
    }

    private static string BuildBorrowEmailHtml(
        string heading,
        string recipientName,
        string leadHtml,
        IReadOnlyList<string> bulletItems,
        string ctaText,
        string ctaUrl)
    {
        var itemsHtml = string.Join("", bulletItems.Select(x =>
            $"<li style=\"margin:4px 0\">{WebUtility.HtmlEncode(x)}</li>"));
        return new StringBuilder()
            .Append("<div style=\"font-family:'Segoe UI',Arial,sans-serif;max-width:580px;margin:0 auto;padding:24px;background:#faf8f4;color:#17231d;border:1px solid #e6dfd2;border-radius:14px\">")
            .Append("<div style=\"font-size:12px;letter-spacing:.08em;text-transform:uppercase;color:#1f3b5c;font-weight:700\">LibraryHub · Thư viện thông minh</div>")
            .Append($"<h2 style=\"margin:8px 0 12px;font-size:22px;color:#17231d\">{WebUtility.HtmlEncode(heading)}</h2>")
            .Append($"<p style=\"margin:0 0 10px\">Xin chào <strong>{WebUtility.HtmlEncode(recipientName)}</strong>,</p>")
            .Append($"<p style=\"margin:0 0 12px;line-height:1.6\">{leadHtml}</p>")
            .Append($"<ul style=\"margin:0 0 18px;padding-left:20px;line-height:1.55;background:#ffffff;padding:12px 16px 12px 28px;border-radius:10px;border:1px solid #ede7db\">{itemsHtml}</ul>")
            .Append($"<a href=\"{WebUtility.HtmlEncode(ctaUrl)}\" style=\"display:inline-block;padding:10px 18px;background:#1f3b5c;color:#ffffff;text-decoration:none;border-radius:999px;font-weight:600\">{WebUtility.HtmlEncode(ctaText)}</a>")
            .Append("<p style=\"margin:18px 0 0;font-size:12px;color:#5a655e\">Email được gửi tự động từ hệ thống LibraryHub.</p>")
            .Append("</div>")
            .ToString();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
