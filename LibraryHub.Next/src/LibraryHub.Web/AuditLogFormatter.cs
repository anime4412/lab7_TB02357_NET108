using System.Globalization;
using System.Text.Json;
using LibraryHub.Domain;

namespace LibraryHub.Web;

public sealed record ReadableAuditField(string Label, string Value);

public static class AuditLogFormatter
{
    private static readonly Dictionary<string, string> ActionLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Fine.SubmitTransfer"] = "Độc giả báo chuyển khoản VietQR",
        ["Fine.ApproveTransfer"] = "Xác nhận nhận tiền VietQR",
        ["Fine.RejectTransfer"] = "Từ chối chuyển khoản VietQR",
        ["Fine.Collect"] = "Thu tiền phạt tại quầy",
        ["Fine.Waive"] = "Miễn giảm tiền phạt",
        ["Fine.AutoReconcile"] = "Tự động đối soát VietQR (Webhook)",
        ["Reminder.RunSweep"] = "Chạy quét gửi email nhắc hạn",
        ["Book.Update"] = "Cập nhật thông tin sách",
        ["Book.Suspend"] = "Ngừng phục vụ / thu hồi sách",
        ["Book.Restore"] = "Khôi phục phục vụ sách",
        ["Book.CompleteMaintenance"] = "Hoàn tất bảo trì sách",
        ["Book.DeletePermanent"] = "Xóa vĩnh viễn đầu sách",
        ["Reader.Update"] = "Cập nhật hồ sơ độc giả",
        ["Reader.Lock"] = "Khóa tài khoản độc giả",
        ["Reader.Unlock"] = "Mở khóa tài khoản độc giả",
        ["Employee.Delete"] = "Vô hiệu hóa hồ sơ nhân viên",
        ["Rbac.RolePermissions"] = "Cập nhật quyền vai trò",
        ["Rbac.EmployeeOverride"] = "Ghi đè quyền nhân viên",
        ["Rbac.EmployeeOverrideRemove"] = "Gỡ ghi đè quyền nhân viên",
        ["Notification.Broadcast"] = "Phát thông báo toàn hệ thống",
        ["Settings.Update"] = "Cập nhật cấu hình hệ thống"
    };

    private static readonly Dictionary<string, string> EntityLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Fine"] = "Khoản phạt",
        ["Book"] = "Đầu sách",
        ["Reader"] = "Độc giả",
        ["Employee"] = "Nhân viên",
        ["Role"] = "Vai trò",
        ["Notification"] = "Thông báo",
        ["SystemSettings"] = "Cấu hình hệ thống",
        ["PaymentWebhookLog"] = "Webhook VietQR",
        ["EmailDispatchLog"] = "Email nhắc hạn"
    };

    private static readonly Dictionary<string, string> FieldLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["status"] = "Trạng thái",
        ["paidAmount"] = "Số tiền đã thanh toán",
        ["pendingTransferAmount"] = "Số tiền chờ xác nhận",
        ["amount"] = "Tổng tiền phạt",
        ["transactionCode"] = "Mã giao dịch",
        ["reason"] = "Lý do",
        ["title"] = "Tên sách / Tiêu đề",
        ["isbn"] = "Mã ISBN",
        ["totalQuantity"] = "Tổng số bản",
        ["availableQuantity"] = "Số bản khả dụng",
        ["actualTotalQuantity"] = "Tổng số thực tế sau kiểm tra",
        ["availableQuantityAfterInspection"] = "Số bản đạt chuẩn khả dụng",
        ["price"] = "Giá bìa",
        ["type"] = "Phân loại",
        ["recallDeadline"] = "Hạn thu hồi sớm",
        ["fullName"] = "Họ và tên",
        ["expiresOn"] = "Hạn thẻ",
        ["maxBorrowBooks"] = "Giới hạn mượn",
        ["isVerified"] = "Xác minh hồ sơ",
        ["isActive"] = "Trạng thái tài khoản",
        ["isDeleted"] = "Đã xóa mềm",
        ["commentLockMode"] = "Khóa bình luận",
        ["employeeCode"] = "Mã nhân viên",
        ["email"] = "Email",
        ["recipients"] = "Số người nhận",
        ["maxExtensionDays"] = "Số ngày gia hạn tối đa",
        ["maxExtensionCount"] = "Số lần gia hạn tối đa",
        ["lateFeePerDay"] = "Phí phạt mỗi ngày trễ",
        ["borrowPeriodDays"] = "Thời hạn mượn mặc định",
        ["pickupWindowDays"] = "Hạn đến nhận sách",
        ["enableAutoEmailReminders"] = "Bật tự động gửi email nhắc hạn",
        ["dueSoonReminderHours"] = "Nhắc trước hạn trả (giờ)",
        ["overdueReminderIntervalDays"] = "Chu kỳ nhắc quá hạn (ngày)",
        ["provider"] = "Cổng đối soát",
        ["referenceCode"] = "Mã tham chiếu ngân hàng",
        ["dueSoonSent"] = "Số email sắp đến hạn",
        ["overdueSent"] = "Số email quá hạn",
        ["skippedDisabledOrDuplicate"] = "Bỏ qua (đã nhắc / tắt)",
        ["failed"] = "Số email gửi lỗi",
        ["permissionIds"] = "Danh sách mã quyền",
        ["effect"] = "Hiệu lực quyền"
    };

    public static string ActionLabel(string? action) =>
        string.IsNullOrWhiteSpace(action)
            ? "Thao tác hệ thống"
            : ActionLabels.GetValueOrDefault(action.Trim(), action);

    public static string EntityLabel(string? entityType) =>
        string.IsNullOrWhiteSpace(entityType)
            ? "Dữ liệu"
            : EntityLabels.GetValueOrDefault(entityType.Trim(), entityType);

    public static IReadOnlyList<ReadableAuditField> ParseFields(string? json, string? entityType)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return [new("Nội dung", json)];

            var list = new List<ReadableAuditField>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Null) continue;
                var label = FieldLabels.GetValueOrDefault(prop.Name, prop.Name);
                var val = FormatValue(prop.Name, prop.Value, entityType);
                list.Add(new ReadableAuditField(label, val));
            }
            return list;
        }
        catch
        {
            return [new("Chi tiết", json)];
        }
    }

    private static string FormatValue(string fieldName, JsonElement value, string? entityType)
    {
        if (value.ValueKind == JsonValueKind.True)
            return fieldName.Equals("isActive", StringComparison.OrdinalIgnoreCase) ? "Đang hoạt động" : "Có";
        if (value.ValueKind == JsonValueKind.False)
            return fieldName.Equals("isActive", StringComparison.OrdinalIgnoreCase) ? "Đã bị khóa" : "Không";

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (fieldName.Equals("status", StringComparison.OrdinalIgnoreCase) && value.TryGetInt32(out var statusInt))
            {
                if (string.Equals(entityType, "Fine", StringComparison.OrdinalIgnoreCase)
                    && Enum.IsDefined(typeof(FineStatus), statusInt))
                    return ((FineStatus)statusInt).ToVietnamese();
                if (string.Equals(entityType, "Book", StringComparison.OrdinalIgnoreCase)
                    && Enum.IsDefined(typeof(BookStatus), statusInt))
                    return ((BookStatus)statusInt).ToVietnamese();
                if (string.Equals(entityType, "Employee", StringComparison.OrdinalIgnoreCase)
                    && Enum.IsDefined(typeof(EmploymentStatus), statusInt))
                    return ((EmploymentStatus)statusInt).ToVietnamese();
            }
            if (fieldName.Equals("type", StringComparison.OrdinalIgnoreCase) && value.TryGetInt32(out var typeInt))
            {
                if (string.Equals(entityType, "Book", StringComparison.OrdinalIgnoreCase)
                    && Enum.IsDefined(typeof(BookSuspensionType), typeInt))
                    return ((BookSuspensionType)typeInt).ToVietnamese();
                if (string.Equals(entityType, "Reader", StringComparison.OrdinalIgnoreCase)
                    && Enum.IsDefined(typeof(ReaderType), typeInt))
                    return ((ReaderType)typeInt).ToVietnamese();
            }
            if (fieldName.Equals("commentLockMode", StringComparison.OrdinalIgnoreCase)
                && value.TryGetInt32(out var lockInt)
                && Enum.IsDefined(typeof(CommentLockMode), lockInt))
                return ((CommentLockMode)lockInt).ToVietnamese();

            if (fieldName is "paidAmount" or "pendingTransferAmount" or "amount" or "price" or "lateFeePerDay"
                && value.TryGetDecimal(out var money))
                return $"{money.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"))}đ";

            if (fieldName is "maxExtensionDays" or "borrowPeriodDays" or "pickupWindowDays")
                return $"{value.GetRawText()} ngày";

            if (fieldName is "maxBorrowBooks" or "totalQuantity" or "availableQuantity"
                or "actualTotalQuantity" or "availableQuantityAfterInspection")
                return $"{value.GetRawText()} cuốn";

            return value.GetRawText();
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var count = value.GetArrayLength();
            return $"{count} mục";
        }

        var str = value.GetString() ?? "";
        if (DateTimeOffset.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
            && str.Contains('T'))
            return dto.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
        if (DateOnly.TryParseExact(str, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d.ToString("dd/MM/yyyy");
        return str;
    }
}
