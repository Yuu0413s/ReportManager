using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public class FileNameParserTests
{
    private static readonly DateOnly WorkDate = new(2026, 12, 16);

    // ---- 読み取れるもの ----

    [Fact]
    public void 連番の無いファイル名から施設名と作業日を取り出し連番を0にする()
    {
        var parseResult = FileNameParser.Parse("作業報告書_A病院_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("A病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 連番付きのファイル名から連番を取り出す()
    {
        var parseResult = FileNameParser.Parse("作業報告書_A病院_20261216-2.docx");

        Assert.Equal(new FileNameParseResult.Parsed("A病院", WorkDate, 2), parseResult);
    }

    [Theory]
    [InlineData("作業報告書_A病院_20261216-1.docx", 1)] // 受け付ける最小
    [InlineData("作業報告書_A病院_20261216-2147483647.docx", 2147483647)] // int の最大値
    public void 連番が1からintの最大値までなら読み取れる(string fileName, int expectedSequenceNumber)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Parsed("A病院", WorkDate, expectedSequenceNumber), parseResult);
    }

    [Fact]
    public void 施設名に下線を含むファイル名から下線ごと施設名を取り出す()
    {
        var parseResult = FileNameParser.Parse("作業報告書_A_B病院_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("A_B病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 全角英字の施設名を半角にそろえる()
    {
        var parseResult = FileNameParser.Parse("作業報告書_Ａ病院_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("A病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 半角カナの施設名を全角カナにそろえる()
    {
        var parseResult = FileNameParser.Parse("作業報告書_ｶﾞｽ病院_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("ガス病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 区切りと日付と拡張子が全角でも読み取れる()
    {
        var parseResult = FileNameParser.Parse("作業報告書＿A病院＿２０２６１２１６－２．ｄｏｃｘ");

        Assert.Equal(new FileNameParseResult.Parsed("A病院", WorkDate, 2), parseResult);
    }

    [Theory]
    [InlineData("作業報告書_ A病院 _20261216.docx")] // 半角空白
    [InlineData("作業報告書_　A病院　_20261216.docx")] // 全角空白
    [InlineData("作業報告書_\tA病院\t_20261216.docx")] // タブ
    public void 施設名の前後の空白を取り除く(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Parsed("A病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 施設名の途中の空白は残す()
    {
        var parseResult = FileNameParser.Parse("作業報告書_A 病院_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("A 病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 濁点が分かれた施設名を1文字の濁点の施設名と同じにする()
    {
        // 入力は Mac で作ったファイル名の形（「か」U+304B ＋ 結合用の濁点 U+3099）。
        // エディタが1文字にまとめてしまわないよう、見た目ではなく \u で書く。
        // 期待値は1文字の「が」U+304C で書く（Parse した結果どうしを比べると、両方分かれたままでも通ってしまうため）
        var parseResult = FileNameParser.Parse("作業報告書_\u304B\u3099ス病院_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("\u304Cス病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void サロゲートペアの漢字を含む施設名を読み取れる()
    {
        // 「𠮷」U+20BB7 は char 2つで1文字になる普通の漢字。使えない文字として弾かないことを確かめる
        var parseResult = FileNameParser.Parse("作業報告書_\U00020BB7野家_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("\U00020BB7野家", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 異体字セレクタ付きの漢字の施設名をそのまま読み取れる()
    {
        // 「葛」＋異体字セレクタ U+E0100 は、字形を正しく指定した施設名なので弾かない（空白に見える文字だけを弾くと決めた）
        var parseResult = FileNameParser.Parse("作業報告書_\u845B\U000E0100城病院_20261216.docx");

        Assert.Equal(new FileNameParseResult.Parsed("\u845B\U000E0100城病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void 拡張子が大文字でも読み取れる()
    {
        var parseResult = FileNameParser.Parse("作業報告書_A病院_20261216.DOCX");

        Assert.Equal(new FileNameParseResult.Parsed("A病院", WorkDate, 0), parseResult);
    }

    [Fact]
    public void うるう年の2月29日を読み取れる()
    {
        var parseResult = FileNameParser.Parse("作業報告書_A病院_20240229.docx");

        Assert.Equal(new FileNameParseResult.Parsed("A病院", new DateOnly(2024, 2, 29), 0), parseResult);
    }

    // ---- 形式違い ----

    [Theory]
    [InlineData("作業報告書_A病院_20261216.doc")]
    [InlineData("作業報告書_A病院_20261216.pdf")]
    [InlineData("作業報告書_A病院_20261216")]
    [InlineData("作業報告書_A病院_20261216.docx.pdf")]
    [InlineData("作業報告書_A病院_20261216.docxx")]
    [InlineData("")]
    public void 拡張子がdocxでないと拡張子違いになる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.InvalidExtension), parseResult);
    }

    [Theory]
    [InlineData("報告書_A病院_20261216.docx")]
    [InlineData("作業報告書A病院_20261216.docx")]
    [InlineData("A病院_20261216.docx")]
    public void 先頭が作業報告書_でないと先頭違いになる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.InvalidPrefix), parseResult);
    }

    [Theory]
    [InlineData("作業報告書_A病院_2026121.docx")] // 7桁
    [InlineData("作業報告書_A病院_202612161.docx")] // 9桁
    [InlineData("作業報告書_A病院_2026121a.docx")] // 数字でない文字を含む
    [InlineData("作業報告書_A病院.docx")] // 日付の部分が無い
    [InlineData("作業報告書_A病院_٢٠٢٦١٢١٦.docx")] // アラビア数字の 20261216
    public void 日付が8桁の数字でないと日付の形式違いになる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.InvalidDateFormat), parseResult);
    }

    [Theory]
    [InlineData("作業報告書_A病院_20261332.docx")] // 13月32日
    [InlineData("作業報告書_A病院_20260230.docx")] // 2月30日
    [InlineData("作業報告書_A病院_20250229.docx")] // うるう年でない年の2月29日
    [InlineData("作業報告書_A病院_00000101.docx")] // 0年
    public void 存在しない日付だと存在しない日付になる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.NonexistentDate), parseResult);
    }

    [Theory]
    [InlineData("作業報告書__20261216.docx")] // 施設名が無い
    [InlineData("作業報告書_ _20261216.docx")] // 半角空白だけ
    [InlineData("作業報告書_　_20261216.docx")] // 全角空白だけ
    [InlineData("作業報告書_20261216.docx")] // 施設名と日付の区切りが無い
    public void 施設名が空だと施設名が空になる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.EmptyFacilityName), parseResult);
    }

    [Theory]
    [InlineData("作業報告書_A病院_20261216-0.docx")]
    [InlineData("作業報告書_A病院_20261216-01.docx")] // 先頭が 0
    [InlineData("作業報告書_A病院_20261216-a.docx")]
    [InlineData("作業報告書_A病院_20261216-.docx")] // 空
    [InlineData("作業報告書_A病院_20261216-1-2.docx")]
    [InlineData("作業報告書_A病院_20261216-99999999999.docx")] // int に収まらない
    [InlineData("作業報告書_A病院_20261216-2147483648.docx")] // int の最大値＋1
    [InlineData("作業報告書_A病院_20261216-+1.docx")]
    [InlineData("作業報告書_A病院_20261216-٣.docx")] // アラビア数字の 3
    public void 連番がintに収まる1以上の整数で先頭が0でない形でないと連番の形式違いになる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.InvalidSequenceNumber), parseResult);
    }

    [Theory]
    [InlineData("報告書_A病院_20261332.doc", FileNameError.InvalidExtension)] // 拡張子・先頭・日付
    [InlineData("報告書__20261332.docx", FileNameError.InvalidPrefix)] // 先頭・日付・施設名
    [InlineData("作業報告書__20261332.docx", FileNameError.NonexistentDate)] // 日付・施設名
    [InlineData("作業報告書_A\u200B病院_20261332.docx", FileNameError.NonexistentDate)] // 日付・施設名の文字
    public void 理由が複数あるときは先に確かめる理由を返す(string fileName, FileNameError expectedError)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(expectedError), parseResult);
    }

    // 見えない文字や改行が入った施設名を別の施設として登録しないため、前後の空白を取ったあとに残っていれば形式違いにする
    [Theory]
    [InlineData("作業報告書_A\n病院_20261216.docx")] // 改行（制御文字）
    [InlineData("作業報告書_A\0病院_20261216.docx")] // NUL（制御文字）
    [InlineData("作業報告書_A\t病院_20261216.docx")] // 途中のタブ（制御文字。前後のタブは取り除かれる）
    [InlineData("作業報告書_A\u200B病院_20261216.docx")] // ゼロ幅スペース（書式文字）
    [InlineData("作業報告書_\u200BA病院_20261216.docx")] // 先頭のゼロ幅スペース（Trim では取れない）
    [InlineData("作業報告書_\uFEFFA病院_20261216.docx")] // BOM（書式文字）
    [InlineData("作業報告書_A\u202E病院_20261216.docx")] // 表示方向を右から左に変える文字（書式文字）
    [InlineData("作業報告書_A\uFFFD病院_20261216.docx")] // 文字化け記号
    [InlineData("作業報告書_\u200B_20261216.docx")] // ゼロ幅スペースだけ（空とは判定されない）
    [InlineData("作業報告書_A\U000E0001病院_20261216.docx")] // BMP の外の書式文字（タグ文字。char 2つで1文字）
    [InlineData("作業報告書_A\u2028病院_20261216.docx")] // 行区切り
    [InlineData("作業報告書_A\u2029病院_20261216.docx")] // 段落区切り
    public void 施設名に制御文字か書式文字か行区切りか段落区切りか文字化け記号を含むと使えない文字の形式違いになる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.InvalidFacilityNameCharacter), parseResult);
    }

    // 分類は文字・結合文字・記号だが空白に見える文字。施設名がこれだけだと、見た目が空の施設が登録されてしまう
    [Theory]
    [InlineData("作業報告書_\u3164_20261216.docx")] // ハングルの埋め字（NFKC で U+1160 になる）
    [InlineData("作業報告書_\uFFA0_20261216.docx")] // 半角のハングルの埋め字（NFKC で U+1160 になる）
    [InlineData("作業報告書_\u115F_20261216.docx")] // ハングルの初声の埋め字
    [InlineData("作業報告書_\u1160_20261216.docx")] // ハングルの中声の埋め字
    [InlineData("作業報告書_\u2800_20261216.docx")] // 点字の空白
    [InlineData("作業報告書_A\u3164病院_20261216.docx")] // 途中のハングルの埋め字
    [InlineData("作業報告書_A\u034F病院_20261216.docx")] // 結合用の見えない記号（CGJ）
    public void 施設名に空白に見える文字を含むと使えない文字の形式違いになる(string fileName)
    {
        var parseResult = FileNameParser.Parse(fileName);

        Assert.Equal(new FileNameParseResult.Invalid(FileNameError.InvalidFacilityNameCharacter), parseResult);
    }

    // ---- 呼ぶ側の誤り ----

    [Fact]
    public void nullを渡すと例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => FileNameParser.Parse(null!));
    }

    [Fact]
    public void 相方のいないサロゲートを含む文字列を渡すと例外になる()
    {
        // UTF-16 として壊れた文字列。アップロードで届くファイル名では U+FFFD に置き換わるため、呼ぶ側のプログラムの誤りとして扱う
        var brokenFileName = "作業報告書_A" + (char)0xD800 + "病院_20261216.docx";

        Assert.Throws<ArgumentException>(() => FileNameParser.Parse(brokenFileName));
    }
}