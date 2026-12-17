using System.Text.Json;

using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public class ReportUpdateRequestParserTests
{
    // ---- 読み取れるもの ----

    [Fact]
    public void 五項目すべてに値が入った本文を読むと五項目の値とHasがtrueの要求になる()
    {
        var parseResult = Parse("""
            {"billingInstruction": "WithoutEstimate", "note": "備考です", "amount": 12000, "isUrgent": true, "isBilled": false}
            """);

        Assert.Equal(
            new ReportUpdateRequestParseResult.Parsed(new ReportUpdateRequest(
                HasBillingInstruction: true, BillingInstruction.WithoutEstimate,
                HasNote: true, "備考です",
                HasAmount: true, 12000,
                IsUrgent: true,
                IsBilled: false)),
            parseResult);
    }

    [Theory]
    [InlineData("NoBilling", BillingInstruction.NoBilling)]
    [InlineData("WithEstimate", BillingInstruction.WithEstimate)]
    [InlineData("WithoutEstimate", BillingInstruction.WithoutEstimate)]
    public void 指示の三つの値をそれぞれ読める(string json, BillingInstruction expected)
    {
        var parseResult = Parse($$"""{"billingInstruction": "{{json}}"}""");

        var parsed = Assert.IsType<ReportUpdateRequestParseResult.Parsed>(parseResult);
        Assert.True(parsed.Request.HasBillingInstruction);
        Assert.Equal(expected, parsed.Request.BillingInstruction);
    }

    [Fact]
    public void 指示と備考と金額にnullを送るとHasがtrueで値がnullの要求になる()
    {
        var parseResult = Parse("""{"billingInstruction": null, "note": null, "amount": null}""");

        Assert.Equal(
            new ReportUpdateRequestParseResult.Parsed(new ReportUpdateRequest(
                HasBillingInstruction: true, BillingInstruction: null,
                HasNote: true, Note: null,
                HasAmount: true, Amount: null,
                IsUrgent: null,
                IsBilled: null)),
            parseResult);
    }

    [Fact]
    public void 至急だけを送るとほかの項目のHasはfalseで請求済みはnullになる()
    {
        var parseResult = Parse("""{"isUrgent": true}""");

        Assert.Equal(
            new ReportUpdateRequestParseResult.Parsed(new ReportUpdateRequest(
                HasBillingInstruction: false, BillingInstruction: null,
                HasNote: false, Note: null,
                HasAmount: false, Amount: null,
                IsUrgent: true,
                IsBilled: null)),
            parseResult);
    }

    [Fact]
    public void 金額が0なら0として読む()
    {
        var parseResult = Parse("""{"amount": 0}""");

        var parsed = Assert.IsType<ReportUpdateRequestParseResult.Parsed>(parseResult);
        Assert.True(parsed.Request.HasAmount);
        Assert.Equal(0, parsed.Request.Amount);
    }

    // 負の数を断るのは ReportService（指示との組み合わせと一緒に理由を返すため）。読み取りでは通す
    [Fact]
    public void 金額が負の数でも読み取りでは断らない()
    {
        var parseResult = Parse("""{"amount": -1}""");

        var parsed = Assert.IsType<ReportUpdateRequestParseResult.Parsed>(parseResult);
        Assert.Equal(-1, parsed.Request.Amount);
    }

    [Fact]
    public void 金額がintの最大値なら読める()
    {
        var parseResult = Parse("""{"amount": 2147483647}""");

        var parsed = Assert.IsType<ReportUpdateRequestParseResult.Parsed>(parseResult);
        Assert.Equal(int.MaxValue, parsed.Request.Amount);
    }

    // 前後の空白を削るか・空白だけを null にするかは ReportService が決める。読み取りでは送られたまま渡す
    [Fact]
    public void 備考は前後の空白と改行を含めて送られたまま読む()
    {
        var parseResult = Parse("""{"note": "  一行目\n二行目\n "}""");

        var parsed = Assert.IsType<ReportUpdateRequestParseResult.Parsed>(parseResult);
        Assert.Equal("  一行目\n二行目\n ", parsed.Request.Note);
    }

    // ---- 断るもの ----

    [Fact]
    public void 項目が一つも無い本文はInvalid()
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse("{}"));
    }

    [Fact]
    public void 知らない項目が入っているとInvalid()
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse("""{"isUrgent": true, "facilityName": "B病院"}"""));
    }

    [Fact]
    public void 大文字で始まる項目名は知らない項目としてInvalid()
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse("""{"Amount": 100}"""));
    }

    [Theory]
    [InlineData("\"Foo\"")] // 定義に無い文字列
    [InlineData("0")] // 数字（JsonStringEnumConverter なら通ってしまう）
    [InlineData("\"0\"")] // 数字の文字列（Enum.TryParse なら通ってしまう）
    [InlineData("\"nobilling\"")] // 小文字
    [InlineData("\"\"")] // 画面のプルダウンの「未選択」の値をそのまま送ったとき
    [InlineData("true")]
    public void 指示が三つの値とnull以外ならInvalid(string json)
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse($$"""{"billingInstruction": {{json}}}"""));
    }

    [Theory]
    [InlineData("12.5")] // 小数
    [InlineData("1e3")] // 指数の形
    [InlineData("\"100\"")] // 文字列
    [InlineData("2147483648")] // int の最大値 + 1
    [InlineData("true")]
    public void 金額がnullかintに収まる整数でなければInvalid(string json)
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse($$"""{"amount": {{json}}}"""));
    }

    [Theory]
    [InlineData("isUrgent", "null")] // 至急・請求済みには「消す」が無い
    [InlineData("isUrgent", "\"true\"")]
    [InlineData("isUrgent", "1")]
    [InlineData("isBilled", "null")]
    [InlineData("isBilled", "\"false\"")]
    [InlineData("isBilled", "0")]
    public void 至急と請求済みがtrueかfalseでなければInvalid(string propertyName, string json)
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse($$"""{"{{propertyName}}": {{json}}}"""));
    }

    [Theory]
    [InlineData("100")]
    [InlineData("true")]
    [InlineData("[\"備考\"]")]
    public void 備考が文字列かnullでなければInvalid(string json)
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse($$"""{"note": {{json}}}"""));
    }

    [Fact]
    public void 備考が対になっていないサロゲートを含むとInvalid()
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse("""{"note": "\ud800"}"""));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"isUrgent\": true}]")]
    [InlineData("\"isUrgent\"")]
    [InlineData("null")]
    public void いちばん外がオブジェクトでなければInvalid(string json)
    {
        Assert.IsType<ReportUpdateRequestParseResult.Invalid>(Parse(json));
    }

    // ---- 補助 ----

    private static ReportUpdateRequestParseResult Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ReportUpdateRequestParser.Parse(document.RootElement);
    }
}