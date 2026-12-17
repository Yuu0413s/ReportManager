using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public sealed class ReportDownloadEndpointsTests : IDisposable
{
    private const string WordContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    private static readonly DateTime SeededAt = new(2026, 12, 1, 10, 0, 0);

    private readonly RivalCommandInterceptor rivalCommand = new();
    private readonly TestWebApplicationFactory factory;
    private readonly HttpClient client;

    public ReportDownloadEndpointsTests()
    {
        factory = new TestWebApplicationFactory(interceptors: [rivalCommand]);
        client = factory.CreateClient();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    // ---- 取れたとき ----

    [Fact]
    public async Task 報告書のファイルを取ると200で保存した中身とWordのContentTypeを返す()
    {
        var seeded = await SeedReportAsync(fileContent: ContentOf("報告書の中身"));

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(WordContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(ContentOf("報告書の中身"), await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task 報告書のファイルを取るとContentDispositionがattachmentで日本語の元のファイル名がFileNameStarに入る()
    {
        var seeded = await SeedReportAsync(fileContent: ContentOf("報告書の中身"));

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contentDisposition = response.Content.Headers.ContentDisposition;
        Assert.NotNull(contentDisposition);
        Assert.Equal("attachment", contentDisposition.DispositionType);
        Assert.Equal("作業報告書_A病院_20261216.docx", contentDisposition.FileNameStar);
    }

    [Fact]
    public async Task 全角の施設名や大文字の拡張子で上げた報告書は受け取ったときの名前のままダウンロードされる()
    {
        var seeded = await SeedReportAsync(
            fileContent: ContentOf("報告書の中身"),
            originalFileName: "作業報告書_Ａ病院_20261216.DOCX");

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("作業報告書_Ａ病院_20261216.DOCX", response.Content.Headers.ContentDisposition?.FileNameStar);
    }

    [Fact]
    public async Task 報告書のファイルを取るとCacheControlがnostoreになる()
    {
        var seeded = await SeedReportAsync(fileContent: ContentOf("報告書の中身"));

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    // ---- 見つからないとき ----

    [Fact]
    public async Task 無いIDのファイルを取ると404をProblemDetailsで返しerrorがReportNotFoundになる()
    {
        var response = await client.GetAsync("/api/reports/9999/file");

        await AssertNotFoundProblemAsync("ReportNotFound", response);
    }

    [Fact]
    public async Task 行はあるのにファイルが無いと404をProblemDetailsで返しerrorがFileNotFoundになる()
    {
        var seeded = await SeedReportAsync(fileContent: null);

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        await AssertNotFoundProblemAsync("FileNotFound", response);
    }

    // ---- もう1人の差し替えが割り込んだとき ----

    // 差し替えは「行の保存名を変える → 古いファイルを消す」の順に動くので、古い保存名を読んだ直後に差し替えが終わると古いファイルはもう無い
    [Fact]
    public async Task 読んだ保存名のファイルが無くその間にもう1人が差し替えていると読み直して差し替えたあとのファイルを返す()
    {
        // 最初の保存名のファイルは置かない（もう1人の差し替えが消したあとの状態）
        var seeded = await SeedReportAsync(fileContent: null);
        var replacedStoredFileName = $"{Guid.NewGuid():N}.docx";
        await PlaceStoredFileAsync(replacedStoredFileName, ContentOf("差し替えたあと"));
        // 1回目の読み取りは見送り、2回目の読み取りの直前に保存名を変える
        rivalCommand.Arm(
            "SELECT",
            $"""UPDATE "Reports" SET "StoredFileName" = '{replacedStoredFileName}' WHERE "Id" = {seeded.Id}""",
            times: 1,
            skipCount: 1);

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, rivalCommand.InterruptedCount);
        Assert.Equal(ContentOf("差し替えたあと"), await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task 読み直すたびに保存名が変わり続けると3回でやめて500になる()
    {
        var seeded = await SeedReportAsync(fileContent: null);
        rivalCommand.Arm(
            "SELECT",
            $"""UPDATE "Reports" SET "StoredFileName" = 'x' || "StoredFileName" WHERE "Id" = {seeded.Id}""",
            times: int.MaxValue);

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        // 割り込みは解除されないので、ここで DB を読まない（読むとその SELECT の前にも割り込みが動く）
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(3, rivalCommand.InterruptedCount);
    }

    // ---- 開く権限が無いとき ----

    // 古い Windows では、消し終わっていないファイル（ほかの人が開いたまま消したもの）を開くと、無いではなく権限が無いと返る。
    // 差し替えの直後に古い保存名を開くと、この形で失敗することがある
    [Fact]
    public async Task 開く権限が無くその間にもう1人が差し替えていると読み直して差し替えたあとのファイルを返す()
    {
        var seeded = await SeedReportAsync(fileContent: null);
        PlaceUnreadableStoredFile(seeded.StoredFileName);
        var replacedStoredFileName = $"{Guid.NewGuid():N}.docx";
        await PlaceStoredFileAsync(replacedStoredFileName, ContentOf("差し替えたあと"));
        rivalCommand.Arm(
            "SELECT",
            $"""UPDATE "Reports" SET "StoredFileName" = '{replacedStoredFileName}' WHERE "Id" = {seeded.Id}""",
            times: 1,
            skipCount: 1);

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, rivalCommand.InterruptedCount);
        Assert.Equal(ContentOf("差し替えたあと"), await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task 読み直しても同じ保存名のファイルを開く権限が無いと500になる()
    {
        var seeded = await SeedReportAsync(fileContent: null);
        PlaceUnreadableStoredFile(seeded.StoredFileName);

        var response = await client.GetAsync($"/api/reports/{seeded.Id}/file");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    // ---- 補助 ----

    private static byte[] ContentOf(string text) => Encoding.UTF8.GetBytes(text);

    private static async Task AssertNotFoundProblemAsync(string expectedErrorCode, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedErrorCode, json.RootElement.GetProperty("error").GetString());
    }

    // fileContent が null のときは、行だけを作りファイルは置かない
    private async Task<Report> SeedReportAsync(
        byte[]? fileContent,
        string originalFileName = "作業報告書_A病院_20261216.docx")
    {
        var storedFileName = $"{Guid.NewGuid():N}.docx";
        if (fileContent is not null)
        {
            await PlaceStoredFileAsync(storedFileName, fileContent);
        }

        var report = new Report
        {
            FacilityName = "A病院",
            WorkDate = new DateOnly(2026, 12, 16),
            SequenceNumber = 0,
            OriginalFileName = originalFileName,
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

    // 保存名と同じ名前のフォルダを置く。フォルダをファイルとして開くと、Windows でも macOS・Linux でも UnauthorizedAccessException になる。
    // ファイルの権限を外す方法は、root で動くと権限を無視して開けてしまうので使わない
    private void PlaceUnreadableStoredFile(string storedFileName)
    {
        var path = Path.Combine(factory.ReportFilesDirectory, storedFileName);
        Directory.CreateDirectory(path);
        // 開けてしまうとテストが空振りで通るので、開けないことを先に確かめる
        Assert.ThrowsAny<UnauthorizedAccessException>(
            () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete).Dispose());
    }

    private async Task PlaceStoredFileAsync(string storedFileName, byte[] content)
    {
        // 保存先のフォルダは ReportFileStorage を初めて使うときに作られるので、テストで先に置くときは自分で作る
        Directory.CreateDirectory(factory.ReportFilesDirectory);
        await File.WriteAllBytesAsync(Path.Combine(factory.ReportFilesDirectory, storedFileName), content);
    }
}