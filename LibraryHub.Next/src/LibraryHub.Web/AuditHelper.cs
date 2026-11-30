using System.Security.Claims;
using System.Text.Json;
using LibraryHub.Domain;
using LibraryHub.Infrastructure;

namespace LibraryHub.Web;

public static class AuditHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Add(
        LibraryDbContext db,
        HttpContext http,
        string action,
        string entityType,
        object? entityId,
        string summary,
        object? before = null,
        object? after = null)
    {
        var user = http.User;
        var accountId = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed)
            ? parsed
            : Guid.Empty;
        var actorName = user.FindFirstValue(ClaimTypes.Email)
            ?? user.Identity?.Name
            ?? "Hệ thống";
        var ip = http.Connection.RemoteIpAddress?.ToString();

        db.AuditLogs.Add(new AuditLog
        {
            ActorAccountId = accountId,
            ActorName = Truncate(actorName, 160),
            Action = Truncate(action, 80),
            EntityType = Truncate(entityType, 60),
            EntityId = entityId is null ? null : Truncate(Convert.ToString(entityId) ?? "", 64),
            Summary = Truncate(summary, 500),
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before, JsonOptions),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after, JsonOptions),
            IpAddress = ip is null ? null : Truncate(ip, 64)
        });
    }

    public static void AddSystem(
        LibraryDbContext db,
        string actorName,
        string action,
        string entityType,
        object? entityId,
        string summary,
        object? before = null,
        object? after = null,
        string? ipAddress = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            ActorAccountId = Guid.Empty,
            ActorName = Truncate(string.IsNullOrWhiteSpace(actorName) ? "Hệ thống" : actorName.Trim(), 160),
            Action = Truncate(action, 80),
            EntityType = Truncate(entityType, 60),
            EntityId = entityId is null ? null : Truncate(Convert.ToString(entityId) ?? "", 64),
            Summary = Truncate(summary, 500),
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before, JsonOptions),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after, JsonOptions),
            IpAddress = string.IsNullOrWhiteSpace(ipAddress) ? null : Truncate(ipAddress.Trim(), 64)
        });
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
