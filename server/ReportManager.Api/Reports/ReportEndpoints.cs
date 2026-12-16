using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

using ReportManager.Api.Data;

namespace ReportManager.Api.Reports;

public static class ReportEndpoints
{
    private const string NewestFirst = "newest";
    private const string OldestFirst = "oldest";

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/reports", ListReports);
        endpoints.MapGet("/api/facilities", ListFacilities);
        return endpoints;
    }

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
            .Select(report => new ReportResponse(
                report.Id,
                report.FacilityName,
                report.WorkDate,
                report.SequenceNumber,
                report.BillingInstruction,
                report.Note,
                report.Amount,
                report.IsUrgent,
                report.IsBilled))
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
}