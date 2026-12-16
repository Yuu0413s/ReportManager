using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Data;

// 制約の違反は、例外の型だけでなくメッセージの制約の名前まで確かめる。
// SQLite は NOT NULL の違反も CHECK 制約の違反も同じエラー番号 19 にするので、
// 型だけだと、書き忘れた列の NOT NULL の違反でも通ってしまうため
public sealed class ReportsTableTests : IDisposable
{
    private static readonly DateOnly WorkDate = new(2026, 12, 16);

    private readonly TestWebApplicationFactory factory = new();
    private readonly IServiceScope scope;
    private readonly AppDbContext db;

    public ReportsTableTests()
    {
        // AppDbContext は処理ごとに作り直すサービスなので、スコープを作ってから取り出す
        scope = factory.Services.CreateScope();
        db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    }

    public void Dispose()
    {
        scope.Dispose();
        factory.Dispose();
    }

    // ---- ユニーク制約（施設名・作業日・連番） ----

    [Fact]
    public async Task 施設名と作業日と連番がすべて同じ行は保存できない()
    {
        db.Reports.Add(BuildReport("A病院", WorkDate, sequenceNumber: 2));
        await db.SaveChangesAsync();

        db.Reports.Add(BuildReport("A病院", WorkDate, sequenceNumber: 2));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Contains("UNIQUE constraint failed", exception.InnerException!.Message);
    }

    [Fact]
    public async Task 連番が0どうしで施設名と作業日が同じ行は保存できない()
    {
        db.Reports.Add(BuildReport("A病院", WorkDate));
        await db.SaveChangesAsync();

        db.Reports.Add(BuildReport("A病院", WorkDate));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Contains("UNIQUE constraint failed", exception.InnerException!.Message);
    }

    [Fact]
    public async Task 施設名と作業日が同じでも連番が違えば保存できる()
    {
        db.Reports.Add(BuildReport("A病院", WorkDate, sequenceNumber: 1));
        db.Reports.Add(BuildReport("A病院", WorkDate, sequenceNumber: 2));
        await db.SaveChangesAsync();

        Assert.Equal(2, await db.Reports.CountAsync());
    }

    // ---- 備考の文字数（CK_Reports_Note_Length） ----

    [Fact]
    public async Task 備考が5000文字なら保存できる()
    {
        var report = BuildReport("A病院", WorkDate);
        report.Note = new string('あ', 5000);
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Reports.CountAsync());
    }

    [Fact]
    public async Task 備考が5001文字なら保存できない()
    {
        var report = BuildReport("A病院", WorkDate);
        report.Note = new string('あ', 5001);
        db.Reports.Add(report);
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Contains("CK_Reports_Note_Length", exception.InnerException!.Message);
    }

    // ---- 金額（CK_Reports_Amount_NonNegative） ----

    [Fact]
    public async Task 金額が0なら保存できる()
    {
        var report = BuildReport("A病院", WorkDate);
        report.Amount = 0;
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Reports.CountAsync());
    }

    [Fact]
    public async Task 金額がマイナス1なら保存できない()
    {
        var report = BuildReport("A病院", WorkDate);
        report.Amount = -1;
        db.Reports.Add(report);
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Contains("CK_Reports_Amount_NonNegative", exception.InnerException!.Message);
    }

    // ---- 空（null）を許す項目 ----

    [Fact]
    public async Task 指示と備考と金額が空でも保存できる()
    {
        var report = BuildReport("A病院", WorkDate);
        report.BillingInstruction = null;
        report.Note = null;
        report.Amount = null;
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Reports.CountAsync());
    }

    // ---- 指示（CK_Reports_BillingInstruction） ----

    [Fact]
    public async Task 指示に選択肢以外の文字列は保存できない()
    {
        // enum では選択肢以外の値を表せないので、SQL で直接入れる。
        // NOT NULL の違反と取り違えないよう、NOT NULL の列はすべて書く
        var exception = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Reports"
                ("FacilityName", "WorkDate", "SequenceNumber", "OriginalFileName", "StoredFileName",
                 "BillingInstruction", "IsUrgent", "IsBilled", "CreatedAt", "UpdatedAt")
            VALUES
                ('A病院', '2026-12-16', 0, '作業報告書_A病院_20261216.docx', 'stored.docx',
                 'Urgent', 0, 0, '2026-12-16 10:00:00', '2026-12-16 10:00:00')
            """));

        Assert.Contains("CK_Reports_BillingInstruction", exception.Message);
    }

    // ---- 保存される形 ----

    [Fact]
    public async Task 指示はNoBillingのような文字列で保存される()
    {
        var report = BuildReport("A病院", WorkDate);
        report.BillingInstruction = BillingInstruction.NoBilling;
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        Assert.Equal("NoBilling", await ReadSingleValueAsync("SELECT \"BillingInstruction\" FROM \"Reports\""));
    }

    [Fact]
    public async Task 作業日は2026_12_16の形の文字列で保存される()
    {
        db.Reports.Add(BuildReport("A病院", WorkDate));
        await db.SaveChangesAsync();

        Assert.Equal("2026-12-16", await ReadSingleValueAsync("SELECT \"WorkDate\" FROM \"Reports\""));
    }

    private async Task<object?> ReadSingleValueAsync(string sql)
    {
        await using var command = factory.Connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static Report BuildReport(string facilityName, DateOnly workDate, int sequenceNumber = 0) => new()
    {
        FacilityName = facilityName,
        WorkDate = workDate,
        SequenceNumber = sequenceNumber,
        OriginalFileName = $"作業報告書_{facilityName}_{workDate:yyyyMMdd}.docx",
        StoredFileName = $"{Guid.NewGuid()}.docx",
    };
}