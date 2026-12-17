using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public sealed class ReportUploadEndpointsTests : IDisposable
{
    // この設定が無いと "Registered" のような文字列を enum に戻せない
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly DateOnly Day16 = new(2026, 12, 16);

    // TestWebApplicationFactory.Clock の初期値（UTC 2026-12-16 15:00）を日本時間にしたもの
    private static readonly DateTime ClockInJapanTime = new(2026, 12, 17, 0, 0, 0);

    private const string ValidFileName = "作業報告書_A病院_20261216.docx";

    private readonly TestWebApplicationFactory factory = new();
    private readonly HttpClient client;

    public ReportUploadEndpointsTests()
    {
        client = factory.CreateClient();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    // ==== A3: POST /api/reports ====

    // ---- 登録できたとき ----

    [Fact]
    public async Task 形式どおりのファイルを1つ送るとRegisteredと新しい報告書のIDを返し施設名と作業日と連番と元のファイル名の入った行ができる()
    {
        var uploadResponses = await UploadAsync(("作業報告書_A病院_20261216-2.docx", ContentOf("A")));

        var uploadResponse = Assert.Single(uploadResponses);
        Assert.Equal(ReportUploadStatus.Registered, uploadResponse.Status);
        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(report.Id, uploadResponse.ReportId);
        Assert.Equal("A病院", report.FacilityName);
        Assert.Equal(Day16, report.WorkDate);
        Assert.Equal(2, report.SequenceNumber);
        Assert.Equal("作業報告書_A病院_20261216-2.docx", report.OriginalFileName);
    }

    // ほかのテストの「ファイルが増えない」「1つだけ」が、正しいフォルダを見ていることの裏付けにもなる
    [Fact]
    public async Task 登録したファイルは保存先のフォルダにStoredFileNameの名前で送った中身のまま置かれStoredFileNameはフォルダの部分を含まない()
    {
        var content = ContentOf("A");

        await UploadAsync((ValidFileName, content));

        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(Path.GetFileName(report.StoredFileName), report.StoredFileName);
        Assert.Equal([report.StoredFileName], ListStoredFileNames());
        Assert.Equal(content, await ReadStoredFileAsync(report.StoredFileName));
    }

    [Fact]
    public async Task ファイルを2つ登録するとStoredFileNameが重ならない()
    {
        await UploadAsync(
            ("作業報告書_A病院_20261216.docx", ContentOf("A")),
            ("作業報告書_B病院_20261216.docx", ContentOf("B")));

        var storedFileNames = (await LoadReportsAsync()).Select(report => report.StoredFileName).ToList();
        Assert.Equal(2, storedFileNames.Distinct().Count());
        Assert.Equal(storedFileNames.Order(), ListStoredFileNames().Order());
    }

    // 全角の ＼ と ．．は、正規化で \ と .. になる（#2 で分かったこと）。施設名を保存先のパスに使っていれば、フォルダの外に書かれる
    [Fact]
    public async Task 施設名に全角の円記号とピリオドを含むファイルを登録してもファイルは保存先のフォルダの中に1つだけでき施設名は正規化した値になる()
    {
        var uploadResponses = await UploadAsync(("作業報告書_＼．．＼．．＼Windows_20261216.docx", ContentOf("A")));

        Assert.Equal(ReportUploadStatus.Registered, Assert.Single(uploadResponses).Status);
        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(@"\..\..\Windows", report.FacilityName);
        Assert.Equal(
            [Path.Combine(factory.ReportFilesDirectory, report.StoredFileName)],
            Directory.GetFiles(factory.DataDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task 連番の無いファイルと連番1のファイルはどちらもRegisteredになる()
    {
        var uploadResponses = await UploadAsync(
            ("作業報告書_A病院_20261216.docx", ContentOf("A")),
            ("作業報告書_A病院_20261216-1.docx", ContentOf("B")));

        Assert.All(uploadResponses, uploadResponse => Assert.Equal(ReportUploadStatus.Registered, uploadResponse.Status));
        Assert.Equal(2, (await LoadReportsAsync()).Count);
    }

    [Fact]
    public async Task 登録した報告書の作成日時と更新日時は固定したUTCの時刻に9時間を足した日本時間になる()
    {
        await UploadAsync((ValidFileName, ContentOf("A")));

        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(ClockInJapanTime, report.CreatedAt);
        Assert.Equal(ClockInJapanTime, report.UpdatedAt);
    }

    [Fact]
    public async Task 登録した報告書は指示と備考と金額が空で至急と請求済みが偽になる()
    {
        await UploadAsync((ValidFileName, ContentOf("A")));

        var report = Assert.Single(await LoadReportsAsync());
        Assert.Null(report.BillingInstruction);
        Assert.Null(report.Note);
        Assert.Null(report.Amount);
        Assert.False(report.IsUrgent);
        Assert.False(report.IsBilled);
    }

    // ---- 同じものがすでにあるとき ----

    [Fact]
    public async Task 施設名と作業日と連番が同じ報告書があるときDuplicateとすでにある報告書のIDを返し行もファイルも増えず元のファイル名も変わらない()
    {
        var firstContent = ContentOf("1回目");
        var first = Assert.Single(await UploadAsync((ValidFileName, firstContent)));

        // 拡張子の大文字・小文字だけが違う名前。同じ報告書を指すが、元のファイル名が書き換わっていないかを見分けられる
        var uploadResponses = await UploadAsync(("作業報告書_A病院_20261216.DOCX", ContentOf("2回目")));

        var uploadResponse = Assert.Single(uploadResponses);
        Assert.Equal(ReportUploadStatus.Duplicate, uploadResponse.Status);
        Assert.Equal(first.ReportId, uploadResponse.ReportId);
        Assert.Null(uploadResponse.Error);
        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(ValidFileName, report.OriginalFileName);
        Assert.Equal([report.StoredFileName], ListStoredFileNames());
        Assert.Equal(firstContent, await ReadStoredFileAsync(report.StoredFileName));
    }

    [Fact]
    public async Task 全角と半角だけが違う施設名のファイルはDuplicateになる()
    {
        var first = Assert.Single(await UploadAsync(("作業報告書_A病院_20261216.docx", ContentOf("A"))));

        var uploadResponses = await UploadAsync(("作業報告書_Ａ病院_20261216.docx", ContentOf("B")));

        var uploadResponse = Assert.Single(uploadResponses);
        Assert.Equal(ReportUploadStatus.Duplicate, uploadResponse.Status);
        Assert.Equal(first.ReportId, uploadResponse.ReportId);
    }

    // 同じ名前にしているのは、別のフォルダから同じ名前のファイルを選んだ場面。ファイル名で結果を組にしていると片方の結果が消える
    [Fact]
    public async Task 同じ報告書のファイルを1回の送信に2つ入れると前をRegistered後ろを前のIDのDuplicateにする()
    {
        var firstContent = ContentOf("前");

        var uploadResponses = await UploadAsync((ValidFileName, firstContent), (ValidFileName, ContentOf("後ろ")));

        Assert.Equal(2, uploadResponses.Count);
        Assert.Equal(ReportUploadStatus.Registered, uploadResponses[0].Status);
        Assert.Equal(ReportUploadStatus.Duplicate, uploadResponses[1].Status);
        Assert.Equal(uploadResponses[0].ReportId, uploadResponses[1].ReportId);
        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal([report.StoredFileName], ListStoredFileNames());
        Assert.Equal(firstContent, await ReadStoredFileAsync(report.StoredFileName));
    }

    // ---- 形式違いのとき ----

    [Theory]
    [InlineData("報告書.docx", FileNameError.InvalidPrefix)]
    [InlineData("作業報告書_A病院_20261332.docx", FileNameError.NonexistentDate)]
    [InlineData("作業報告書_A病院_20261216.txt", FileNameError.InvalidExtension)]
    public async Task 形式違いのファイルはInvalidと理由を返し行もファイルも増えない(string fileName, FileNameError expectedError)
    {
        var uploadResponses = await UploadAsync((fileName, ContentOf("A")));

        var uploadResponse = Assert.Single(uploadResponses);
        Assert.Equal(ReportUploadStatus.Invalid, uploadResponse.Status);
        Assert.Equal(expectedError, uploadResponse.Error);
        Assert.Null(uploadResponse.ReportId);
        Assert.Empty(await LoadReportsAsync());
        Assert.Empty(ListStoredFileNames());
    }

    // ---- まとめて送ったとき ----

    [Fact]
    public async Task 登録できるものと重複と形式違いを混ぜて送ると1件ずつ判定し送った順に送ったファイル名つきの結果を返す()
    {
        await UploadAsync(("作業報告書_B病院_20261216.docx", ContentOf("B")));

        var uploadResponses = await UploadAsync(
            ("作業報告書_C病院_20261216.docx", ContentOf("C")),
            ("作業報告書_B病院_20261216.docx", ContentOf("B2")),
            ("報告書.docx", ContentOf("X")),
            ("作業報告書_D病院_20261216.docx", ContentOf("D")));

        Assert.Equal(
            [
                ("作業報告書_C病院_20261216.docx", ReportUploadStatus.Registered),
                ("作業報告書_B病院_20261216.docx", ReportUploadStatus.Duplicate),
                ("報告書.docx", ReportUploadStatus.Invalid),
                ("作業報告書_D病院_20261216.docx", ReportUploadStatus.Registered),
            ],
            uploadResponses.Select(uploadResponse => (uploadResponse.FileName, uploadResponse.Status)));
        Assert.Equal(3, (await LoadReportsAsync()).Count);
    }

    // ---- 1件の JSON の形 ----

    [Fact]
    public async Task 結果の1件はfileNameとstatusとreportIdとerrorだけを持ちstatusとerrorは文字列でRegisteredのerrorとInvalidのreportIdはnullになる()
    {
        using var content = BuildUploadContent((ValidFileName, ContentOf("A")), ("報告書.docx", ContentOf("X")));
        var response = await client.PostAsync("/api/reports", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var registered = json.RootElement[0];
        var invalid = json.RootElement[1];
        Assert.Equal(
            ["error", "fileName", "reportId", "status"],
            registered.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal("Registered", registered.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Number, registered.GetProperty("reportId").ValueKind);
        Assert.Equal(JsonValueKind.Null, registered.GetProperty("error").ValueKind);
        Assert.Equal("Invalid", invalid.GetProperty("status").GetString());
        Assert.Equal("InvalidPrefix", invalid.GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, invalid.GetProperty("reportId").ValueKind);
    }

    // ---- 送り方が間違っているとき ----

    [Fact]
    public async Task ファイルを1つも付けずに送ると400をProblemDetailsで返す()
    {
        // 中身の無いフォームは送り方として成り立たないことがあるので、ファイルではない項目を1つ入れる
        using var content = new MultipartFormDataContent { { new StringContent("x"), "note" } };

        var response = await client.PostAsync("/api/reports", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    // 1回に送れる件数の上限は、画面（ReportUploadPanel.tsx の maxFilesPerUpload）と同じ 1024。
    // 上限の値を変えたら落ちるよう、定数を使わずに数字で書く
    [Fact]
    public async Task ファイルを1回に1024個送るとすべてRegisteredになる()
    {
        var uploadResponses = await UploadAsync(BuildNumberedFiles(1024));

        Assert.Equal(1024, uploadResponses.Count);
        Assert.All(uploadResponses, uploadResponse => Assert.Equal(ReportUploadStatus.Registered, uploadResponse.Status));
    }

    [Fact]
    public async Task ファイルを1回に1025個送ると400をProblemDetailsで返し行もファイルも増えない()
    {
        using var content = BuildUploadContent(BuildNumberedFiles(1025));

        var response = await client.PostAsync("/api/reports", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(await LoadReportsAsync());
        Assert.Empty(ListStoredFileNames());
    }

    // ---- 同時に送ったとき ----

    // このテストだけファイルの SQLite を使う。メモリ上の SQLite は1本の接続を使い回すので、同時に届いた処理を本番と同じ形で確かめられないため
    [Fact]
    public async Task 同じファイルを同時に10回送ると行は1つだけでRegisteredは1件残りは同じIDのDuplicateになりファイルは1つだけになる()
    {
        using var fileDatabaseFactory = new TestWebApplicationFactory(usesFileDatabase: true);
        using var fileDatabaseClient = fileDatabaseFactory.CreateClient();
        const int requestCount = 10;

        var uploadResponses = await Task.WhenAll(Enumerable.Range(0, requestCount).Select(async _ =>
        {
            using var content = BuildUploadContent((ValidFileName, ContentOf("A")));
            var response = await fileDatabaseClient.PostAsync("/api/reports", content);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.Single((await response.Content.ReadFromJsonAsync<List<ReportUploadResponse>>(JsonOptions))!);
        }));

        using var scope = fileDatabaseFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var report = Assert.Single(await db.Reports.AsNoTracking().ToListAsync());
        Assert.Single(uploadResponses, uploadResponse => uploadResponse.Status == ReportUploadStatus.Registered);
        Assert.Equal(requestCount - 1, uploadResponses.Count(uploadResponse => uploadResponse.Status == ReportUploadStatus.Duplicate));
        Assert.All(uploadResponses, uploadResponse => Assert.Equal(report.Id, uploadResponse.ReportId));
        Assert.Equal([report.StoredFileName], Directory.GetFiles(fileDatabaseFactory.ReportFilesDirectory).Select(Path.GetFileName));
    }

    // 重複と判定してから、すでにある報告書の ID を読むまでの間に、もう1人がその報告書を消す場面。
    // ID を読めずに例外にすると、後ろのファイルまで処理されずに送信全体が 500 になる
    [Fact]
    public async Task 重複と判定した直後にもう1人がその報告書を消すと登録し直して後ろのファイルも処理する()
    {
        var rivalCommand = new RivalCommandInterceptor();
        using var rivalFactory = new TestWebApplicationFactory(interceptors: [rivalCommand]);
        using var rivalClient = rivalFactory.CreateClient();
        int existingReportId;
        using (var scope = rivalFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var existingReport = new Report
            {
                FacilityName = "A病院",
                WorkDate = Day16,
                SequenceNumber = 0,
                OriginalFileName = ValidFileName,
                StoredFileName = $"{Guid.NewGuid():N}.docx",
                CreatedAt = new DateTime(2026, 12, 1, 10, 0, 0),
                UpdatedAt = new DateTime(2026, 12, 1, 10, 0, 0),
            };
            db.Reports.Add(existingReport);
            await db.SaveChangesAsync();
            existingReportId = existingReport.Id;
        }
        // 登録の INSERT は SELECT で始まらないので、割り込むのは重複と判定したあとの、ID を読む SELECT の直前
        rivalCommand.Arm("SELECT", $"""DELETE FROM "Reports" WHERE "Id" = {existingReportId}""", times: 1);

        using var content = BuildUploadContent(
            (ValidFileName, ContentOf("A")),
            ("作業報告書_B病院_20261216.docx", ContentOf("B")));
        var response = await rivalClient.PostAsync("/api/reports", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, rivalCommand.InterruptedCount);
        var uploadResponses = (await response.Content.ReadFromJsonAsync<List<ReportUploadResponse>>(JsonOptions))!;
        Assert.Equal(
            [ReportUploadStatus.Registered, ReportUploadStatus.Registered],
            uploadResponses.Select(uploadResponse => uploadResponse.Status));
        using (var scope = rivalFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var reports = await db.Reports.AsNoTracking().OrderBy(report => report.Id).ToListAsync();
            Assert.Equal(["A病院", "B病院"], reports.Select(report => report.FacilityName));
            Assert.DoesNotContain(reports, report => report.Id == existingReportId);
            Assert.Equal(
                ContentOf("A"),
                await File.ReadAllBytesAsync(Path.Combine(rivalFactory.ReportFilesDirectory, reports[0].StoredFileName)));
        }
    }

    // ==== A4: PUT /api/reports/{id}/file ====

    [Fact]
    public async Task 差し替えると指示と備考と金額と至急と請求済みと作成日時はそのままで元のファイル名と更新日時が変わる()
    {
        var seeded = await SeedReportWithFileAsync();

        // 拡張子の大文字・小文字だけが違う名前。同じ報告書を指すが、元のファイル名が書き換わったかを見分けられる
        var response = await ReplaceAsync(seeded.Id, "作業報告書_A病院_20261216.DOCX", ContentOf("新しい"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(seeded.BillingInstruction, report.BillingInstruction);
        Assert.Equal(seeded.Note, report.Note);
        Assert.Equal(seeded.Amount, report.Amount);
        Assert.Equal(seeded.IsUrgent, report.IsUrgent);
        Assert.Equal(seeded.IsBilled, report.IsBilled);
        Assert.Equal(seeded.CreatedAt, report.CreatedAt);
        Assert.Equal("作業報告書_A病院_20261216.DOCX", report.OriginalFileName);
        Assert.Equal(ClockInJapanTime, report.UpdatedAt);
    }

    [Fact]
    public async Task 差し替えると新しいStoredFileNameのファイルが送った中身で置かれ古いファイルは消えファイルは1つだけになる()
    {
        var seeded = await SeedReportWithFileAsync();
        var newContent = ContentOf("新しい");

        await ReplaceAsync(seeded.Id, ValidFileName, newContent);

        var report = Assert.Single(await LoadReportsAsync());
        Assert.NotEqual(seeded.StoredFileName, report.StoredFileName);
        Assert.Equal([report.StoredFileName], ListStoredFileNames());
        Assert.Equal(newContent, await ReadStoredFileAsync(report.StoredFileName));
    }

    [Fact]
    public async Task 差し替えると200と差し替えたあとの報告書をReportResponseの形で返す()
    {
        var seeded = await SeedReportWithFileAsync();

        var response = await ReplaceAsync(seeded.Id, ValidFileName, ContentOf("新しい"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(
            ["amount", "billingInstruction", "facilityName", "id", "isBilled", "isUrgent", "note", "sequenceNumber", "workDate"],
            json.RootElement.EnumerateObject().Select(property => property.Name).Order());
        var report = json.RootElement.Deserialize<ReportResponse>(JsonOptions)!;
        Assert.Equal(
            new ReportResponse(
                seeded.Id,
                seeded.FacilityName,
                seeded.WorkDate,
                seeded.SequenceNumber,
                seeded.BillingInstruction,
                seeded.Note,
                seeded.Amount,
                seeded.IsUrgent,
                seeded.IsBilled),
            report);
    }

    [Theory]
    [InlineData("作業報告書_B病院_20261216.docx")] // 施設名が違う
    [InlineData("作業報告書_A病院_20261217.docx")] // 作業日が違う
    [InlineData("作業報告書_A病院_20261216-1.docx")] // 連番が違う
    public async Task 施設名と作業日と連番のどれかが違うファイルでは400をProblemDetailsで返し行もファイルも変わらない(string fileName)
    {
        var seeded = await SeedReportWithFileAsync();

        var response = await ReplaceAsync(seeded.Id, fileName, ContentOf("新しい"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        await AssertUnchangedAsync(seeded);
    }

    [Fact]
    public async Task 全角と半角だけが違う施設名のファイルなら差し替えられる()
    {
        var seeded = await SeedReportWithFileAsync();

        var response = await ReplaceAsync(seeded.Id, "作業報告書_Ａ病院_20261216.docx", ContentOf("新しい"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal("作業報告書_Ａ病院_20261216.docx", report.OriginalFileName);
    }

    [Fact]
    public async Task 形式違いのファイルでは400をProblemDetailsで返しerrorに理由が入り行もファイルも変わらない()
    {
        var seeded = await SeedReportWithFileAsync();

        var response = await ReplaceAsync(seeded.Id, "報告書.docx", ContentOf("新しい"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("InvalidPrefix", json.RootElement.GetProperty("error").GetString());
        await AssertUnchangedAsync(seeded);
    }

    [Fact]
    public async Task 無いIDを指定すると404をProblemDetailsで返しファイルが増えない()
    {
        var seeded = await SeedReportWithFileAsync();

        var response = await ReplaceAsync(seeded.Id + 1, ValidFileName, ContentOf("新しい"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal([seeded.StoredFileName], ListStoredFileNames());
    }

    [Fact]
    public async Task ファイルを付けずに差し替えを送ると400をProblemDetailsで返す()
    {
        var seeded = await SeedReportWithFileAsync();
        using var content = new MultipartFormDataContent { { new StringContent("x"), "note" } };

        var response = await client.PutAsync($"/api/reports/{seeded.Id}/file", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        await AssertUnchangedAsync(seeded);
    }

    // ==== よそのサイトからの送信 ====

    // 社内の人が開いた外部のページから、ブラウザ経由で送られてくる場面。
    // ブラウザは POST・PUT に、http でも送り元のページの Origin を必ず付け、ページのスクリプトからは消せない。
    // テストのクライアントは http://localhost に送るので、自分の画面からの送信の Origin は http://localhost になる
    [Theory]
    [InlineData("http://evil.example")] // 別のサイト
    [InlineData("http://localhost:5173")] // ホストは同じでもポートが違う（同じサーバーで動く別のアプリ）
    [InlineData("null")] // 外部のページが、送り元を隠して送ったとき
    public async Task 自分の画面以外のOriginから報告書を上げると403をProblemDetailsで返し行もファイルも増えない(string origin)
    {
        using var content = BuildUploadContent((ValidFileName, ContentOf("A")));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/reports") { Content = content };
        request.Headers.Add("Origin", origin);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(await LoadReportsAsync());
        Assert.Empty(ListStoredFileNames());
    }

    [Fact]
    public async Task 自分の画面以外のOriginから差し替えを送ると403をProblemDetailsで返し行もファイルも変わらない()
    {
        var seeded = await SeedReportWithFileAsync();
        using var content = new MultipartFormDataContent { { new ByteArrayContent(ContentOf("新しい")), "file", ValidFileName } };
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/reports/{seeded.Id}/file") { Content = content };
        request.Headers.Add("Origin", "http://evil.example");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        await AssertUnchangedAsync(seeded);
    }

    // 断りすぎていないことの確かめ。Origin が無い送信（curl など、ブラウザ以外）は、ほかのテストがすべて通している
    [Fact]
    public async Task 自分の画面と同じOriginからなら報告書を上げられる()
    {
        using var content = BuildUploadContent((ValidFileName, ContentOf("A")));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/reports") { Content = content };
        request.Headers.Add("Origin", "http://localhost");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(await LoadReportsAsync());
    }

    // ---- 補助 ----

    // ファイルごとに中身を変え、保存されたのが「どのファイルの中身か」を見分けられるようにする
    private static byte[] ContentOf(string label) => Encoding.UTF8.GetBytes($"中身:{label}");

    private static MultipartFormDataContent BuildUploadContent(params (string FileName, byte[] Content)[] files)
    {
        var content = new MultipartFormDataContent();
        foreach (var (fileName, fileContent) in files)
        {
            content.Add(new ByteArrayContent(fileContent), "files", fileName);
        }
        return content;
    }

    // 連番だけが違う、すべて別の報告書になるファイルを作る
    private static (string FileName, byte[] Content)[] BuildNumberedFiles(int count) =>
        Enumerable.Range(1, count)
            .Select(sequenceNumber => ($"作業報告書_A病院_20261216-{sequenceNumber}.docx", ContentOf(sequenceNumber.ToString())))
            .ToArray();

    private async Task<List<ReportUploadResponse>> UploadAsync(params (string FileName, byte[] Content)[] files)
    {
        using var content = BuildUploadContent(files);
        var response = await client.PostAsync("/api/reports", content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<ReportUploadResponse>>(JsonOptions))!;
    }

    private async Task<HttpResponseMessage> ReplaceAsync(int reportId, string fileName, byte[] fileContent)
    {
        using var content = new MultipartFormDataContent { { new ByteArrayContent(fileContent), "file", fileName } };
        return await client.PutAsync($"/api/reports/{reportId}/file", content);
    }

    // 指示などを入れた報告書を1件作り、保存先のフォルダに実際のファイルも置く（古いファイルが消えたかを確かめるため）
    private async Task<Report> SeedReportWithFileAsync()
    {
        var storedFileName = $"{Guid.NewGuid():N}.docx";
        Directory.CreateDirectory(factory.ReportFilesDirectory);
        await File.WriteAllBytesAsync(Path.Combine(factory.ReportFilesDirectory, storedFileName), ContentOf("古い"));

        var seededAt = new DateTime(2026, 12, 1, 10, 0, 0);
        var report = new Report
        {
            FacilityName = "A病院",
            WorkDate = Day16,
            SequenceNumber = 0,
            OriginalFileName = ValidFileName,
            StoredFileName = storedFileName,
            BillingInstruction = BillingInstruction.WithoutEstimate,
            Note = "備考です",
            Amount = 5000,
            IsUrgent = true,
            IsBilled = true,
            CreatedAt = seededAt,
            UpdatedAt = seededAt,
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Reports.Add(report);
        await db.SaveChangesAsync();
        return report;
    }

    private async Task AssertUnchangedAsync(Report seeded)
    {
        var report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(seeded.StoredFileName, report.StoredFileName);
        Assert.Equal(seeded.OriginalFileName, report.OriginalFileName);
        Assert.Equal(seeded.UpdatedAt, report.UpdatedAt);
        Assert.Equal([seeded.StoredFileName], ListStoredFileNames());
        Assert.Equal(ContentOf("古い"), await ReadStoredFileAsync(seeded.StoredFileName));
    }

    private async Task<List<Report>> LoadReportsAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Reports.AsNoTracking().OrderBy(report => report.Id).ToListAsync();
    }

    // 保存先のフォルダがまだ無いときは、ファイルが1つも無いのと同じとみなす
    private List<string> ListStoredFileNames() =>
        Directory.Exists(factory.ReportFilesDirectory)
            ? Directory.GetFiles(factory.ReportFilesDirectory).Select(path => Path.GetFileName(path)).ToList()
            : [];

    private Task<byte[]> ReadStoredFileAsync(string storedFileName) =>
        File.ReadAllBytesAsync(Path.Combine(factory.ReportFilesDirectory, storedFileName));
}