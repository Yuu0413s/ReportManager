using System.Globalization;
using System.Text;

namespace ReportManager.Api.Reports;

public enum FileNameError
{
    InvalidExtension,
    InvalidPrefix,
    InvalidDateFormat,
    NonexistentDate,
    InvalidSequenceNumber,
    EmptyFacilityName,
}

public abstract record FileNameParseResult
{
    private FileNameParseResult() { }

    public sealed record Parsed(string FacilityName, DateOnly WorkDate, int SequenceNumber) : FileNameParseResult;

    public sealed record Invalid(FileNameError Error) : FileNameParseResult;
}

public static class FileNameParser
{
    private const string Prefix = "作業報告書_";
    private const string Extension = ".docx";

    // 形式違いは利用者が普通に起こすので例外にせず、理由を結果に入れて返す。
    // 理由が複数あっても、FileNameError の並び順で最初に見つかった1つだけを返す
    public static FileNameParseResult Parse(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        // 施設名だけでなく名前全体を NFKC で正規化してから読む。
        // 施設名だけだと、区切り・日付・拡張子が全角の名前（＿２０２６１２１６．ｄｏｃｘ）が先頭違い・拡張子違いになるため
        var normalized = fileName.Normalize(NormalizationForm.FormKC);

        if (!normalized.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            return new FileNameParseResult.Invalid(FileNameError.InvalidExtension);
        }
        var body = normalized[..^Extension.Length];

        if (!body.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return new FileNameParseResult.Invalid(FileNameError.InvalidPrefix);
        }
        var contents = body[Prefix.Length..];

        // 最初の `_` ではなく最後の `_` で分ける。施設名に `_` が入る名前（A_B病院）も読めるようにするため。
        // `_` が無い名前（作業報告書_20261216.docx）は、施設名を書き忘れたものとして施設名を空にする
        var lastUnderscoreIndex = contents.LastIndexOf('_');
        var facilityPart = lastUnderscoreIndex < 0 ? "" : contents[..lastUnderscoreIndex];
        var datePart = contents[(lastUnderscoreIndex + 1)..];

        // 連番は最初の `-` から後ろ。最後の `-` で分けると `-1-2` が「日付が8桁でない」にずれるため
        var hyphenIndex = datePart.IndexOf('-');
        var dateText = hyphenIndex < 0 ? datePart : datePart[..hyphenIndex];
        var sequenceText = hyphenIndex < 0 ? null : datePart[(hyphenIndex + 1)..];

        // char.IsDigit ではなく IsAsciiDigit を使う。NFKC を通してもアラビア数字（٢٠٢٦…）は残り、IsDigit はそれも数字とみなすため
        if (dateText.Length != 8 || !dateText.All(char.IsAsciiDigit))
        {
            return new FileNameParseResult.Invalid(FileNameError.InvalidDateFormat);
        }
        if (!DateOnly.TryParseExact(dateText, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var workDate))
        {
            return new FileNameParseResult.Invalid(FileNameError.NonexistentDate);
        }

        var sequenceNumber = 0;
        if (sequenceText is not null)
        {
            var parsedSequenceNumber = ParseSequenceNumber(sequenceText);
            if (parsedSequenceNumber is null)
            {
                return new FileNameParseResult.Invalid(FileNameError.InvalidSequenceNumber);
            }
            sequenceNumber = parsedSequenceNumber.Value;
        }

        // 施設名は「先頭」と「日付部分」の間として決まるので、両端を確かめ終えてから判定する
        var facilityName = facilityPart.Trim();
        if (facilityName.Length == 0)
        {
            return new FileNameParseResult.Invalid(FileNameError.EmptyFacilityName);
        }

        return new FileNameParseResult.Parsed(facilityName, workDate, sequenceNumber);
    }

    // 連番として正しくなければ null を返す
    private static int? ParseSequenceNumber(string sequenceText)
    {
        // 先頭の 0 を認めない。`-0` は連番なしと、`-01` は `-1` と同じ報告書を指してしまうため
        if (sequenceText.Length == 0 || sequenceText[0] == '0' || !sequenceText.All(char.IsAsciiDigit))
        {
            return null;
        }

        // NumberStyles.None を明示する。既定の Integer だと `+1` や前後の空白を受け付けるため。
        // ここまでで数字だけと分かっているので、残るのは int に収まるかどうかの判定
        return int.TryParse(sequenceText, NumberStyles.None, CultureInfo.InvariantCulture, out var sequenceNumber)
            ? sequenceNumber
            : null;
    }
}