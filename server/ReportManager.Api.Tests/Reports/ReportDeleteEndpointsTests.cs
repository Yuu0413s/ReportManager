using System.Net;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public sealed class ReportDeleteEndpointsTests : IDisposable
{
    // この設定が無いと "WithoutEstimate" のような文字列を enum に戻せない
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly DateTime SeededAt = new(2026, 12, 1, 10, 0, 0);

    private readonly RivalCommandInterceptor rivalCommand = new();
    private readonly TestWebApplicationFactory factory;
    private readonly HttpClient client;

    public ReportDeleteEndpointsTests()
    {
        factory = new TestWebApplicationFactory(interceptors: [rivalCommand]);
        client = factory.CreateClient();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    // ---- 消せたとき ----

    [Fact]
    public async Task 報告書を消すと204で本文が無く行とファイルの両方が消える()
    {
        var seeded = await SeedReportAsync(hasFile: true);

        var response = await DeleteAsync(seeded.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Null(await FindReportAsync(seeded.Id));
        Assert.False(StoredFileExists(seeded.StoredFileName));
    }

    [Fact]
    public async Task 報告書を消してもほかの報告書の行とファイルは残る()
    {
        var deleted = await SeedReportAsync(hasFile: true, sequenceNumber: 1);
        var remaining = await SeedReportAsync(hasFile: true, sequenceNumber: 2);

        var response = await DeleteAsync(deleted.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.NotNull(await FindReportAsync(remaining.Id));
        Assert.True(StoredFileExists(remaining.StoredFileName));
    }

    [Fact]
    public async Task 行はあるのにファイルが無い報告書を消すと204で行が消える()
    {
        var seeded = await SeedReportAsync(hasFile: false);

        var response = await DeleteAsync(seeded.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await FindReportAsync(seeded.Id));
    }

    // Windows でほかの処理がファイルを開いているときなど。行を消せば一覧にもダウンロードにも出ないので、利用者に見える結果は正しい
    [Fact]
    public async Task ファイルが消せないときも204で行は消えファイルは残る()
    {
        var seeded = await SeedReportAsync(hasFile: true);
        using var fileLock = LockReportFilesDirectory(seeded.StoredFileName);

        var response = await DeleteAsync(seeded.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await FindReportAsync(seeded.Id));
        Assert.True(StoredFileExists(seeded.StoredFileName));
    }

    // ---- 消したあと ----

    [Fact]
    public async Task 消した報告書は一覧に出ない()
    {
        var deleted = await SeedReportAsync(hasFile: true, sequenceNumber: 1);
        var remaining = await SeedReportAsync(hasFile: true, sequenceNumber: 2);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(deleted.Id)).StatusCode);

        var reports = await FetchReportsAsync();
        // 空振りを防ぐため、残した報告書が一覧に出ることも確かめる
        Assert.Equal([remaining.Id], reports.Select(report => report.Id));
    }

    [Fact]
    public async Task 消した報告書のファイルを取ると404でerrorがReportNotFoundになる()
    {
        var seeded = await SeedReportAsync(hasFile: true);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(seeded.Id)).StatusCode);
        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        await AssertProblemAsync(HttpStatusCode.NotFound, response, expectedErrorCode: "ReportNotFound");
    }

    [Fact]
    public async Task その施設の最後の報告書を消すと施設名の一覧から消える()
    {
        var deleted = await SeedReportAsync(hasFile: true, facilityName: "A病院");
        await SeedReportAsync(hasFile: true, facilityName: "B病院");

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(deleted.Id)).StatusCode);

        Assert.Equal(["B病院"], await FetchFacilitiesAsync());
    }

    [Fact]
    public async Task 同じ施設にほかの報告書が残っていると消しても施設名の一覧に残る()
    {
        var deleted = await SeedReportAsync(hasFile: true, facilityName: "A病院", sequenceNumber: 1);
        await SeedReportAsync(hasFile: true, facilityName: "A病院", sequenceNumber: 2);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(deleted.Id)).StatusCode);

        Assert.Equal(["A病院"], await FetchFacilitiesAsync());
    }

    // ---- 見つからないとき ----

    [Fact]
    public async Task 無いIDを消すと404をProblemDetailsで返しerrorがReportNotFoundになり行もファイルも変わらない()
    {
        var seeded = await SeedReportAsync(hasFile: true);

        var response = await DeleteAsync(9999);

        await AssertProblemAsync(HttpStatusCode.NotFound, response, expectedErrorCode: "ReportNotFound");
        Assert.NotNull(await FindReportAsync(seeded.Id));
        Assert.True(StoredFileExists(seeded.StoredFileName));
    }

    // ---- よそのサイトからの送信 ----

    // テストのクライアントは http://localhost に送るので、自分の画面からの送信の Origin は http://localhost になる
    [Theory]
    [InlineData("http://evil.example")] // 別のサイト
    [InlineData("http://localhost:5173")] // ホストは同じでもポートが違う
    [InlineData("null")] // 外部のページが、送り元を隠して送ったとき
    public async Task 自分の画面以外のOriginから消すと403をProblemDetailsで返し行もファイルも残る(string origin)
    {
        var seeded = await SeedReportAsync(hasFile: true);

        var response = await DeleteAsync(seeded.Id, origin: origin);

        await AssertProblemAsync(HttpStatusCode.Forbidden, response);
        Assert.NotNull(await FindReportAsync(seeded.Id));
        Assert.True(StoredFileExists(seeded.StoredFileName));
    }

    [Theory]
    [InlineData("http://localhost")] // 自分の画面
    [InlineData(null)] // Origin が無い送信（curl など、ブラウザ以外）
    public async Task 自分の画面のOriginからとOriginの無い送信は204で消える(string? origin)
    {
        var seeded = await SeedReportAsync(hasFile: true);

        var response = await DeleteAsync(seeded.Id, origin: origin);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await FindReportAsync(seeded.Id));
    }

    // ---- もう1人の差し替えが割り込んだとき ----

    // 保存名を条件に入れずに消すと、行は消えるが、消すファイルを古い保存名で取り違え、差し替えたあとのファイルがどの行からも指されずに残る
    [Fact]
    public async Task 消す直前にもう1人が差し替えると読み直して差し替えたあとの行とファイルを消す()
    {
        // 最初の保存名のファイルは置かない（もう1人の差し替えが消したあとの状態）
        var seeded = await SeedReportAsync(hasFile: false);
        var replacedStoredFileName = $"{Guid.NewGuid():N}.docx";
        await PlaceStoredFileAsync(replacedStoredFileName);
        rivalCommand.Arm(
            "DELETE FROM \"Reports\"",
            $"""UPDATE "Reports" SET "StoredFileName" = '{replacedStoredFileName}' WHERE "Id" = {seeded.Id}""",
            times: 1);

        var response = await DeleteAsync(seeded.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, rivalCommand.InterruptedCount);
        Assert.Null(await FindReportAsync(seeded.Id));
        Assert.False(StoredFileExists(replacedStoredFileName));
    }

    [Fact]
    public async Task 消すたびにもう1人が差し替え続けると3回でやめて500になり行は残る()
    {
        var seeded = await SeedReportAsync(hasFile: true);
        rivalCommand.Arm(
            "DELETE FROM \"Reports\"",
            $"""UPDATE "Reports" SET "StoredFileName" = 'x' || "StoredFileName" WHERE "Id" = {seeded.Id}""",
            times: int.MaxValue);

        var response = await DeleteAsync(seeded.Id);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(3, rivalCommand.InterruptedCount);
        // 割り込むのは DELETE の直前だけなので、ここで DB を読んでも割り込みは動かない
        Assert.NotNull(await FindReportAsync(seeded.Id));
    }

    // ---- 補助 ----

    private async Task<HttpResponseMessage> DeleteAsync(int reportId, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/reports/{reportId}");
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }
        return await client.SendAsync(request);
    }

    private static async Task AssertProblemAsync(
        HttpStatusCode expectedStatusCode,
        HttpResponseMessage response,
        string? expectedErrorCode = null)
    {
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        if (expectedErrorCode is null)
        {
            return;
        }
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedErrorCode, json.RootElement.GetProperty("error").GetString());
    }

    private async Task<Report> SeedReportAsync(bool hasFile, string facilityName = "A病院", int sequenceNumber = 0)
    {
        var storedFileName = $"{Guid.NewGuid():N}.docx";
        if (hasFile)
        {
            await PlaceStoredFileAsync(storedFileName);
        }

        var report = new Report
        {
            FacilityName = facilityName,
            WorkDate = new DateOnly(2026, 12, 16),
            SequenceNumber = sequenceNumber,
            OriginalFileName = $"作業報告書_{facilityName}_20261216-{sequenceNumber}.docx",
            StoredFileName = storedFileName,
            CreatedAt = SeededAt,
            UpdatedAt = SeededAt,
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Reports.Add(report);
        await db.SaveChangesAsync();
        return report;
    }

    private async Task PlaceStoredFileAsync(string storedFileName)
    {
        // 保存先のフォルダは ReportFileStorage を初めて使うときに作られるので、テストで先に置くときは自分で作る
        Directory.CreateDirectory(factory.ReportFilesDirectory);
        await File.WriteAllBytesAsync(Path.Combine(factory.ReportFilesDirectory, storedFileName), Encoding.UTF8.GetBytes("報告書の中身"));
    }

    private async Task<Report?> FindReportAsync(int reportId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Reports.AsNoTracking().SingleOrDefaultAsync(report => report.Id == reportId);
    }

    private bool StoredFileExists(string storedFileName) =>
        File.Exists(Path.Combine(factory.ReportFilesDirectory, storedFileName));

    private async Task<List<ReportResponse>> FetchReportsAsync()
    {
        var response = await client.GetAsync("/api/reports");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<ReportResponse>>(JsonOptions))!;
    }

    private async Task<List<string>> FetchFacilitiesAsync()
    {
        var response = await client.GetAsync("/api/facilities");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<string>>())!;
    }

    // 報告書のファイルを消せない状態にする。戻り値を Dispose すると元に戻る（戻さないと TestWebApplicationFactory.Dispose がフォルダを消せない）。
    // Windows は開いているファイルを消せないので、ほかと分け合わずに開いたままにする。
    // macOS・Linux は開いていても消せるので、代わりにフォルダから書き込みの権限を外す（ファイルを消すにはフォルダへの書き込みの権限が要る）
    private IDisposable LockReportFilesDirectory(string storedFileName)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(
                Path.Combine(factory.ReportFilesDirectory, storedFileName),
                FileMode.Open,
                FileAccess.Read,
                FileShare.None);
        }

        var directory = factory.ReportFilesDirectory;
        var probeFilePath = Path.Combine(directory, "probe.tmp");
        File.WriteAllBytes(probeFilePath, [1]);
        var originalMode = File.GetUnixFileMode(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var directoryLock = new UnixFileModeRestorer(directory, originalMode);
        try
        {
            // root で動くと権限を無視して消せてしまい、このテストが空振りで通る。報告書のファイルではなく捨てファイルで、消せないことを先に確かめる
            Assert.ThrowsAny<UnauthorizedAccessException>(() => File.Delete(probeFilePath));
        }
        catch
        {
            directoryLock.Dispose();
            throw;
        }
        return directoryLock;
    }

    [UnsupportedOSPlatform("windows")]
    private sealed class UnixFileModeRestorer(string path, UnixFileMode originalMode) : IDisposable
    {
        public void Dispose() => File.SetUnixFileMode(path, originalMode);
    }
}