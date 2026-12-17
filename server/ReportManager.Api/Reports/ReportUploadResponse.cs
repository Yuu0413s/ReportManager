namespace ReportManager.Api.Reports;

public enum ReportUploadStatus
{
    Registered,
    Duplicate,
    Invalid,
}

// 状態ごとに別の型にして JSON の多態で返す形は採らなかった。System.Text.Json の多態の設定と、画面側の型の分岐が増えるため
public sealed record ReportUploadResponse(
    // 受け取ったファイル名をそのまま返す（正規化しない）。画面が表示に使うだけで、結果と送ったファイルの組み合わせには使わない
    string FileName,
    ReportUploadStatus Status,
    // Registered: 新しい報告書の ID / Duplicate: すでにある報告書の ID / Invalid: null
    int? ReportId,
    // Invalid のときだけ理由が入る。日本語の文にせず種類の名前で返し、文言は画面が決める
    FileNameError? Error);