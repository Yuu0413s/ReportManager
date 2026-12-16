using System;

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReportManager.Api.Data.Migrations;

/// <inheritdoc />
public partial class _20261216142031_CreateReports : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Reports",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                FacilityName = table.Column<string>(type: "TEXT", nullable: false),
                WorkDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                SequenceNumber = table.Column<int>(type: "INTEGER", nullable: false),
                OriginalFileName = table.Column<string>(type: "TEXT", nullable: false),
                StoredFileName = table.Column<string>(type: "TEXT", nullable: false),
                BillingInstruction = table.Column<string>(type: "TEXT", nullable: true),
                Note = table.Column<string>(type: "TEXT", nullable: true),
                Amount = table.Column<int>(type: "INTEGER", nullable: true),
                IsUrgent = table.Column<bool>(type: "INTEGER", nullable: false),
                IsBilled = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reports", x => x.Id);
                table.CheckConstraint("CK_Reports_Amount_NonNegative", "\"Amount\" >= 0");
                table.CheckConstraint("CK_Reports_BillingInstruction", "\"BillingInstruction\" IN ('NoBilling', 'WithEstimate', 'WithoutEstimate')");
                table.CheckConstraint("CK_Reports_Note_Length", "length(\"Note\") <= 5000");
            });

        migrationBuilder.CreateIndex(
            name: "IX_Reports_FacilityName_WorkDate_SequenceNumber",
            table: "Reports",
            columns: new[] { "FacilityName", "WorkDate", "SequenceNumber" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Reports");
    }
}