namespace ReportManager.Api.Reports;

public sealed record ReportBillingFields(
    BillingInstruction? BillingInstruction,
    string? Note,
    int? Amount,
    bool IsUrgent,
    bool IsBilled);

public enum ReportUpdateError
{
    NoteNotAllowed,
    NoteTooLong,
    NegativeAmount,
    AmountNotAllowed,
}

public abstract record ReportUpdateResult
{
    private ReportUpdateResult() { }

    public sealed record Updated(ReportBillingFields Fields) : ReportUpdateResult;

    public sealed record Rejected(ReportUpdateError Error) : ReportUpdateResult;
}

public static class ReportService
{
    // DB の CHECK 制約（AppDbContext の CK_Reports_Note_Length）と同じ値
    public const int MaxNoteLength = 5000;

    // 「変える前の指示」と「変えたあとの指示」の組み合わせ（4×4）を並べず、変えたあとの指示だけで、入れられる値と消す値を決める。
    // 組み合わせを if や表で並べると、「見積書あり → 未選択」のような設計メモの表に無い組み合わせを書き忘れ、未選択なのに備考が残る行ができるため
    public static ReportUpdateResult ApplyUpdate(ReportBillingFields current, ReportUpdateRequest request)
    {
        var billingInstruction = request.HasBillingInstruction ? request.BillingInstruction : current.BillingInstruction;
        var canHaveNote = billingInstruction is BillingInstruction.WithEstimate or BillingInstruction.WithoutEstimate;
        var canHaveAmount = billingInstruction is BillingInstruction.WithoutEstimate;

        // null（消す）はどの指示でも決まりを崩さないので断らない。断るのは null 以外の値を送ったときだけ
        var requestedNote = request.HasNote ? NormalizeNote(request.Note) : null;
        if (requestedNote is not null)
        {
            if (!canHaveNote)
            {
                return new ReportUpdateResult.Rejected(ReportUpdateError.NoteNotAllowed);
            }
            // string.Length で数えないのは、絵文字1つを2と数え、DB の length() と画面の Array.from（どちらもコードポイントで数える）とずれるため
            if (requestedNote.EnumerateRunes().Count() > MaxNoteLength)
            {
                return new ReportUpdateResult.Rejected(ReportUpdateError.NoteTooLong);
            }
        }

        if (request is { HasAmount: true, Amount: { } requestedAmount })
        {
            if (requestedAmount < 0)
            {
                return new ReportUpdateResult.Rejected(ReportUpdateError.NegativeAmount);
            }
            if (!canHaveAmount)
            {
                return new ReportUpdateResult.Rejected(ReportUpdateError.AmountNotAllowed);
            }
        }

        var note = request.HasNote ? requestedNote : current.Note;
        var amount = request.HasAmount ? request.Amount : current.Amount;
        return new ReportUpdateResult.Updated(new ReportBillingFields(
            billingInstruction,
            canHaveNote ? note : null,
            canHaveAmount ? amount : null,
            request.IsUrgent ?? current.IsUrgent,
            request.IsBilled ?? current.IsBilled));
    }

    // 空白だけの備考は、一覧で「-」（備考なし）と見分けがつかないので null にする。
    // それ以外は Trim しない。改行で整えた備考の形を変えないため
    private static string? NormalizeNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note;
}