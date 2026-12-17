using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public sealed class ReportUpdateEndpointsTests : IDisposable
{
    // この設定が無いと "WithoutEstimate" のような文字列を enum に戻せない
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly DateTime SeededAt = new(2026, 12, 1, 10, 0, 0);

    private readonly RivalUpdateInterceptor rivalUpdate = new();
    private readonly TestWebApplicationFactory factory;
    private readonly HttpClient client;

    public ReportUpdateEndpointsTests()
    {
        factory = new TestWebApplicationFactory(interceptors: [rivalUpdate]);
        client = factory.CreateClient();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    // ---- 変えられたとき ----

    [Fact]
    public async Task 指示を送ると200で変えたあとの1件を返しDBの行も同じ値になる()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithEstimate, note: "備考です", amount: null);

        var response = await PatchAsync(seeded.Id, """{"billingInstruction": "WithoutEstimate"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reportResponse = (await response.Content.ReadFromJsonAsync<ReportResponse>(JsonOptions))!;
        Assert.Equal(
            new ReportResponse(seeded.Id, "A病院", seeded.WorkDate, 0, BillingInstruction.WithoutEstimate, "備考です", null, false, false),
            reportResponse);
        var report = await LoadReportAsync(seeded.Id);
        Assert.Equal(BillingInstruction.WithoutEstimate, report.BillingInstruction);
        Assert.Equal("備考です", report.Note);
        Assert.Null(report.Amount);
    }

    [Fact]
    public async Task 成功すると更新日時がClockの時刻の日本時間になり作成日時は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: null, amount: null);
        factory.Clock.UtcNow = new DateTimeOffset(2026, 12, 17, 1, 30, 0, TimeSpan.Zero);

        var response = await PatchAsync(seeded.Id, """{"isUrgent": true}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await LoadReportAsync(seeded.Id);
        Assert.Equal(new DateTime(2026, 12, 17, 10, 30, 0), report.UpdatedAt);
        Assert.Equal(SeededAt, report.CreatedAt);
    }

    [Fact]
    public async Task 見積書なしで備考と金額がある行の指示を請求なしにすると返す1件とDBの両方で備考と金額がnullになる()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);

        var response = await PatchAsync(seeded.Id, """{"billingInstruction": "NoBilling"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reportResponse = (await response.Content.ReadFromJsonAsync<ReportResponse>(JsonOptions))!;
        Assert.Equal(BillingInstruction.NoBilling, reportResponse.BillingInstruction);
        Assert.Null(reportResponse.Note);
        Assert.Null(reportResponse.Amount);
        var report = await LoadReportAsync(seeded.Id);
        Assert.Equal(BillingInstruction.NoBilling, report.BillingInstruction);
        Assert.Null(report.Note);
        Assert.Null(report.Amount);
    }

    // 条件（読んだときの5項目のまま）に null どうしの比べ方が入る。null どうしを「同じ」と判定できないと、毎回0件になって 500 になる
    [Fact]
    public async Task 指示と備考と金額がすべてnullの行でも至急を送ると200で変わる()
    {
        var seeded = await SeedReportAsync(billingInstruction: null, note: null, amount: null);

        var response = await PatchAsync(seeded.Id, """{"isUrgent": true}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await LoadReportAsync(seeded.Id)).IsUrgent);
    }

    [Fact]
    public async Task ほかの報告書の行は変わらない()
    {
        var target = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000, sequenceNumber: 1);
        var other = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000, sequenceNumber: 2);

        var response = await PatchAsync(target.Id, """{"billingInstruction": "NoBilling", "isUrgent": true}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertUnchangedAsync(other);
    }

    // ---- 断るとき ----

    [Fact]
    public async Task 見積書ありの行に金額を送ると400をProblemDetailsで返し行は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithEstimate, note: "備考です", amount: null);

        var response = await PatchAsync(seeded.Id, """{"amount": 100}""");

        AssertProblem(HttpStatusCode.BadRequest, response);
        await AssertUnchangedAsync(seeded);
    }

    // DB の CHECK 制約まで届いて 500 にならないこと
    [Fact]
    public async Task 五千一文字の備考を送ると400をProblemDetailsで返し行は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithEstimate, note: "備考です", amount: null);
        var body = JsonSerializer.Serialize(new { note = new string('あ', 5001) });

        var response = await PatchAsync(seeded.Id, body);

        AssertProblem(HttpStatusCode.BadRequest, response);
        await AssertUnchangedAsync(seeded);
    }

    [Fact]
    public async Task 変える項目が一つも無い本文を送ると400をProblemDetailsで返し行は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);

        var response = await PatchAsync(seeded.Id, "{}");

        AssertProblem(HttpStatusCode.BadRequest, response);
        await AssertUnchangedAsync(seeded);
    }

    [Theory]
    [InlineData("{")] // JSON として読めない
    [InlineData("")] // 空の本文
    public async Task JSONとして読めない本文を送ると400をProblemDetailsで返し行は変わらない(string body)
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);

        var response = await PatchAsync(seeded.Id, body);

        AssertProblem(HttpStatusCode.BadRequest, response);
        await AssertUnchangedAsync(seeded);
    }

    // どちらの値で判定したかがライブラリの決め方しだいにならないよう、同じ項目名が2回あれば断る
    [Fact]
    public async Task 同じ項目名が2回ある本文を送ると400を返し行は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);

        var response = await PatchAsync(seeded.Id, """{"amount": 100, "amount": -1}""");

        AssertProblem(HttpStatusCode.BadRequest, response);
        await AssertUnchangedAsync(seeded);
    }

    // 対になっていないサロゲートは JSON としては読めるが、文字列として取り出すときに例外になる。500 にせず 400 で断る
    [Theory]
    [InlineData("""{"billingInstruction": "\ud800"}""")] // 指示の値
    [InlineData("""{"note": "\ud800"}""")] // 備考の値（見積書なしの行なので、読めれば入る項目）
    [InlineData("""{"\ud800": true}""")] // 項目名
    public async Task 対になっていないサロゲートを含む本文を送ると400をProblemDetailsで返し行は変わらない(string body)
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);

        var response = await PatchAsync(seeded.Id, body);

        AssertProblem(HttpStatusCode.BadRequest, response);
        await AssertUnchangedAsync(seeded);
    }

    // 事前の確認と Origin の確認に頼らず、JSON 以外の本文も Content-Type で断る（二重の守り）
    [Fact]
    public async Task ContentTypeがtext_plainの本文を送ると400を返し行は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: null, amount: null);

        var response = await PatchAsync(seeded.Id, """{"isUrgent": true}""", contentType: "text/plain");

        AssertProblem(HttpStatusCode.BadRequest, response);
        await AssertUnchangedAsync(seeded);
    }

    // 上限（64KB。正しい本文の最大＝絵文字5000個の備考をエスケープした約 60KB より少し大きい値）を超える本文は、
    // Content-Length を見て読まずに断る
    [Fact]
    public async Task 上限を超える大きさの本文を送ると413をProblemDetailsで返し行は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithEstimate, note: "備考です", amount: null);
        var body = JsonSerializer.Serialize(new { note = new string('a', 70_000) });

        var response = await PatchAsync(seeded.Id, body);

        AssertProblem(HttpStatusCode.RequestEntityTooLarge, response);
        await AssertUnchangedAsync(seeded);
    }

    // Content-Length の無い送信（chunked）は、届いた量を数えながら読む道筋を通る。
    // HttpClient は本文の長さを数えて Content-Length を付けてしまうので、TestServer に要求を直接組み立てて送る
    [Fact]
    public async Task ContentLengthの無い上限を超える本文を送ると413を返し行は変わらない()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithEstimate, note: "備考です", amount: null);
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { note = new string('a', 70_000) }));

        var context = await factory.Server.SendAsync(httpContext =>
        {
            httpContext.Request.Method = HttpMethods.Patch;
            httpContext.Request.Path = $"/api/reports/{seeded.Id}";
            httpContext.Request.ContentType = "application/json";
            httpContext.Request.Body = new MemoryStream(body);
        });

        Assert.Null(context.Request.ContentLength);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
        await AssertUnchangedAsync(seeded);
    }

    // 上限を小さくしすぎて、画面が送れる最大の備考まで断らないこと
    [Fact]
    public async Task 絵文字五千個の備考をエスケープした本文でも200で入る()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithEstimate, note: null, amount: null);
        var note = string.Concat(Enumerable.Repeat("😀", 5000));
        var body = $$"""{"note": "{{string.Concat(note.Select(character => $"\\u{(int)character:x4}"))}}"}""";

        var response = await PatchAsync(seeded.Id, body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(note, (await LoadReportAsync(seeded.Id)).Note);
    }

    [Fact]
    public async Task 存在しないIDに送ると404をProblemDetailsで返す()
    {
        await SeedReportAsync(BillingInstruction.WithoutEstimate, note: null, amount: null);

        var response = await PatchAsync(9999, """{"isUrgent": true}""");

        AssertProblem(HttpStatusCode.NotFound, response);
    }

    // #4 の差し替えと同じく、無い ID には本文の誤りより先に 404 を返す
    [Fact]
    public async Task 存在しないIDに読めない本文を送っても404を返す()
    {
        var response = await PatchAsync(9999, "{");

        AssertProblem(HttpStatusCode.NotFound, response);
    }

    // ---- よそのサイトからの送信 ----

    // テストのクライアントは http://localhost に送るので、自分の画面からの送信の Origin は http://localhost になる
    [Theory]
    [InlineData("http://evil.example")] // 別のサイト
    [InlineData("http://localhost:5173")] // ホストは同じでもポートが違う
    [InlineData("null")] // 外部のページが、送り元を隠して送ったとき
    public async Task 自分の画面以外のOriginから送ると403をProblemDetailsで返し行は変わらない(string origin)
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: null, amount: null);

        var response = await PatchAsync(seeded.Id, """{"isUrgent": true}""", origin: origin);

        AssertProblem(HttpStatusCode.Forbidden, response);
        await AssertUnchangedAsync(seeded);
    }

    [Theory]
    [InlineData("http://localhost")] // 自分の画面
    [InlineData(null)] // Origin が無い送信（curl など、ブラウザ以外）
    public async Task 自分の画面のOriginからとOriginの無い送信は200で変わる(string? origin)
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: null, amount: null);

        var response = await PatchAsync(seeded.Id, """{"isUrgent": true}""", origin: origin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await LoadReportAsync(seeded.Id)).IsUrgent);
    }

    // ---- もう1人の更新が割り込んだとき ----

    // 読んだあとにもう1人が指示を請求なしに変えても、「請求なしなのに金額がある」行を作らない
    [Fact]
    public async Task 見積書なしの行に金額を送りその直前にもう1人が指示を請求なしにすると読み直して400を返し行は請求なしで金額はnullのまま()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);
        rivalUpdate.Arm(
            $"""UPDATE "Reports" SET "BillingInstruction" = 'NoBilling', "Note" = NULL, "Amount" = NULL WHERE "Id" = {seeded.Id}""",
            times: 1);

        var response = await PatchAsync(seeded.Id, """{"amount": 30000}""");

        AssertProblem(HttpStatusCode.BadRequest, response);
        Assert.Equal(1, rivalUpdate.InterruptedCount);
        var report = await LoadReportAsync(seeded.Id);
        Assert.Equal(BillingInstruction.NoBilling, report.BillingInstruction);
        Assert.Null(report.Note);
        Assert.Null(report.Amount);
    }

    // 指示だけを条件にすると、もう1人が同時に変えた金額を、こちらが読んだ古い値で上書きしてしまう
    [Fact]
    public async Task 至急を送りその直前にもう1人が金額を変えるともう1人の金額を残したまま至急だけが変わる()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);
        rivalUpdate.Arm($"""UPDATE "Reports" SET "Amount" = 99999 WHERE "Id" = {seeded.Id}""", times: 1);

        var response = await PatchAsync(seeded.Id, """{"isUrgent": true}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, rivalUpdate.InterruptedCount);
        var report = await LoadReportAsync(seeded.Id);
        Assert.Equal(99999, report.Amount);
        Assert.True(report.IsUrgent);
    }

    [Fact]
    public async Task UPDATEのたびにもう1人が値を変えると3回でやめて500になり行はもう1人の値のまま()
    {
        var seeded = await SeedReportAsync(BillingInstruction.WithoutEstimate, note: "備考です", amount: 12000);
        rivalUpdate.Arm($"""UPDATE "Reports" SET "Amount" = "Amount" + 1 WHERE "Id" = {seeded.Id}""", times: int.MaxValue);

        var response = await PatchAsync(seeded.Id, """{"isUrgent": true}""");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(3, rivalUpdate.InterruptedCount);
        var report = await LoadReportAsync(seeded.Id);
        Assert.Equal(12003, report.Amount);
        Assert.False(report.IsUrgent);
    }

    // ---- 補助 ----

    private async Task<HttpResponseMessage> PatchAsync(
        int reportId,
        string body,
        string contentType = "application/json",
        string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/reports/{reportId}")
        {
            Content = new StringContent(body, Encoding.UTF8, contentType),
        };
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }
        return await client.SendAsync(request);
    }

    private static void AssertProblem(HttpStatusCode expectedStatusCode, HttpResponseMessage response)
    {
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private async Task<Report> SeedReportAsync(
        BillingInstruction? billingInstruction,
        string? note,
        int? amount,
        bool isUrgent = false,
        bool isBilled = false,
        int sequenceNumber = 0)
    {
        var report = new Report
        {
            FacilityName = "A病院",
            WorkDate = new DateOnly(2026, 12, 16),
            SequenceNumber = sequenceNumber,
            OriginalFileName = "作業報告書_A病院_20261216.docx",
            StoredFileName = $"{Guid.NewGuid():N}.docx",
            BillingInstruction = billingInstruction,
            Note = note,
            Amount = amount,
            IsUrgent = isUrgent,
            IsBilled = isBilled,
            CreatedAt = SeededAt,
            UpdatedAt = SeededAt,
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Reports.Add(report);
        await db.SaveChangesAsync();
        return report;
    }

    private async Task<Report> LoadReportAsync(int reportId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Reports.AsNoTracking().SingleAsync(report => report.Id == reportId);
    }

    private async Task AssertUnchangedAsync(Report seeded)
    {
        var report = await LoadReportAsync(seeded.Id);
        Assert.Equal(seeded.BillingInstruction, report.BillingInstruction);
        Assert.Equal(seeded.Note, report.Note);
        Assert.Equal(seeded.Amount, report.Amount);
        Assert.Equal(seeded.IsUrgent, report.IsUrgent);
        Assert.Equal(seeded.IsBilled, report.IsBilled);
        Assert.Equal(seeded.UpdatedAt, report.UpdatedAt);
    }

    // サーバーが報告書の行を UPDATE する直前に、同じ接続で「もう1人の更新」の SQL を実行する。
    // 2つの送信を並べて送るだけだと割り込みが起きるかが運しだいで、条件付きの更新を外してもテストが通ることがあるため
    private sealed class RivalUpdateInterceptor : DbCommandInterceptor
    {
        private string? rivalSql;
        private int remainingCount;

        public int InterruptedCount { get; private set; }

        public void Arm(string sql, int times)
        {
            rivalSql = sql;
            remainingCount = times;
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            RunRivalUpdateIfArmed(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            RunRivalUpdateIfArmed(command);
            return ValueTask.FromResult(result);
        }

        private void RunRivalUpdateIfArmed(DbCommand command)
        {
            if (rivalSql is null || remainingCount <= 0
                || !command.CommandText.TrimStart().StartsWith("UPDATE \"Reports\"", StringComparison.Ordinal))
            {
                return;
            }

            remainingCount--;
            InterruptedCount++;
            using var rivalCommand = command.Connection!.CreateCommand();
            rivalCommand.Transaction = command.Transaction;
            rivalCommand.CommandText = rivalSql;
            rivalCommand.ExecuteNonQuery();
        }
    }
}