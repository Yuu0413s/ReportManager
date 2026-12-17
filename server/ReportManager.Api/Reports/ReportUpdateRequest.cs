namespace ReportManager.Api.Reports;

// 送られた項目だけを表す。Has〜 が false の項目は「変えない」、true で値が null の項目は「消す」。
// record に null 許容の項目を並べるだけの形にしないのは、「送られていない」と「null が送られた」を区別できず、
// 至急だけを変える送信で備考が消えてしまうため
public sealed record ReportUpdateRequest(
    bool HasBillingInstruction,
    BillingInstruction? BillingInstruction,
    bool HasNote,
    string? Note,
    bool HasAmount,
    int? Amount,
    // 至急・請求済みには「消す」が無いので、null を「変えない」に使う
    bool? IsUrgent,
    bool? IsBilled);

public abstract record ReportUpdateRequestParseResult
{
    private ReportUpdateRequestParseResult() { }

    public sealed record Parsed(ReportUpdateRequest Request) : ReportUpdateRequestParseResult;

    public sealed record Invalid(string Detail) : ReportUpdateRequestParseResult;
}