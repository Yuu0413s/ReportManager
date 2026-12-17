using System.Linq.Expressions;
using System.Runtime.ExceptionServices;
using System.Text.Json;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using ReportManager.Api.Data;
using ReportManager.Api.Storage;

namespace ReportManager.Api.Reports;

public static class ReportEndpoints
{
    private const string NewestFirst = "newest";
    private const string OldestFirst = "oldest";

    // SQLite は NOT NULL・CHECK・UNIQUE の違反をすべて 19（SQLITE_CONSTRAINT）にするので、19 だけで見ると CHECK の違反まで重複と返してしまう。
    // 拡張コード 2067（SQLITE_CONSTRAINT_UNIQUE）は UNIQUE の違反だけを指す（https://www.sqlite.org/rescode.html#constraint_unique）
    private const int SqliteConstraintUnique = 2067;

    private const int MaxReplaceAttempts = 3;

    // 差し替え（MaxReplaceAttempts）と別の定数にするのは、回数を別々に変えられるようにするため
    private const int MaxUpdateAttempts = 3;

    // MaxUpdateAttempts と同じく、回数を別々に変えられるよう定数を分ける
    private const int MaxDownloadAttempts = 3;
    private const int MaxDeleteAttempts = 3;
    private const int MaxRegisterAttempts = 3;

    private const string WordContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    // 404 の ProblemDetails の error。画面は FileNotFound のときだけ「もう一度上げて置き換えてください」と案内する
    // （画面の api/reports.ts の fileNotFoundErrorCode と同じ値）。title の文字列で見分けさせないのは、文言を直すと画面が壊れるため
    private const string ReportNotFoundErrorCode = "ReportNotFound";
    private const string FileNotFoundErrorCode = "FileNotFound";

    private const string InvalidUpdateRequestTitle = "送られた内容が正しくありません";

    // 大きすぎるだけで中身が誤っているとは限らないので、400 の title とは分ける
    private const string UpdateRequestTooLargeTitle = "送られた内容が大きすぎます";

    // 指示の変更の本文の上限。いちばん大きい本文は、5000文字の絵文字の備考を JSON のエスケープ（\uXXXX）で送ったときの約 60,000 バイト。
    // Kestrel の既定（30,000,000 バイト）に任せないのは、本文をすべてメモリに読むので、必要な量の 500 倍を受け付けてしまうため
    private const int MaxUpdateRequestBytes = 64 * 1024;

    // フォームの読み取りの件数の上限（初期値 1024）はファイルの数にも効き、超えると 1 件も登録せずに 400 になる。
    // 既定に任せず値を明示し、画面（ReportUploadPanel.tsx の maxFilesPerUpload）と同じ値にして、送る前に画面で知らせる
    private const int MaxFilesPerUpload = 1024;

    // ListReports・ReplaceReportFile・UpdateReport で同じ形を返すため、1か所にまとめる。
    // Func ではなく Expression にするのは、EF Core が Select の中身を SQL に変換できるようにするため
    private static readonly Expression<Func<Report, ReportResponse>> ToResponse = report => new ReportResponse(
        report.Id,
        report.FacilityName,
        report.WorkDate,
        report.SequenceNumber,
        report.BillingInstruction,
        report.Note,
        report.Amount,
        report.IsUrgent,
        report.IsBilled);

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder endpoints, long maxUploadBytes)
    {
        endpoints.MapGet("/api/reports", ListReports);
        endpoints.MapGet("/api/facilities", ListFacilities);
        endpoints.MapPost("/api/reports", UploadReports).AcceptReportFiles(maxUploadBytes);
        endpoints.MapPut("/api/reports/{id:int}/file", ReplaceReportFile).AcceptReportFiles(maxUploadBytes);
        // データを変えず、よそのサイトが送らせても中身は読めない（同じ送り元の決まり）ので、Origin の確認は付けない。
        // ブラウザは GET にほぼ Origin を付けないので、付けても効き目が無い
        endpoints.MapGet("/api/reports/{id:int}/file", DownloadReportFile);
        // PATCH・DELETE はファイルを受け取らないので、AcceptReportFiles（上限・antiforgery の設定）は付けない。
        // どちらもよそのサイトから送るとブラウザが必ず事前の確認をし、CORS を設定していないのでそこで止まるが、
        // その設定に頼らず、アップロードと同じ Origin の確認でも断る（二重の守り。削除は元に戻せない）
        endpoints.MapPatch("/api/reports/{id:int}", UpdateReport).AddEndpointFilter(RejectCrossOriginRequestAsync);
        endpoints.MapDelete("/api/reports/{id:int}", DeleteReport).AddEndpointFilter(RejectCrossOriginRequestAsync);
        return endpoints;
    }

    private static RouteHandlerBuilder AcceptReportFiles(this RouteHandlerBuilder builder, long maxUploadBytes) =>
        builder
            // よそのサイトからの送信は、antiforgery の合言葉ではなく RejectCrossOriginRequestAsync（Origin）で断る。
            // 合言葉を配る API と画面の処理が増えるわりに、2人だけが社内で使う画面には Origin の確かめで足りるため。
            // 今は antiforgery のサービスを登録していないので付けなくても動くが、あとで AddAntiforgery() を足したとき、
            // ファイルを受け取るこのエンドポイントにだけ確認が自動で付き、アップロードが急に失敗するのを防ぐため明示する
            .DisableAntiforgery()
            .AddEndpointFilter(RejectCrossOriginRequestAsync)
            // 上限は Kestrel の本文の上限（初期値 30,000,000 バイト）とフォームの読み取りの上限（初期値 128MB）の2か所で効くので、両方をそろえる。
            // Kestrel 全体の上限を上げないのは、ファイルを受け取らないエンドポイントまで大きな送信を受け付けるため
            .WithMetadata(new RequestSizeLimitAttribute(maxUploadBytes))
            .WithFormOptions(multipartBodyLengthLimit: maxUploadBytes, valueCountLimit: MaxFilesPerUpload);

    // ログインが無いので、社内の人が開いた外部のページから、ブラウザ経由で報告書を登録・変更・削除されうる。
    // ファイルを送る形（multipart/form-data）の POST・PUT はブラウザが事前の確認をせずに送るので、CORS では止まらない。
    // PATCH（指示の変更）と DELETE（削除）は事前の確認で止まるが、CORS の設定に頼らないよう同じ確認を付けている（MapReportEndpoints）。
    // Sec-Fetch-Site で判定しないのは、ブラウザが HTTPS か localhost あての送信にしか付けず、社内の http の配置では
    // 外部のページからの送信にも付かないため（https://w3c.github.io/webappsec-fetch-metadata/ ）。
    // Origin はブラウザが POST・PUT・PATCH・DELETE に http でも必ず付け、ページのスクリプトからは消せない。
    // "null"（外部のページが送り元を隠したとき）も断る。Origin が無い送信（curl など、ブラウザ以外）は通す。
    // scheme は比べず、ホストとポートだけを比べる。前に HTTPS を終える中継サーバーを置いたとき、自分の画面からの送信まで断らないため。
    // ファイルを送るエンドポイントでは、フィルターは引数（ファイル）を読み取ったあとに動くので、断るときも本文は受け取り終わっている
    // （一時ファイルは処理のあとで消える）。どのエンドポイントでも、断るときは行もファイルも作らず、変えない
    private static async ValueTask<object?> RejectCrossOriginRequestAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        var origin = request.Headers.Origin.ToString();
        if (origin.Length > 0 && !IsSameHostAndPort(origin, request.Host))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "よそのサイトからの送信は受け付けません",
                detail: "報告書の管理の画面から操作してください");
        }

        return await next(context);
    }

    // "null" や、値が2つ並んだ Origin（"a, b"）は URL として読めないので、同じとみなさない
    private static bool IsSameHostAndPort(string origin, HostString host) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
        && string.Equals(originUri.Authority, host.Value, StringComparison.OrdinalIgnoreCase);

    // sort を enum で受けないのは、ASP.NET Core が Enum.TryParse で読み、定義に無い "5" のような数字の文字列も通してしまうため。
    // 画面は正しい値しか送らないので、それ以外の値は画面の不具合として 400 にする
    private static async Task<Results<Ok<List<ReportResponse>>, ProblemHttpResult>> ListReports(
        AppDbContext db,
        string? facility,
        string? sort,
        CancellationToken cancellationToken)
    {
        bool isOldestFirst;
        switch (sort)
        {
            case null or NewestFirst:
                isOldestFirst = false;
                break;
            case OldestFirst:
                isOldestFirst = true;
                break;
            default:
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "並び順の指定が正しくありません",
                    detail: $"sort には {NewestFirst} か {OldestFirst} を指定してください");
        }

        var query = db.Reports.AsQueryable();

        // 受け取った値を正規化しないのは、プルダウンの値は施設名の一覧（A2）が返した値そのもので完全に一致するため。
        // 正規化すると、画面が A2 と違う値を送る不具合があっても結果が返り、気づけなくなる
        if (!string.IsNullOrEmpty(facility))
        {
            query = query.Where(report => report.FacilityName == facility);
        }

        var orderedQuery = isOldestFirst
            ? query.OrderBy(report => report.WorkDate)
            : query.OrderByDescending(report => report.WorkDate);

        // 同じ作業日の中の順を決めておかないと、SQLite の都合で開き直すたびに順が入れ替わることがある。
        // 同じ日の -1・-2 が上から順に並ぶよう、ここは並び順に関係なく昇順にする
        var reports = await orderedQuery
            .ThenBy(report => report.FacilityName)
            .ThenBy(report => report.SequenceNumber)
            .Select(ToResponse)
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(reports);
    }

    private static async Task<Ok<List<string>>> ListFacilities(AppDbContext db, CancellationToken cancellationToken)
    {
        // プルダウンの並びが開くたびに変わらないよう、一覧（ListReports）と同じ施設名の順にする。
        // ユニーク制約のインデックスの都合で OrderBy が無くても施設名の順に並んで見えるが、
        // SQLite は ORDER BY の無い順を約束していないので消さない（消してもテストでは気づけない）
        var facilityNames = await db.Reports
            .Select(report => report.FacilityName)
            .Distinct()
            .OrderBy(facilityName => facilityName)
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(facilityNames);
    }

    // 重複や形式違いがあっても 200 を返し、ファイルごとの結果を配列で返す。1回の送信に成功と失敗が混ざり、全体の結果を1つの番号で表せないため
    private static async Task<Results<Ok<List<ReportUploadResponse>>, ProblemHttpResult>> UploadReports(
        IFormFileCollection files,
        AppDbContext db,
        ReportFileStorage storage,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        // IFormFileCollection はファイルが無いと空で届く。200 と空の配列を返すと、画面の不具合に気づけない
        if (files.Count == 0)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "ファイルが付いていません",
                detail: "報告書のファイルを1つ以上付けて送ってください");
        }

        // 並行に処理せず、送った順に1つずつ処理する。1回の送信に同じ報告書が2つあったとき、決まって前を登録し後ろを重複にするため。
        // 画面は結果を配列の位置で送ったファイルと組にするので、順を変えない（ファイル名で組にすると、同じ名前のファイルの結果が上書きし合う）
        var uploadResponses = new List<ReportUploadResponse>(files.Count);
        foreach (var file in files)
        {
            uploadResponses.Add(await RegisterReportAsync(file, db, storage, timeProvider, cancellationToken));
        }

        return TypedResults.Ok(uploadResponses);
    }

    // 想定外の例外（ディスクがいっぱい・DB のエラーなど）は投げ直し、送信全体を 500 にする。それより前のファイルは登録されたまま残る
    private static async Task<ReportUploadResponse> RegisterReportAsync(
        IFormFile file,
        AppDbContext db,
        ReportFileStorage storage,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var parseResult = FileNameParser.Parse(file.FileName);
        if (parseResult is FileNameParseResult.Invalid invalid)
        {
            return new ReportUploadResponse(file.FileName, ReportUploadStatus.Invalid, ReportId: null, invalid.Error);
        }
        var parsed = (FileNameParseResult.Parsed)parseResult;

        // 重複と判定してから、すでにある報告書の ID を読むまでの間に、もう1人がその報告書を消すと ID を読めない。
        // そのときは同じ報告書がもう無いので、ファイルの保存から登録し直す（重複と判定したときに、保存したファイルは消している）
        for (var attempt = 1; attempt <= MaxRegisterAttempts; attempt++)
        {
            var uploadResponse = await TryRegisterReportAsync(file, parsed, db, storage, timeProvider, cancellationToken);
            if (uploadResponse is not null)
            {
                return uploadResponse;
            }
        }

        throw new InvalidOperationException(
            $"「{file.FileName}」を {MaxRegisterAttempts} 回続けて登録できませんでした。同じ報告書の登録と削除に重なり続けています。");
    }

    // 重複と判定したのに、すでにある報告書がその間に消えていたときは null を返す
    private static async Task<ReportUploadResponse?> TryRegisterReportAsync(
        IFormFile file,
        FileNameParseResult.Parsed parsed,
        AppDbContext db,
        ReportFileStorage storage,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        // 行より先にファイルを保存する。行が先だと、ファイルの保存に失敗したとき「一覧には出るのにファイルが無い報告書」が残るため
        string storedFileName;
        await using (var fileContent = file.OpenReadStream())
        {
            storedFileName = await storage.SaveAsync(fileContent, cancellationToken);
        }

        var now = JapanTime.Now(timeProvider);
        var report = new Report
        {
            FacilityName = parsed.FacilityName,
            WorkDate = parsed.WorkDate,
            SequenceNumber = parsed.SequenceNumber,
            // 受け取った名前のまま残す（正規化しない）。保存先のパスやヘッダーには使わない
            OriginalFileName = file.FileName,
            StoredFileName = storedFileName,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Reports.Add(report);

        try
        {
            // 同じ報告書があるかを先に SELECT で確かめない。確かめてから足すまでの間にもう1人の登録が割り込むと、両方が「無い」と判断するため。
            // ユニーク制約は DB が1つの操作の中で守るので、割り込みが起きても二重には入らない。
            // INSERT ... ON CONFLICT DO NOTHING を SQL で書く案は、Report に項目を足したときに SQL を直し忘れやすいので採らなかった
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            // 1回の送信の全ファイルを同じ DbContext で処理するので、失敗した行を追跡から外す。
            // 外さないと、次のファイルの SaveChangesAsync がこの行をもう一度 INSERT しようとして、後ろのファイルまで重複になる。
            // ChangeTracker.Clear() を使わないのは、ほかの追跡まで消すため
            db.Entry(report).State = EntityState.Detached;
            storage.TryDelete(storedFileName);

            var existingReportId = await db.Reports
                .Where(existing => existing.FacilityName == parsed.FacilityName
                    && existing.WorkDate == parsed.WorkDate
                    && existing.SequenceNumber == parsed.SequenceNumber)
                .Select(existing => (int?)existing.Id)
                .SingleOrDefaultAsync(cancellationToken);
            return existingReportId is null
                ? null
                : new ReportUploadResponse(file.FileName, ReportUploadStatus.Duplicate, existingReportId, Error: null);
        }
        catch
        {
            db.Entry(report).State = EntityState.Detached;
            storage.TryDelete(storedFileName);
            throw;
        }

        return new ReportUploadResponse(file.FileName, ReportUploadStatus.Registered, report.Id, Error: null);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteExtendedErrorCode: SqliteConstraintUnique };

    // 指示・備考・金額・至急・請求済みは残し、ファイルと元のファイル名と更新日時だけを変える
    private static async Task<Results<Ok<ReportResponse>, ProblemHttpResult>> ReplaceReportFile(
        int id,
        // null を許さない IFormFile にしないのは、ファイルが無いときに本文の無い 400 が自動で返り、ProblemDetails の形にならないため
        IFormFile? file,
        AppDbContext db,
        ReportFileStorage storage,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (file is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "ファイルが付いていません",
                detail: "差し替える報告書のファイルを file の名前で付けて送ってください");
        }

        var parseResult = FileNameParser.Parse(file.FileName);

        // 同じ報告書を2人が同時に差し替え、自分が読んだあとで保存名が変わっていたときは、読み直してやり直す。
        // 同じ報告書を同時に差し替えるのは、どちらも同じファイルで置き換えたい場面なので、409 にせず、あとの人の差し替えで上書きしてよい
        for (var attempt = 1; attempt <= MaxReplaceAttempts; attempt++)
        {
            // AsNoTracking にするのは、やり直すたびに DB の今の値を読むため。追跡つきだと、EF Core はすでに持っている行を
            // DB の新しい値で上書きせずに返し、ExecuteUpdateAsync もその行を書き換えないので、やり直しても古い保存名しか見えない
            var report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(target => target.Id == id, cancellationToken);
            if (report is null)
            {
                return BuildReportNotFoundProblem(id);
            }

            // 下の2つの確認はやり直しても答えが変わらないが、ループの外に出さない。
            // 無い ID には形式違いより先に 404 を返すためと、比べる相手の行を読んでから判定するため
            if (parseResult is FileNameParseResult.Invalid invalid)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "ファイル名の形式が正しくありません",
                    detail: $"{file.FileName} は報告書のファイル名の形式になっていません",
                    extensions: new Dictionary<string, object?> { ["error"] = invalid.Error.ToString() });
            }
            var parsed = (FileNameParseResult.Parsed)parseResult;

            // ファイル名の文字列どうしではなく、パーサが正規化した値で比べる。Ａ病院 と A病院 のような全角・半角だけの違いを、
            // POST で重複と判断したときと同じ基準で同じ報告書とみなすため
            if (parsed.FacilityName != report.FacilityName
                || parsed.WorkDate != report.WorkDate
                || parsed.SequenceNumber != report.SequenceNumber)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "別の報告書のファイルです",
                    detail: "施設名・作業日・連番が、差し替える報告書と同じファイルを選んでください");
            }

            // 古いファイルを先に消さない。新しいファイルの保存や行の更新に失敗したとき、行がどのファイルも指さなくなるため
            string newStoredFileName;
            await using (var fileContent = file.OpenReadStream())
            {
                newStoredFileName = await storage.SaveAsync(fileContent, cancellationToken);
            }

            int updatedCount;
            try
            {
                // 保存名も条件に入れるのは、もう1人が同時に差し替えて保存名が変わったことに気づき、消すべき古いファイルを取り違えないため
                var now = JapanTime.Now(timeProvider);
                updatedCount = await db.Reports
                    .Where(target => target.Id == id && target.StoredFileName == report.StoredFileName)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(target => target.StoredFileName, newStoredFileName)
                            .SetProperty(target => target.OriginalFileName, file.FileName)
                            .SetProperty(target => target.UpdatedAt, now),
                        cancellationToken);
            }
            catch
            {
                storage.TryDelete(newStoredFileName);
                throw;
            }

            if (updatedCount == 0)
            {
                storage.TryDelete(newStoredFileName);
                continue;
            }

            storage.TryDelete(report.StoredFileName);

            // 読んだ行（report）から作らず、DB から読み直す。ExecuteUpdateAsync は読んだ行を書き換えないので、
            // ReportResponse に更新日時などを足したとき、差し替える前の値を黙って返すようになるため
            var replacedReport = await db.Reports
                .Where(target => target.Id == id)
                .Select(ToResponse)
                .SingleOrDefaultAsync(cancellationToken);
            return replacedReport is null ? BuildReportNotFoundProblem(id) : TypedResults.Ok(replacedReport);
        }

        throw new InvalidOperationException(
            $"報告書 {id} のファイルを {MaxReplaceAttempts} 回続けて差し替えられませんでした。ほかの差し替えと重なり続けています。");
    }

    // 受け取ったときの元のファイル名でダウンロードさせる。
    // 画面が「行が無い」と「ファイルが無い」を見分けて案内を変えられるよう、404 の error を分ける
    private static async Task<Results<FileStreamHttpResult, ProblemHttpResult>> DownloadReportFile(
        int id,
        AppDbContext db,
        ReportFileStorage storage,
        HttpContext httpContext,
        // ILogger<ReportEndpoints> にしないのは、ReportEndpoints が static クラスで型引数に使えないため
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        // 差し替えは「行の保存名を変える → 古いファイルを消す」の順に動くので、古い保存名を読んだ直後に差し替えが終わると古いファイルはもう無い。
        // すぐ FileNotFound にすると、ファイルはあるのに「置き換えてください」と案内してしまうので、行を読み直して新しい保存名で開き直す。
        // 行とファイルの読み出しをロックで囲む案は、SQLite とファイルをまたぐ仕組みが要り、2人で使う規模には重いので採らなかった
        // 古い Windows では、差し替えで消されてまだ消し終わっていないファイル（削除保留。名前は残るが開けない）を開くと、
        // 無いではなく権限が無い（UnauthorizedAccessException）と返るので、これも読み直す。
        // Windows のどの版から、消したファイルの名前がすぐ消えるのが既定になったかは確かめていない（#9 で配置先の版を確かめる）
        string? unopenedStoredFileName = null;
        ExceptionDispatchInfo? accessDeniedException = null;
        for (var attempt = 1; attempt <= MaxDownloadAttempts; attempt++)
        {
            // AsNoTracking にするのは、やり直すたびに DB の今の値を読むため（ReplaceReportFile と同じ理由）
            var report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(target => target.Id == id, cancellationToken);
            if (report is null)
            {
                return BuildReportNotFoundProblem(id);
            }

            // 読み直しても保存名が同じなら、差し替えと重なったのではない
            if (report.StoredFileName == unopenedStoredFileName)
            {
                // 権限が無いのは、本当の権限の誤りなので 500 にする。404 の FileNotFound にすると、
                // 「ファイルが見つからないので置き換えてください」と案内してしまうため
                accessDeniedException?.Throw();

                // 行があるのにファイルが無いのは、フォルダを手で触ったなどの異常なので、利用者が置き換えで直す前に原因を追えるよう残す。
                // TryOpenRead の中で残さないのは、差し替えと重なっただけ（異常ではない）のときにも残ってしまうため
                loggerFactory.CreateLogger(typeof(ReportEndpoints)).LogWarning(
                    "報告書の行はあるのにファイルが見つかりません: {ReportId} {StoredFileName}",
                    id,
                    report.StoredFileName);
                return BuildReportFileNotFoundProblem(id);
            }

            FileStream? fileStream;
            try
            {
                fileStream = storage.TryOpenRead(report.StoredFileName);
            }
            catch (UnauthorizedAccessException exception)
            {
                unopenedStoredFileName = report.StoredFileName;
                // 読み直しても同じ保存名なら、元の例外をそのまま投げ直す（どこで失敗したかを残すため）
                accessDeniedException = ExceptionDispatchInfo.Capture(exception);
                continue;
            }
            if (fileStream is null)
            {
                unopenedStoredFileName = report.StoredFileName;
                accessDeniedException = null;
                continue;
            }

            // 差し替えると同じ URL で中身が変わるので、ブラウザや途中の中継サーバー（#9 の IIS など）にとっておかせない。
            // 今の応答には Last-Modified などを付けないので既定でもとっておかれない見込みだが、既定に任せず明示する
            httpContext.Response.Headers.CacheControl = "no-store";

            // Content-Disposition は自分で組み立てずフレームワークに任せる。日本語の名前は filename*=UTF-8''… の形（RFC 6266）にする必要があり、
            // " や改行の扱いを誤りやすいため。名前は施設名などから組み立て直さず、受け取ったままの元のファイル名（Ａ病院 や .DOCX のまま）を使う。
            // ストリームは応答を送り終えたあとにフレームワークが閉じる
            return TypedResults.File(
                fileStream,
                contentType: WordContentType,
                fileDownloadName: report.OriginalFileName,
                enableRangeProcessing: false);
        }

        throw new InvalidOperationException(
            $"報告書 {id} のファイルを {MaxDownloadAttempts} 回続けて開けませんでした。ほかの差し替えと重なり続けています。");
    }

    // 行を先に消し、ファイルはそのあとで消す。ファイルを先に消すと、そのあと行の削除が失敗したとき
    // 「一覧には出るのにファイルが無い」報告書が残るため（登録の「ファイルが先、行があと」と同じく、無いファイルを指す行を作らない）
    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteReport(
        int id,
        AppDbContext db,
        ReportFileStorage storage,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= MaxDeleteAttempts; attempt++)
        {
            // AsNoTracking にするのは、やり直すたびに DB の今の値を読むため（ReplaceReportFile と同じ理由）
            var report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(target => target.Id == id, cancellationToken);
            if (report is null)
            {
                return BuildReportNotFoundProblem(id);
            }

            // 保存名も条件に入れるのは、読んでから消すまでの間にもう1人が差し替えたとき、消すファイルを古い保存名で取り違えないため。
            // 取り違えると、差し替えたあとのファイルがどの行からも指されずに残る。
            // DELETE ... RETURNING で消した行の保存名を受け取る案は、ExecuteDeleteAsync が消した行の値を返せず SQL を手で書くことになるので採らなかった。
            // 追跡つきで読んで Remove する案は、主キーだけを条件にした DELETE になり、同じ取り違えが起きる
            var deletedCount = await db.Reports
                .Where(target => target.Id == id && target.StoredFileName == report.StoredFileName)
                .ExecuteDeleteAsync(cancellationToken);
            if (deletedCount == 0)
            {
                continue;
            }

            // 消せなくても 204 を返す（警告は TryDelete が残す）。行を消したので、一覧にもダウンロードにも出ず、利用者に見える結果は正しい
            storage.TryDelete(report.StoredFileName);
            return TypedResults.NoContent();
        }

        throw new InvalidOperationException(
            $"報告書 {id} を {MaxDeleteAttempts} 回続けて消せませんでした。ほかの差し替えと重なり続けています。");
    }

    // 指示・備考・金額・至急・請求済みのうち、送られた項目だけを変える。ファイルと元のファイル名は変えない
    private static async Task<Results<Ok<ReportResponse>, ProblemHttpResult>> UpdateReport(
        int id,
        // 本文を引数の型で受けないのは、「送られていない」と「null」を見分け、読めない本文も ProblemDetails の 400 にするため（ReportUpdateRequestParser）
        HttpRequest request,
        AppDbContext db,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        // 上限を超えた本文は読み切らないので、行を読む前に断る（無い ID でも 413 になる）。
        // 400 でなく 413 にするのは、アップロードの上限超え（RequestSizeLimitAttribute でサーバーが返す）と同じ
        // 「大きすぎる」を、同じ状態コードで返すため
        var body = await ReadBodyWithinLimitAsync(request, cancellationToken);
        if (body is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                title: UpdateRequestTooLargeTitle,
                detail: $"本文は {MaxUpdateRequestBytes} バイトまでにしてください");
        }
        var parseResult = ParseUpdateRequest(request, body);

        // 読んでから書くまでの間にもう1人が値を変えていたら、読み直して判定からやり直す。
        // 先に読んだ値で判定したまま書くと、もう1人が指示を請求なしに変えた行へ、見積書なしで判定した金額を書き込み、
        // 「請求なしなのに金額がある」行ができる（組み合わせの決まりは CHECK 制約では守っていない。docs/conventions/db.md）
        for (var attempt = 1; attempt <= MaxUpdateAttempts; attempt++)
        {
            // AsNoTracking にするのは、やり直すたびに DB の今の値を読むため（ReplaceReportFile と同じ理由）
            var report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(target => target.Id == id, cancellationToken);
            if (report is null)
            {
                return BuildReportNotFoundProblem(id);
            }

            // 本文の誤りはやり直しても変わらないが、ループの外に出さない。無い ID には本文の誤りより先に 404 を返すため（ReplaceReportFile と同じ順）
            if (parseResult is ReportUpdateRequestParseResult.Invalid invalid)
            {
                return BuildInvalidUpdateRequestProblem(invalid.Detail);
            }
            var updateRequest = ((ReportUpdateRequestParseResult.Parsed)parseResult).Request;

            var current = new ReportBillingFields(report.BillingInstruction, report.Note, report.Amount, report.IsUrgent, report.IsBilled);
            var updateResult = ReportService.ApplyUpdate(current, updateRequest);
            if (updateResult is ReportUpdateResult.Rejected rejected)
            {
                return BuildInvalidUpdateRequestProblem(DescribeUpdateError(rejected.Error));
            }
            var updatedFields = ((ReportUpdateResult.Updated)updateResult).Fields;

            // 条件を指示だけでなく5項目すべてにするのは、5項目すべてを書き込むため。指示だけを条件にすると、
            // もう1人が同時に変えた至急などを、こちらが読んだ古い値で上書きする。
            // EF Core は null の値との == を IS NULL の SQL にするので、null の項目も「読んだときのまま」として比べられる。
            // 同時実行トークン（IsConcurrencyToken）を使わないのは、モデルが変わってマイグレーションが要るため
            var now = JapanTime.Now(timeProvider);
            var updatedCount = await db.Reports
                .Where(target => target.Id == id
                    && target.BillingInstruction == report.BillingInstruction
                    && target.Note == report.Note
                    && target.Amount == report.Amount
                    && target.IsUrgent == report.IsUrgent
                    && target.IsBilled == report.IsBilled)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(target => target.BillingInstruction, updatedFields.BillingInstruction)
                        .SetProperty(target => target.Note, updatedFields.Note)
                        .SetProperty(target => target.Amount, updatedFields.Amount)
                        .SetProperty(target => target.IsUrgent, updatedFields.IsUrgent)
                        .SetProperty(target => target.IsBilled, updatedFields.IsBilled)
                        // 値が変わらない送信でも更新日時は変える。「送った」ことを残す決まりにして、値を比べる処理を持たないため
                        .SetProperty(target => target.UpdatedAt, now),
                    cancellationToken);
            if (updatedCount == 0)
            {
                continue;
            }

            // 画面は返った1件で行を置き換え、サーバーで消した備考・金額を反映する。
            // updatedFields から作らず DB から読み直すのは ReplaceReportFile と同じ理由
            var updatedReport = await db.Reports
                .Where(target => target.Id == id)
                .Select(ToResponse)
                .SingleOrDefaultAsync(cancellationToken);
            return updatedReport is null ? BuildReportNotFoundProblem(id) : TypedResults.Ok(updatedReport);
        }

        throw new InvalidOperationException(
            $"報告書 {id} を {MaxUpdateAttempts} 回続けて変えられませんでした。ほかの変更と重なり続けています。");
    }

    // 上限を超えたら null。RequestSizeLimitAttribute を使わないのは、上限を守るのがサーバー（Kestrel・IIS・テストの TestServer）しだいで、
    // TestServer では効かず、413 になることをテストで確かめられないため
    private static async Task<byte[]?> ReadBodyWithinLimitAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxUpdateRequestBytes)
        {
            return null;
        }

        // Content-Length が無い送信（chunked）もあるので、届いた量を数えながら読み、上限を1バイトでも超えたら読むのをやめる
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int readCount;
        while ((readCount = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + readCount > MaxUpdateRequestBytes)
            {
                return null;
            }
            buffer.Write(chunk, 0, readCount);
        }
        return buffer.ToArray();
    }

    private static ReportUpdateRequestParseResult ParseUpdateRequest(HttpRequest request, byte[] body)
    {
        // JSON 以外の形（text/plain など）も断る。よそのサイトからの PATCH は事前の確認と Origin の確認で止まるが、
        // その2つに頼らず、JSON として読む前提を入口で確かめておくため（二重の守り）。
        // 415 にしないのは、api.md の「入力が間違っているとき 400」にそろえるため
        if (!request.HasJsonContentType())
        {
            return new ReportUpdateRequestParseResult.Invalid("Content-Type を application/json にして送ってください");
        }

        try
        {
            // 同じ項目名が2回あると、どちらの値で判定したかがライブラリの決め方しだいになるので断る。既定値に任せず明示する
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return ReportUpdateRequestParser.Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return new ReportUpdateRequestParseResult.Invalid("本文を JSON として読めません。同じ項目名を2回送っていないかも確かめてください");
        }
        catch (InvalidOperationException)
        {
            // "\ud800" のような対になっていないサロゲートは、JSON としては読めるが、項目名や値を文字列として取り出すときに例外になる。
            // 項目ごとに捕まえず入口の1か所で捕まえるのは、項目を足したときの捕まえ忘れで 500 にしないため
            return new ReportUpdateRequestParseResult.Invalid("項目名か値に、文字として読めない並び（対になっていないサロゲートなど）があります");
        }
    }

    private static string DescribeUpdateError(ReportUpdateError error) => error switch
    {
        ReportUpdateError.NoteNotAllowed => "備考は、指示が見積書ありか見積書なしのときだけ入れられます",
        ReportUpdateError.NoteTooLong => $"備考は {ReportService.MaxNoteLength} 文字までにしてください",
        ReportUpdateError.NegativeAmount => "金額は 0 以上にしてください",
        ReportUpdateError.AmountNotAllowed => "金額は、指示が見積書なしのときだけ入れられます",
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, null),
    };

    private static ProblemHttpResult BuildInvalidUpdateRequestProblem(string detail) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: InvalidUpdateRequestTitle,
            detail: detail);

    private static ProblemHttpResult BuildReportNotFoundProblem(int id) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "報告書が見つかりません",
            detail: $"ID が {id} の報告書はありません",
            extensions: new Dictionary<string, object?> { ["error"] = ReportNotFoundErrorCode });

    // 状態コードを 500 に分けないのは、ディスクのエラーなどほかの 500 と見分けられなくなるため（api.md の「見つからないときは 404」のまま、error で分ける）
    private static ProblemHttpResult BuildReportFileNotFoundProblem(int id) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "報告書のファイルが見つかりません",
            detail: $"ID が {id} の報告書のファイルがありません。同じ報告書をもう一度上げて置き換えてください",
            extensions: new Dictionary<string, object?> { ["error"] = FileNotFoundErrorCode });
}