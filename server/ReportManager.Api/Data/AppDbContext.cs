using Microsoft.EntityFrameworkCore;

using ReportManager.Api.Reports;

namespace ReportManager.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Report> Reports => Set<Report>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Report>(entity =>
        {
            entity.HasIndex(report => new { report.FacilityName, report.WorkDate, report.SequenceNumber })
                .IsUnique();

            entity.Property(report => report.BillingInstruction)
                .HasConversion<string>();

            // SQLite は varchar(5000) のような長さの指定を守らないので、備考の上限は CHECK 制約で守る
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("CK_Reports_Note_Length", "length(\"Note\") <= 5000");
                table.HasCheckConstraint("CK_Reports_Amount_NonNegative", "\"Amount\" >= 0");
                table.HasCheckConstraint(
                    "CK_Reports_BillingInstruction",
                    "\"BillingInstruction\" IN ('NoBilling', 'WithEstimate', 'WithoutEstimate')");
            });
        });
    }
}