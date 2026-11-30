using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LibraryHub.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentWebhookAndEmailReminderLogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DueSoonReminderHours",
                table: "SystemSettings",
                type: "int",
                nullable: false,
                defaultValue: 48);

            migrationBuilder.AddColumn<bool>(
                name: "EnableAutoEmailReminders",
                table: "SystemSettings",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "OverdueReminderIntervalDays",
                table: "SystemSettings",
                type: "int",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.CreateTable(
                name: "EmailDispatchLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RecipientEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    RecipientName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    TemplateKind = table.Column<int>(type: "int", nullable: false),
                    BorrowSlipId = table.Column<int>(type: "int", nullable: true),
                    FineId = table.Column<int>(type: "int", nullable: true),
                    DeduplicationKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    BodyPreview = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ErrorMessage = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    SentAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailDispatchLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PaymentWebhookLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Provider = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ExternalTransactionId = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    ReferenceCode = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    AccountNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TransferContent = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    MatchedFineId = table.Column<int>(type: "int", nullable: true),
                    MatchedFineCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentWebhookLogs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmailDispatchLogs_BorrowSlipId",
                table: "EmailDispatchLogs",
                column: "BorrowSlipId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailDispatchLogs_DeduplicationKey",
                table: "EmailDispatchLogs",
                column: "DeduplicationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailDispatchLogs_SentAt",
                table: "EmailDispatchLogs",
                column: "SentAt");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentWebhookLogs_MatchedFineId",
                table: "PaymentWebhookLogs",
                column: "MatchedFineId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentWebhookLogs_ProcessedAt",
                table: "PaymentWebhookLogs",
                column: "ProcessedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentWebhookLogs_Provider_ExternalTransactionId",
                table: "PaymentWebhookLogs",
                columns: new[] { "Provider", "ExternalTransactionId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmailDispatchLogs");

            migrationBuilder.DropTable(
                name: "PaymentWebhookLogs");

            migrationBuilder.DropColumn(
                name: "DueSoonReminderHours",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "EnableAutoEmailReminders",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "OverdueReminderIntervalDays",
                table: "SystemSettings");
        }
    }
}
