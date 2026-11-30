using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LibraryHub.Application;
using LibraryHub.Domain;
using LibraryHub.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LibraryHub.Web;

public sealed class SePayWebhookPayload
{
    public long? Id { get; init; }
    public string? Gateway { get; init; }
    public string? TransactionDate { get; init; }
    public string? AccountNumber { get; init; }
    public string? SubAccount { get; init; }
    public string? Code { get; init; }
    public string? Content { get; init; }
    public string? TransferType { get; init; }
    public decimal TransferAmount { get; init; }
    public string? ReferenceCode { get; init; }
    public string? Description { get; init; }
}

public sealed class CassoWebhookPayload
{
    public int Error { get; init; }
    public List<CassoTransactionItem>? Data { get; init; }
}

public sealed class CassoTransactionItem
{
    public long? Id { get; init; }
    public string? Tid { get; init; }
    public string? Description { get; init; }
    public decimal Amount { get; init; }
    public string? When { get; init; }
    public string? BankSubAccId { get; init; }
    public string? CorresponsiveName { get; init; }
}

public sealed record NormalizedBankTransfer(
    string Provider,
    string ExternalTransactionId,
    string? ReferenceCode,
    string? AccountNumber,
    decimal Amount,
    string TransferContent,
    bool IsIncoming,
    string? IpAddress);

public sealed record WebhookReconciliationResult(
    int LogId,
    WebhookMatchStatus Status,
    int? FineId,
    string? FineCode,
    decimal AppliedAmount,
    decimal RemainingAmount,
    string Message);

public sealed partial class VietQrWebhookService(
    LibraryDbContext db,
    INotificationPublisher notifications,
    BorrowReminderEmailService reminderEmails,
    IClock clock,
    ILogger<VietQrWebhookService> logger)
{
    [GeneratedRegex(@"FN(?:[- ]?[0-9A-Za-z]{2,16}){1,4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FineCodeRegex();

    public static IReadOnlyList<string> ExtractFineCodeCandidates(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return [];
        var matches = FineCodeRegex().Matches(content);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (Match match in matches)
        {
            var normalized = NormalizeCode(match.Value);
            if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
                list.Add(normalized);
        }
        return list;
    }

    public static string NormalizeCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    }

    public async Task<WebhookReconciliationResult> ProcessTransferAsync(
        NormalizedBankTransfer transfer,
        CancellationToken ct = default)
    {
        var provider = string.IsNullOrWhiteSpace(transfer.Provider) ? "Webhook" : transfer.Provider.Trim();
        var extId = string.IsNullOrWhiteSpace(transfer.ExternalTransactionId)
            ? BuildFallbackExternalId(provider, transfer)
            : transfer.ExternalTransactionId.Trim();
        var now = clock.UtcNow;

        if (await db.PaymentWebhookLogs.AsNoTracking().AnyAsync(
                x => x.Provider == provider && x.ExternalTransactionId == extId,
                ct))
        {
            return new WebhookReconciliationResult(
                0,
                WebhookMatchStatus.IgnoredDuplicate,
                null,
                null,
                0m,
                0m,
                $"Giao dịch {provider} #{extId} đã được xử lý trước đó (idempotent).");
        }

        if (!transfer.IsIncoming || transfer.Amount <= 0m)
        {
            var outLog = new PaymentWebhookLog
            {
                Provider = Truncate(provider, 40),
                ExternalTransactionId = Truncate(extId, 120),
                ReferenceCode = OptionalTruncate(transfer.ReferenceCode, 80),
                AccountNumber = OptionalTruncate(transfer.AccountNumber, 64),
                Amount = transfer.Amount,
                TransferContent = OptionalTruncate(transfer.TransferContent, 500),
                Status = WebhookMatchStatus.IgnoredOutgoing,
                Note = "Bỏ qua do là giao dịch chi ra hoặc số tiền <= 0.",
                ProcessedAt = now
            };
            db.PaymentWebhookLogs.Add(outLog);
            await db.SaveChangesAsync(ct);
            return new WebhookReconciliationResult(
                outLog.Id,
                WebhookMatchStatus.IgnoredOutgoing,
                null,
                null,
                0m,
                0m,
                outLog.Note);
        }

        var candidates = ExtractFineCodeCandidates(transfer.TransferContent);
        var normalizedContent = NormalizeCode(transfer.TransferContent);

        var openFines = await db.Fines.AsNoTracking()
            .Where(x => x.Status == FineStatus.Unpaid
                || x.Status == FineStatus.PartiallyPaid
                || x.Status == FineStatus.PendingApproval)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.Id, x.Code, x.Status })
            .ToListAsync(ct);

        int? matchedFineId = openFines
            .FirstOrDefault(f =>
            {
                var normCode = NormalizeCode(f.Code);
                return candidates.Contains(normCode, StringComparer.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(normalizedContent) && normalizedContent.Contains(normCode, StringComparison.OrdinalIgnoreCase));
            })?.Id;

        if (!matchedFineId.HasValue && candidates.Count > 0)
        {
            var recentSettled = await db.Fines.AsNoTracking()
                .OrderByDescending(x => x.CreatedAt)
                .Take(200)
                .Select(x => new { x.Id, x.Code, x.Status })
                .ToListAsync(ct);
            var alreadySettled = recentSettled.FirstOrDefault(f =>
                candidates.Contains(NormalizeCode(f.Code), StringComparer.OrdinalIgnoreCase));
            if (alreadySettled is not null)
            {
                var settledLog = new PaymentWebhookLog
                {
                    Provider = Truncate(provider, 40),
                    ExternalTransactionId = Truncate(extId, 120),
                    ReferenceCode = OptionalTruncate(transfer.ReferenceCode, 80),
                    AccountNumber = OptionalTruncate(transfer.AccountNumber, 64),
                    Amount = transfer.Amount,
                    TransferContent = OptionalTruncate(transfer.TransferContent, 500),
                    MatchedFineId = alreadySettled.Id,
                    MatchedFineCode = alreadySettled.Code,
                    Status = WebhookMatchStatus.AlreadySettled,
                    Note = $"Khoản phạt {alreadySettled.Code} đã ở trạng thái “{alreadySettled.Status.ToVietnamese()}”.",
                    ProcessedAt = now
                };
                db.PaymentWebhookLogs.Add(settledLog);
                await db.SaveChangesAsync(ct);
                return new WebhookReconciliationResult(
                    settledLog.Id,
                    WebhookMatchStatus.AlreadySettled,
                    alreadySettled.Id,
                    alreadySettled.Code,
                    0m,
                    0m,
                    settledLog.Note);
            }
        }

        if (!matchedFineId.HasValue)
        {
            var unmatchedLog = new PaymentWebhookLog
            {
                Provider = Truncate(provider, 40),
                ExternalTransactionId = Truncate(extId, 120),
                ReferenceCode = OptionalTruncate(transfer.ReferenceCode, 80),
                AccountNumber = OptionalTruncate(transfer.AccountNumber, 64),
                Amount = transfer.Amount,
                TransferContent = OptionalTruncate(transfer.TransferContent, 500),
                Status = WebhookMatchStatus.Unmatched,
                Note = "Không tìm thấy mã khoản phạt (FN-...) khớp trong nội dung chuyển khoản.",
                ProcessedAt = now
            };
            db.PaymentWebhookLogs.Add(unmatchedLog);
            await db.SaveChangesAsync(ct);
            return new WebhookReconciliationResult(
                unmatchedLog.Id,
                WebhookMatchStatus.Unmatched,
                null,
                null,
                0m,
                0m,
                unmatchedLog.Note);
        }

        var outcome = await db.TransactionAsync<(WebhookReconciliationResult Result, int ReaderId, decimal Applied, string? TxCode, string? FineCode)>(async txCt =>
        {
            if (await db.PaymentWebhookLogs.AsNoTracking().AnyAsync(
                    x => x.Provider == provider && x.ExternalTransactionId == extId,
                    txCt))
            {
                return (new WebhookReconciliationResult(
                    0,
                    WebhookMatchStatus.IgnoredDuplicate,
                    null,
                    null,
                    0m,
                    0m,
                    $"Giao dịch {provider} #{extId} đã được xử lý trước đó."), 0, 0m, null, null);
            }

            var fine = db.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory"
                ? await db.Fines.SingleOrDefaultAsync(x => x.Id == matchedFineId.Value, txCt)
                : await db.Fines
                    .FromSqlInterpolated($"SELECT * FROM [Fines] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {matchedFineId.Value}")
                    .SingleOrDefaultAsync(txCt);

            if (fine is null)
            {
                var notFoundLog = new PaymentWebhookLog
                {
                    Provider = Truncate(provider, 40),
                    ExternalTransactionId = Truncate(extId, 120),
                    ReferenceCode = OptionalTruncate(transfer.ReferenceCode, 80),
                    AccountNumber = OptionalTruncate(transfer.AccountNumber, 64),
                    Amount = transfer.Amount,
                    TransferContent = OptionalTruncate(transfer.TransferContent, 500),
                    Status = WebhookMatchStatus.Unmatched,
                    Note = "Khoản phạt không còn tồn tại trong hệ thống.",
                    ProcessedAt = now
                };
                db.PaymentWebhookLogs.Add(notFoundLog);
                await db.SaveChangesAsync(txCt);
                return (new WebhookReconciliationResult(
                    notFoundLog.Id, WebhookMatchStatus.Unmatched, null, null, 0m, 0m, notFoundLog.Note), 0, 0m, null, null);
            }

            if (fine.Status is FineStatus.Paid or FineStatus.Waived or FineStatus.Cancelled)
            {
                var settledLog = new PaymentWebhookLog
                {
                    Provider = Truncate(provider, 40),
                    ExternalTransactionId = Truncate(extId, 120),
                    ReferenceCode = OptionalTruncate(transfer.ReferenceCode, 80),
                    AccountNumber = OptionalTruncate(transfer.AccountNumber, 64),
                    Amount = transfer.Amount,
                    TransferContent = OptionalTruncate(transfer.TransferContent, 500),
                    MatchedFineId = fine.Id,
                    MatchedFineCode = fine.Code,
                    Status = WebhookMatchStatus.AlreadySettled,
                    Note = $"Khoản phạt {fine.Code} đã ở trạng thái “{fine.Status.ToVietnamese()}”.",
                    ProcessedAt = now
                };
                db.PaymentWebhookLogs.Add(settledLog);
                await db.SaveChangesAsync(txCt);
                return (new WebhookReconciliationResult(
                    settledLog.Id, WebhookMatchStatus.AlreadySettled, fine.Id, fine.Code, 0m, 0m, settledLog.Note), 0, 0m, null, null);
            }

            var remainingBefore = Math.Max(0m, fine.Amount - fine.PaidAmount);
            var applied = Math.Min(remainingBefore, transfer.Amount);
            var refCode = string.IsNullOrWhiteSpace(transfer.ReferenceCode) ? extId : transfer.ReferenceCode.Trim();
            var before = new { fine.Status, fine.PaidAmount, fine.PendingTransferAmount, fine.TransactionCode };

            fine.PaidAmount += applied;
            fine.PendingTransferAmount = null;
            fine.PendingTransferSubmittedAt = null;
            fine.TransactionCode = Truncate(refCode, 64);
            fine.Status = fine.PaidAmount >= fine.Amount ? FineStatus.Paid : FineStatus.PartiallyPaid;
            if (fine.Status == FineStatus.Paid) fine.PaidAt = now;

            var remainingAfter = Math.Max(0m, fine.Amount - fine.PaidAmount);
            var matchStatus = fine.Status == FineStatus.Paid
                ? WebhookMatchStatus.MatchedPaid
                : WebhookMatchStatus.MatchedPartial;
            var note = matchStatus == WebhookMatchStatus.MatchedPaid
                ? $"Tự động khớp & tất toán {applied:N0}đ qua {provider} (Mã GD: {refCode})."
                : $"Tự động khớp thanh toán một phần {applied:N0}đ qua {provider} (Mã GD: {refCode}); còn nợ {remainingAfter:N0}đ.";

            AuditHelper.AddSystem(
                db,
                $"Webhook {provider}",
                "Fine.AutoReconcile",
                "Fine",
                fine.Code,
                note,
                before,
                new
                {
                    provider,
                    referenceCode = refCode,
                    status = fine.Status,
                    paidAmount = fine.PaidAmount,
                    transactionCode = fine.TransactionCode
                },
                transfer.IpAddress);

            var log = new PaymentWebhookLog
            {
                Provider = Truncate(provider, 40),
                ExternalTransactionId = Truncate(extId, 120),
                ReferenceCode = OptionalTruncate(refCode, 80),
                AccountNumber = OptionalTruncate(transfer.AccountNumber, 64),
                Amount = transfer.Amount,
                TransferContent = OptionalTruncate(transfer.TransferContent, 500),
                MatchedFineId = fine.Id,
                MatchedFineCode = fine.Code,
                Status = matchStatus,
                Note = Truncate(note, 500),
                ProcessedAt = now
            };
            db.PaymentWebhookLogs.Add(log);
            await db.SaveChangesAsync(txCt);

            return (new WebhookReconciliationResult(
                log.Id,
                matchStatus,
                fine.Id,
                fine.Code,
                applied,
                remainingAfter,
                note), fine.ReaderId, applied, refCode, fine.Code);
        }, ct);

        if (outcome.Result.Status is WebhookMatchStatus.MatchedPaid or WebhookMatchStatus.MatchedPartial && outcome.ReaderId > 0)
        {
            await DispatchPostSettlementAsync(outcome.Result, outcome.ReaderId, provider, outcome.Applied, outcome.TxCode, ct);
        }

        return outcome.Result;
    }

    private async Task DispatchPostSettlementAsync(
        WebhookReconciliationResult result,
        int readerId,
        string provider,
        decimal applied,
        string? txCode,
        CancellationToken ct)
    {
        try
        {
            var readerAccountId = await db.Readers.AsNoTracking()
                .Where(x => x.Id == readerId && !x.IsDeleted)
                .Select(x => (Guid?)x.UserAccountId)
                .SingleOrDefaultAsync(ct);

            if (readerAccountId.HasValue && result.FineId.HasValue)
            {
                await notifications.PublishAsync(
                    readerAccountId.Value,
                    NotificationType.FinePaid,
                    "Khoản phạt đã tự động đối soát VietQR",
                    $"Hệ thống ghi nhận {applied:N0}đ qua {provider} cho khoản {result.FineCode} (GD: {txCode}). Còn nợ: {result.RemainingAmount:N0}đ.",
                    $"/me/fines#fine-{result.FineId.Value}",
                    $"fine-webhook:{result.FineId.Value}:{result.LogId}",
                    ct);
            }

            var staffIds = await db.StaffAccounts.AsNoTracking()
                .Select(x => x.UserAccountId)
                .Take(10)
                .ToListAsync(ct);
            foreach (var staffId in staffIds)
            {
                await notifications.PublishAsync(
                    staffId,
                    NotificationType.FineUpdated,
                    "VietQR đã tự động đối soát",
                    $"Webhook {provider} đã tự động ghi nhận {applied:N0}đ cho khoản {result.FineCode} (GD: {txCode}).",
                    $"/admin/circulation?q={Uri.EscapeDataString(result.FineCode ?? "")}#fines",
                    $"staff-webhook:{result.LogId}:{staffId}",
                    ct);
            }

            if (result.FineId.HasValue)
            {
                await reminderEmails.SendFineAutoPaidEmailAsync(
                    result.FineId.Value,
                    provider,
                    applied,
                    txCode,
                    ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Đã đối soát khoản phạt nhưng gửi thông báo/email biên nhận gặp lỗi nhẹ.");
        }
    }

    private static string BuildFallbackExternalId(string provider, NormalizedBankTransfer transfer)
    {
        var raw = $"{provider}|{transfer.ReferenceCode}|{transfer.Amount:0.##}|{transfer.TransferContent}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..24];
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static string? OptionalTruncate(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) ? null : Truncate(value.Trim(), maxLength);
}

public static class PaymentWebhookEndpoints
{
    public static IEndpointRouteBuilder MapPaymentWebhooks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/webhooks/sepay", async (
            SePayWebhookPayload payload,
            HttpContext http,
            IConfiguration config,
            VietQrWebhookService service,
            CancellationToken ct) =>
        {
            var configuredKey = config[$"{VietQrOptions.Section}:WebhookApiKey"];
            if (string.IsNullOrWhiteSpace(configuredKey))
            {
                return Results.Json(new
                {
                    success = false,
                    message = "Chưa cấu hình Payments:VietQr:WebhookApiKey."
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var providedKey = ExtractSePayApiKey(http.Request);
            if (!ConstantTimeEquals(providedKey, configuredKey))
            {
                return Results.Unauthorized();
            }

            var isIncoming = string.IsNullOrWhiteSpace(payload.TransferType)
                || payload.TransferType.Equals("in", StringComparison.OrdinalIgnoreCase);
            var extId = payload.Id is > 0
                ? $"sepay:{payload.Id.Value}"
                : (!string.IsNullOrWhiteSpace(payload.ReferenceCode)
                    ? $"sepay:{payload.ReferenceCode.Trim()}"
                    : "");
            var content = string.Join(" ", new[] { payload.Code, payload.Content, payload.Description }
                .Where(x => !string.IsNullOrWhiteSpace(x)));

            var result = await service.ProcessTransferAsync(new NormalizedBankTransfer(
                "SePay",
                extId,
                payload.ReferenceCode ?? payload.Code,
                payload.AccountNumber ?? payload.SubAccount,
                payload.TransferAmount,
                content,
                isIncoming,
                http.Connection.RemoteIpAddress?.ToString()), ct);

            return Results.Ok(new
            {
                success = true,
                logId = result.LogId,
                status = result.Status.ToString(),
                statusLabel = result.Status.ToVietnamese(),
                fineId = result.FineId,
                fineCode = result.FineCode,
                appliedAmount = result.AppliedAmount,
                remainingAmount = result.RemainingAmount,
                message = result.Message
            });
        }).AllowAnonymous();

        endpoints.MapPost("/webhooks/casso", async (
            CassoWebhookPayload payload,
            HttpContext http,
            IConfiguration config,
            VietQrWebhookService service,
            CancellationToken ct) =>
        {
            var configuredKey = config[$"{VietQrOptions.Section}:WebhookApiKey"];
            if (string.IsNullOrWhiteSpace(configuredKey))
            {
                return Results.Json(new
                {
                    error = 503,
                    message = "Chưa cấu hình Payments:VietQr:WebhookApiKey."
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var providedKey = ExtractCassoToken(http.Request);
            if (!ConstantTimeEquals(providedKey, configuredKey))
            {
                return Results.Unauthorized();
            }

            var items = payload.Data ?? [];
            var ip = http.Connection.RemoteIpAddress?.ToString();
            var results = new List<object>(items.Count);

            foreach (var item in items)
            {
                var extId = item.Id is > 0
                    ? $"casso:{item.Id.Value}"
                    : (!string.IsNullOrWhiteSpace(item.Tid) ? $"casso:{item.Tid.Trim()}" : "");
                var r = await service.ProcessTransferAsync(new NormalizedBankTransfer(
                    "Casso",
                    extId,
                    item.Tid,
                    item.BankSubAccId,
                    item.Amount,
                    item.Description ?? "",
                    item.Amount > 0m,
                    ip), ct);

                results.Add(new
                {
                    logId = r.LogId,
                    status = r.Status.ToString(),
                    statusLabel = r.Status.ToVietnamese(),
                    fineId = r.FineId,
                    fineCode = r.FineCode,
                    appliedAmount = r.AppliedAmount,
                    remainingAmount = r.RemainingAmount,
                    message = r.Message
                });
            }

            return Results.Ok(new
            {
                error = 0,
                message = "ok",
                processed = results.Count,
                results
            });
        }).AllowAnonymous();

        return endpoints;
    }

    private static string? ExtractSePayApiKey(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Authorization", out var authValues))
        {
            var auth = authValues.ToString().Trim();
            if (auth.StartsWith("Apikey ", StringComparison.OrdinalIgnoreCase))
                return auth["Apikey ".Length..].Trim();
            if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return auth["Bearer ".Length..].Trim();
        }
        if (request.Headers.TryGetValue("X-Api-Key", out var xApiKey))
            return xApiKey.ToString().Trim();
        return null;
    }

    private static string? ExtractCassoToken(HttpRequest request)
    {
        if (request.Headers.TryGetValue("secure-token", out var token))
            return token.ToString().Trim();
        return ExtractSePayApiKey(request);
    }

    private static bool ConstantTimeEquals(string? provided, string expected)
    {
        if (string.IsNullOrWhiteSpace(provided)) return false;
        var a = Encoding.UTF8.GetBytes(provided.Trim());
        var b = Encoding.UTF8.GetBytes(expected.Trim());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
