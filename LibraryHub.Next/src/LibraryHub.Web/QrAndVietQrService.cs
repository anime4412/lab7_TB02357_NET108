using System.Globalization;
using System.Security.Claims;
using System.Text;
using LibraryHub.Domain;
using LibraryHub.Infrastructure;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace LibraryHub.Web;

public sealed class VietQrOptions
{
    public const string Section = "Payments:VietQr";
    public string BankBin { get; init; } = "970418";
    public string BankName { get; init; } = "BIDV (Ngân hàng TMCP Đầu tư và Phát triển Việt Nam)";
    public string AccountNumber { get; init; } = "8883183339";
    public string AccountName { get; init; } = "NGUYEN HUU DUONG";
    public string StaticQrImagePath { get; init; } = "/uploads/payments/vietqr-bidv.jpg";
    public string WebhookApiKey { get; init; } = "";
}

public static class VietQrPayloadBuilder
{
    /// <summary>
    /// Builds an EMVCo QRPS / NAPAS IBFT 247 VietQR string with CRC16-CCITT (0x1021, init 0xFFFF).
    /// </summary>
    public static string Build(string bankBin, string accountNumber, decimal amount, string purpose)
    {
        var cleanBin = new string((bankBin ?? "").Where(char.IsDigit).ToArray());
        var cleanAccount = new string((accountNumber ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        var cleanPurpose = SanitizeAscii(purpose, 50);

        // Tag 38: Merchant Account Information (NAPAS 247)
        // Sub 00: GUID A000000727
        // Sub 01: Acquirer BIN (00) + Beneficiary Account (01)
        // Sub 02: Service Code QRIBFTTA (chuyển nhanh đến tài khoản)
        var beneficiaryInfo = Tlv("00", cleanBin) + Tlv("01", cleanAccount);
        var napasBlock = Tlv("00", "A000000727") + Tlv("01", beneficiaryInfo) + Tlv("02", "QRIBFTTA");

        var sb = new StringBuilder();
        sb.Append(Tlv("00", "01"));                               // Payload Format Indicator
        sb.Append(Tlv("01", amount > 0 ? "12" : "11"));           // 12 = Dynamic, 11 = Static
        sb.Append(Tlv("38", napasBlock));                         // Merchant Account Info (NAPAS)
        sb.Append(Tlv("53", "704"));                              // Currency: VND (704)
        if (amount > 0)
        {
            var rounded = Math.Round(amount, 0, MidpointRounding.AwayFromZero);
            sb.Append(Tlv("54", rounded.ToString("0", CultureInfo.InvariantCulture)));
        }
        sb.Append(Tlv("58", "VN"));                               // Country Code
        if (!string.IsNullOrEmpty(cleanPurpose))
        {
            sb.Append(Tlv("62", Tlv("08", cleanPurpose)));        // Additional Data: Purpose of Transaction
        }
        sb.Append("6304");                                        // CRC Tag + Length
        var crc = ComputeCrc16Ccitt(sb.ToString());
        sb.Append(crc.ToString("X4", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    public static string GenerateSvg(string payload, int pixelsPerModule = 6, string darkHex = "#17231d", string lightHex = "#ffffff")
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(data);
        return svg.GetGraphic(
            pixelsPerModule,
            darkHex,
            lightHex,
            drawQuietZones: true,
            sizingMode: SvgQRCode.SizingMode.ViewBoxAttribute);
    }

    private static string Tlv(string tag, string value)
    {
        var len = Encoding.ASCII.GetByteCount(value);
        return $"{tag}{len:00}{value}";
    }

    private static string SanitizeAscii(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var normalized = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(Math.Min(value.Length, maxLen));
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            var mapped = ch switch
            {
                'đ' => 'd',
                'Đ' => 'D',
                _ => ch
            };
            if (mapped is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or ' ' or '-' or '.')
                sb.Append(mapped);
            if (sb.Length >= maxLen) break;
        }
        return sb.ToString().Trim();
    }

    public static ushort ComputeCrc16Ccitt(string ascii)
    {
        ushort crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(ascii))
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }
        return crc;
    }
}

public static class QrEndpoints
{
    public static IEndpointRouteBuilder MapLibraryQrEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var qr = endpoints.MapGroup("/qr");

        qr.MapGet("/slip/{id:int}.svg", async (int id, HttpContext http, LibraryDbContext db, CancellationToken ct) =>
        {
            var slip = await db.BorrowSlips.AsNoTracking()
                .Include(x => x.Reader)
                .SingleOrDefaultAsync(x => x.Id == id, ct);
            if (slip is null) return Results.NotFound();

            var isInternal = http.User.IsInRole("Staff") || http.User.IsInRole("Administrator");
            if (!isInternal)
            {
                if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
                    || slip.Reader?.UserAccountId != accountId)
                    return Results.Forbid();
            }

            var svg = VietQrPayloadBuilder.GenerateSvg($"LH:SLIP:{slip.Code}");
            return Results.Content(svg, "image/svg+xml; charset=utf-8");
        }).RequireAuthorization();

        qr.MapGet("/reader/{id:int}.svg", async (int id, HttpContext http, LibraryDbContext db, CancellationToken ct) =>
        {
            var reader = await db.Readers.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (reader is null) return Results.NotFound();

            var isInternal = http.User.IsInRole("Staff") || http.User.IsInRole("Administrator");
            if (!isInternal)
            {
                if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
                    || reader.UserAccountId != accountId)
                    return Results.Forbid();
            }

            var svg = VietQrPayloadBuilder.GenerateSvg($"LH:READER:{reader.ReaderCode}");
            return Results.Content(svg, "image/svg+xml; charset=utf-8");
        }).RequireAuthorization();

        qr.MapGet("/book/{id:int}.svg", async (int id, LibraryDbContext db, CancellationToken ct) =>
        {
            var book = await db.Books.AsNoTracking()
                .Where(x => x.Id == id && !x.IsDeleted)
                .Select(x => new { x.Isbn })
                .SingleOrDefaultAsync(ct);
            if (book is null) return Results.NotFound();

            var svg = VietQrPayloadBuilder.GenerateSvg($"LH:BOOK:{book.Isbn}");
            return Results.Content(svg, "image/svg+xml; charset=utf-8");
        });

        qr.MapGet("/vietqr/{fineId:int}.svg", async (
            int fineId,
            decimal? amount,
            HttpContext http,
            LibraryDbContext db,
            IConfiguration config,
            CancellationToken ct) =>
        {
            var fine = await db.Fines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fineId, ct);
            if (fine is null) return Results.NotFound();

            var isInternal = http.User.IsInRole("Staff") || http.User.IsInRole("Administrator");
            if (!isInternal)
            {
                var reader = await db.Readers.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.Id == fine.ReaderId && !x.IsDeleted, ct);
                if (reader is null
                    || !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
                    || reader.UserAccountId != accountId)
                    return Results.Forbid();
            }

            var remaining = Math.Max(0m, fine.Amount - fine.PaidAmount);
            var chargeAmount = amount is > 0 && amount.Value <= remaining ? amount.Value : remaining;
            var opts = config.GetSection(VietQrOptions.Section).Get<VietQrOptions>() ?? new VietQrOptions();
            var memo = $"THANHTOAN {fine.Code}";
            var payload = VietQrPayloadBuilder.Build(opts.BankBin, opts.AccountNumber, chargeAmount, memo);
            var svg = VietQrPayloadBuilder.GenerateSvg(payload, pixelsPerModule: 5);
            return Results.Content(svg, "image/svg+xml; charset=utf-8");
        }).RequireAuthorization();

        return endpoints;
    }
}
