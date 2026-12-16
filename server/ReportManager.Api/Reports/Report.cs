namespace ReportManager.Api.Reports;

public enum BillingInstruction
{
    NoBilling,
    WithEstimate,
    WithoutEstimate,
}

public class Report
{
    public int Id { get; set; }
    public required string FacilityName { get; set; }
    public DateOnly WorkDate { get; set; }
    public int SequenceNumber { get; set; }
    public required string OriginalFileName { get; set; }
    public required string StoredFileName { get; set; }
    public BillingInstruction? BillingInstruction { get; set; }
    public string? Note { get; set; }
    public int? Amount { get; set; }
    public bool IsUrgent { get; set; }
    public bool IsBilled { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}