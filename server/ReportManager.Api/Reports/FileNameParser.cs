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
    InvalidFacilityNameCharacter,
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
    private const string DateFormat = "yyyyMMdd";

    // 分類は文字（Lo）・結合文字（Mn）・記号（So）だが、空白に見える文字。施設名がこれだけだと見た目が空の施設が登録されるので弾く。
    // ハングルの埋め字 U+3164・U+FFA0 は NFKC で U+1160 になるので、ここには入れていない。
    // 異体字セレクタ（U+FE00〜 など）も見えないが入れない。「葛」＋U+E0100 のように字形を正しく指定した施設名まで弾いてしまうため
    private static readonly Rune[] BlankLookingRunes =
    [
        new(0x034F), // 結合用の見えない記号（CGJ）
        new(0x115F), // ハングルの初声の埋め字
        new(0x1160), // ハングルの中声の埋め字
        new(0x2800), // 点字の空白
    ];

    // 形式違いは利用者が普通に起こすので例外にせず、理由を結果に入れて返す。
    // 理由が複数あっても、確かめる順（拡張子 → 先頭 → 日付の形 → 日付の存在 → 連番 → 施設名が空か → 施設名の文字）で最初に見つかった1つだけを返す。
    // 例外にするのは呼ぶ側の誤りだけ: null と、UTF-16 として壊れた文字列（相方のいないサロゲート。Normalize が ArgumentException を投げる）。
    // 後者はアップロードで届くファイル名では U+FFFD に置き換わるので、利用者の入力からは起きない
    public static FileNameParseResult Parse(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        // 施設名だけでなく名前全体を NFKC で正規化してから読む。
        // 施設名だけだと、区切り・日付・拡張子が全角の名前（＿２０２６１２１６．ｄｏｃｘ）が先頭違い・拡張子違いになるため
        var normalizedFileName = fileName.Normalize(NormalizationForm.FormKC);

        if (!normalizedFileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            return new FileNameParseResult.Invalid(FileNameError.InvalidExtension);
        }
        var nameWithoutExtension = normalizedFileName[..^Extension.Length];

        if (!nameWithoutExtension.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return new FileNameParseResult.Invalid(FileNameError.InvalidPrefix);
        }
        var facilityAndDateText = nameWithoutExtension[Prefix.Length..];

        // 最初の `_` ではなく最後の `_` で分ける。施設名に `_` が入る名前（A_B病院）も読めるようにするため。
        // `_` が無い名前（作業報告書_20261216.docx）は、施設名を書き忘れたものとして施設名を空にする
        var lastUnderscoreIndex = facilityAndDateText.LastIndexOf('_');
        var facilityText = lastUnderscoreIndex < 0 ? "" : facilityAndDateText[..lastUnderscoreIndex];
        var dateAndSequenceText = facilityAndDateText[(lastUnderscoreIndex + 1)..];

        // 連番は最初の `-` から後ろ。最後の `-` で分けると `-1-2` が「日付が8桁でない」にずれるため
        var hyphenIndex = dateAndSequenceText.IndexOf('-');
        var dateText = hyphenIndex < 0 ? dateAndSequenceText : dateAndSequenceText[..hyphenIndex];
        var sequenceText = hyphenIndex < 0 ? null : dateAndSequenceText[(hyphenIndex + 1)..];

        // char.IsDigit ではなく IsAsciiDigit を使う。NFKC を通してもアラビア数字（٢٠٢٦…）は残り、IsDigit はそれも数字とみなすため
        if (dateText.Length != DateFormat.Length || !dateText.All(char.IsAsciiDigit))
        {
            return new FileNameParseResult.Invalid(FileNameError.InvalidDateFormat);
        }
        if (!DateOnly.TryParseExact(dateText, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var workDate))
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
        var facilityName = facilityText.Trim();
        if (facilityName.Length == 0)
        {
            return new FileNameParseResult.Invalid(FileNameError.EmptyFacilityName);
        }
        if (facilityName.EnumerateRunes().Any(IsForbiddenInFacilityName))
        {
            return new FileNameParseResult.Invalid(FileNameError.InvalidFacilityNameCharacter);
        }

        return new FileNameParseResult.Parsed(facilityName, workDate, sequenceNumber);
    }

    // 改行や見えない文字（ゼロ幅スペースなど）が入った「A病院」を、見た目が同じ別の施設として登録しないため。
    // 行区切り・段落区切りは制御文字ではないが、改行として表示されるので一緒に弾く。
    // U+FFFD を含めるのは、文字コードの食い違いで化けた名前をそのまま登録しないため。
    // char ではなく Rune で見るのは、BMP の外にある書式文字（U+E0001 など）を取りこぼさないため（char ごとだと、2つに分かれた片方ずつが「サロゲート」に分類され、書式文字として判定されない）
    private static bool IsForbiddenInFacilityName(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator
        || rune == Rune.ReplacementChar
        || BlankLookingRunes.Contains(rune);

    // 連番として正しくなければ null を返す
    private static int? ParseSequenceNumber(string sequenceText)
    {
        // 先頭の 0 を認めない。`-0` は連番なしと、`-01` は `-1` と同じ報告書を指してしまうため
        if (sequenceText.Length == 0 || sequenceText[0] == '0' || !sequenceText.All(char.IsAsciiDigit))
        {
            return null;
        }

        // 上の IsAsciiDigit と重なるが、NumberStyles.None も明示して二重に防ぐ（既定の Integer だと `+1` や前後の空白を受け付けるため）。
        // どちらか一方を外しても `+1`・空白・ASCII 以外の数字が連番として通らないようにしている。ここで新たに弾くのは int に収まらない値
        return int.TryParse(sequenceText, NumberStyles.None, CultureInfo.InvariantCulture, out var sequenceNumber)
            ? sequenceNumber
            : null;
    }
}