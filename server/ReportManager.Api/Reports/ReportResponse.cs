namespace ReportManager.Api.Reports;

// Report をそのまま返さないのは、保存用のファイル名（StoredFileName）を画面に出さないためと、
// Report に項目を足したときに API の形が黙って変わらないようにするため
public sealed record ReportResponse(
    int Id,
    string FacilityName,
    DateOnly WorkDate,
    int SequenceNumber,
    BillingInstruction? BillingInstruction,
    string? Note,
    int? Amount,
    bool IsUrgent,
    bool IsBilled);