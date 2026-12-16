using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.DependencyInjection;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public sealed class ReportEndpointsTests : IDisposable
{
    // この設定が無いと "WithEstimate" のような文字列を enum に戻せない
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly DateOnly Day15 = new(2026, 12, 15);
    private static readonly DateOnly Day16 = new(2026, 12, 16);
    private static readonly DateOnly Day17 = new(2026, 12, 17);

    private readonly TestWebApplicationFactory factory = new();
    private readonly HttpClient client;

    public ReportEndpointsTests()
    {
        client = factory.CreateClient();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    // ==== A1: GET /api/reports ====

    [Fact]
    public async Task 報告書が無いとき一覧は空の配列を返す()
    {
        var response = await client.GetAsync("/api/reports");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, json.RootElement.ValueKind);
        Assert.Equal(0, json.RootElement.GetArrayLength());
    }

    // ---- 並び順 ----

    [Fact]
    public async Task sortを省略すると作業日の新しい順に返す()
    {
        // 入れた順と期待する順が偶然一致しないよう、日付をばらばらに入れる
        await SaveReportsAsync(
            BuildReport("A病院", Day15),
            BuildReport("A病院", Day17),
            BuildReport("A病院", Day16));

        var reports = await FetchReportsAsync("/api/reports");

        Assert.Equal([Day17, Day16, Day15], reports.Select(report => report.WorkDate));
    }

    [Fact]
    public async Task sortがnewestなら作業日の新しい順に返す()
    {
        await SaveReportsAsync(
            BuildReport("A病院", Day15),
            BuildReport("A病院", Day17),
            BuildReport("A病院", Day16));

        var reports = await FetchReportsAsync("/api/reports?sort=newest");

        Assert.Equal([Day17, Day16, Day15], reports.Select(report => report.WorkDate));
    }

    [Fact]
    public async Task sortがoldestなら作業日の古い順に返す()
    {
        await SaveReportsAsync(
            BuildReport("A病院", Day16),
            BuildReport("A病院", Day17),
            BuildReport("A病院", Day15));

        var reports = await FetchReportsAsync("/api/reports?sort=oldest");

        Assert.Equal([Day15, Day16, Day17], reports.Select(report => report.WorkDate));
    }

    [Theory]
    [InlineData("newest")]
    [InlineData("oldest")]
    public async Task 同じ作業日の中は並び順に関係なく施設名の順で連番の小さい順に並ぶ(string sort)
    {
        await SaveReportsAsync(
            BuildReport("B病院", Day16),
            BuildReport("A病院", Day16, sequenceNumber: 2),
            BuildReport("A病院", Day16, sequenceNumber: 1));

        var reports = await FetchReportsAsync($"/api/reports?sort={sort}");

        Assert.Equal(
            [("A病院", 1), ("A病院", 2), ("B病院", 0)],
            reports.Select(report => (report.FacilityName, report.SequenceNumber)));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("Oldest")] // 大文字違いも受け付けない
    [InlineData("1")] // enum で受けると数字が通ってしまう形
    public async Task sortにnewestとoldest以外を渡すと400をProblemDetailsで返す(string sort)
    {
        var response = await client.GetAsync($"/api/reports?sort={sort}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    // ---- 施設の絞り込み ----

    [Fact]
    public async Task facilityに施設名を渡すとその施設の報告書だけを返す()
    {
        await SaveReportsAsync(
            BuildReport("A病院", Day15),
            BuildReport("B病院", Day16),
            BuildReport("A病院", Day17));

        var reports = await FetchReportsAsync($"/api/reports?facility={Uri.EscapeDataString("A病院")}");

        Assert.Equal([Day17, Day15], reports.Select(report => report.WorkDate));
        Assert.All(reports, report => Assert.Equal("A病院", report.FacilityName));
    }

    [Fact]
    public async Task facilityに登録されていない施設名を渡すと空の配列を返す()
    {
        await SaveReportsAsync(BuildReport("A病院", Day16));

        var reports = await FetchReportsAsync($"/api/reports?facility={Uri.EscapeDataString("C病院")}");

        Assert.Empty(reports);
    }

    [Fact]
    public async Task facilityを空にするとすべての施設の報告書を返す()
    {
        await SaveReportsAsync(
            BuildReport("A病院", Day15),
            BuildReport("B病院", Day16));

        var reports = await FetchReportsAsync("/api/reports?facility=");

        Assert.Equal(["B病院", "A病院"], reports.Select(report => report.FacilityName));
    }

    // ---- 1件の JSON の形 ----

    [Fact]
    public async Task 一覧の1件は決めた項目の値をJSONで返し作業日と指示は文字列になる()
    {
        var report = BuildReport("A病院", Day16, sequenceNumber: 2);
        report.BillingInstruction = BillingInstruction.WithEstimate;
        report.Note = "備考です";
        report.Amount = 12000;
        report.IsUrgent = true;
        report.IsBilled = false;
        await SaveReportsAsync(report);

        using var json = await FetchReportsJsonAsync();
        var item = json.RootElement[0];

        Assert.Equal(JsonValueKind.Number, item.GetProperty("id").ValueKind);
        Assert.Equal("A病院", item.GetProperty("facilityName").GetString());
        Assert.Equal("2026-12-16", item.GetProperty("workDate").GetString());
        Assert.Equal(2, item.GetProperty("sequenceNumber").GetInt32());
        Assert.Equal("WithEstimate", item.GetProperty("billingInstruction").GetString());
        Assert.Equal("備考です", item.GetProperty("note").GetString());
        Assert.Equal(12000, item.GetProperty("amount").GetInt32());
        Assert.True(item.GetProperty("isUrgent").GetBoolean());
        Assert.False(item.GetProperty("isBilled").GetBoolean());
    }

    [Fact]
    public async Task 指示が未選択の報告書はbillingInstructionをnullで返す()
    {
        await SaveReportsAsync(BuildReport("A病院", Day16));

        using var json = await FetchReportsJsonAsync();

        Assert.Equal(JsonValueKind.Null, json.RootElement[0].GetProperty("billingInstruction").ValueKind);
    }

    [Fact]
    public async Task 一覧の1件は決めた項目だけを持ちstoredFileNameを含まない()
    {
        await SaveReportsAsync(BuildReport("A病院", Day16));

        using var json = await FetchReportsJsonAsync();
        var propertyNames = json.RootElement[0].EnumerateObject().Select(property => property.Name).Order();

        Assert.Equal(
            ["amount", "billingInstruction", "facilityName", "id", "isBilled", "isUrgent", "note", "sequenceNumber", "workDate"],
            propertyNames);
    }

    // ==== A2: GET /api/facilities ====

    [Fact]
    public async Task 報告書が無いとき施設名の一覧は空の配列を返す()
    {
        var facilities = await FetchFacilitiesAsync();

        Assert.Empty(facilities);
    }

    [Fact]
    public async Task 同じ施設の報告書が複数あっても施設名を1回だけ返す()
    {
        await SaveReportsAsync(
            BuildReport("A病院", Day15),
            BuildReport("A病院", Day16),
            BuildReport("A病院", Day16, sequenceNumber: 1));

        var facilities = await FetchFacilitiesAsync();

        Assert.Equal(["A病院"], facilities);
    }

    // このテストは、ListFacilities の OrderBy を消しても通ってしまう。
    // ユニーク制約のインデックスの先頭の列が FacilityName なので、SQLite は DISTINCT をこのインデックスの順に読んで答え、
    // ORDER BY が無くても施設名の順になるため。SQLite は ORDER BY の無い順を約束していないので、OrderBy は消さない。
    // 生成された SQL の文字列で ORDER BY を確かめる形は、内部の形を確かめることになるので採らなかった
    [Fact]
    public async Task 施設名の一覧は施設名の順に並べて返す()
    {
        await SaveReportsAsync(
            BuildReport("さくら病院", Day15),
            BuildReport("B病院", Day16),
            BuildReport("A病院", Day17));

        var facilities = await FetchFacilitiesAsync();

        // 文字コードの順なので、英字がひらがなより前に来る
        Assert.Equal(["A病院", "B病院", "さくら病院"], facilities);
    }

    private async Task SaveReportsAsync(params Report[] reports)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Reports.AddRange(reports);
        await db.SaveChangesAsync();
    }

    private async Task<List<ReportResponse>> FetchReportsAsync(string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<ReportResponse>>(JsonOptions))!;
    }

    private async Task<JsonDocument> FetchReportsJsonAsync()
    {
        var response = await client.GetAsync("/api/reports");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private async Task<List<string>> FetchFacilitiesAsync()
    {
        var response = await client.GetAsync("/api/facilities");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<string>>())!;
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