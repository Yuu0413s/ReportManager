using ReportManager.Api.Reports;

namespace ReportManager.Api.Tests.Reports;

public class ReportServiceTests
{
    // 見積書なしで、備考と金額が入っている行（指示を変えたときに何が消えるかを確かめる出発点）
    private static readonly ReportBillingFields WithoutEstimateRow = new(
        BillingInstruction.WithoutEstimate, Note: "備考です", Amount: 12000, IsUrgent: false, IsBilled: false);

    // ---- 指示を変えたときに消えるもの（設計メモ 4章の表） ----

    [Fact]
    public void 見積書なしで備考と金額がある行の指示を請求なしにすると備考と金額がnullになる()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildInstructionRequest(BillingInstruction.NoBilling));

        Assert.Equal(BuildUpdatedResult(BillingInstruction.NoBilling, note: null, amount: null), updateResult);
    }

    [Fact]
    public void 見積書なしで備考と金額がある行の指示を見積書ありにすると金額だけがnullになり備考は残る()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildInstructionRequest(BillingInstruction.WithEstimate));

        Assert.Equal(BuildUpdatedResult(BillingInstruction.WithEstimate, note: "備考です", amount: null), updateResult);
    }

    [Fact]
    public void 見積書ありで備考がある行の指示を見積書なしにすると備考が残る()
    {
        var current = new ReportBillingFields(BillingInstruction.WithEstimate, "備考です", Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildInstructionRequest(BillingInstruction.WithoutEstimate));

        Assert.Equal(BuildUpdatedResult(BillingInstruction.WithoutEstimate, note: "備考です", amount: null), updateResult);
    }

    [Fact]
    public void 見積書なしで備考と金額がある行の指示を未選択にすると備考と金額がnullになる()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildInstructionRequest(null));

        Assert.Equal(BuildUpdatedResult(billingInstruction: null, note: null, amount: null), updateResult);
    }

    [Fact]
    public void 見積書なしで備考と金額がある行に同じ見積書なしを送ると備考と金額は消えない()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildInstructionRequest(BillingInstruction.WithoutEstimate));

        Assert.Equal(new ReportUpdateResult.Updated(WithoutEstimateRow), updateResult);
    }

    // ---- 金額 ----

    [Fact]
    public void 見積書なしの行に金額を送るとその金額になる()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildAmountRequest(30000));

        Assert.Equal(BuildUpdatedResult(BillingInstruction.WithoutEstimate, note: "備考です", amount: 30000), updateResult);
    }

    [Theory]
    [InlineData(BillingInstruction.WithEstimate)]
    [InlineData(BillingInstruction.NoBilling)]
    [InlineData(null)] // 未選択
    public void 見積書なし以外の行に金額を送るとAmountNotAllowedで断る(BillingInstruction? billingInstruction)
    {
        var current = new ReportBillingFields(billingInstruction, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildAmountRequest(100));

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.AmountNotAllowed), updateResult);
    }

    // 断るかどうかは「変えたあとの指示」で決める（Q-02）
    [Fact]
    public void 見積書なしの行に指示を見積書ありにする変更と金額を一緒に送るとAmountNotAllowedで断る()
    {
        var request = BuildRequest(hasBillingInstruction: true, billingInstruction: BillingInstruction.WithEstimate, hasAmount: true, amount: 100);

        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, request);

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.AmountNotAllowed), updateResult);
    }

    [Fact]
    public void 見積書ありの行に指示を見積書なしにする変更と金額を一緒に送ると指示と金額が入る()
    {
        var current = new ReportBillingFields(BillingInstruction.WithEstimate, "備考です", Amount: null, IsUrgent: false, IsBilled: false);
        var request = BuildRequest(hasBillingInstruction: true, billingInstruction: BillingInstruction.WithoutEstimate, hasAmount: true, amount: 100);

        var updateResult = ReportService.ApplyUpdate(current, request);

        Assert.Equal(BuildUpdatedResult(BillingInstruction.WithoutEstimate, note: "備考です", amount: 100), updateResult);
    }

    [Fact]
    public void 見積書なしの行に負の金額を送るとNegativeAmountで断る()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildAmountRequest(-1));

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.NegativeAmount), updateResult);
    }

    [Fact]
    public void 見積書なしの行に金額0を送ると0になる()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildAmountRequest(0));

        Assert.Equal(BuildUpdatedResult(BillingInstruction.WithoutEstimate, note: "備考です", amount: 0), updateResult);
    }

    // 消す操作はどの指示でも決まりを崩さないので断らない（Q-02）
    [Theory]
    [InlineData(BillingInstruction.NoBilling)]
    [InlineData(BillingInstruction.WithEstimate)]
    [InlineData(BillingInstruction.WithoutEstimate)]
    [InlineData(null)]
    public void どの指示の行でも金額にnullを送ると断らず金額がnullになる(BillingInstruction? billingInstruction)
    {
        var current = new ReportBillingFields(billingInstruction, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildAmountRequest(null));

        var updated = Assert.IsType<ReportUpdateResult.Updated>(updateResult);
        Assert.Null(updated.Fields.Amount);
    }

    // ---- 備考 ----

    [Theory]
    [InlineData(BillingInstruction.WithEstimate)]
    [InlineData(BillingInstruction.WithoutEstimate)]
    public void 見積書ありと見積書なしの行に備考を送るとその備考になる(BillingInstruction billingInstruction)
    {
        var current = new ReportBillingFields(billingInstruction, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildNoteRequest("新しい備考"));

        var updated = Assert.IsType<ReportUpdateResult.Updated>(updateResult);
        Assert.Equal("新しい備考", updated.Fields.Note);
    }

    [Theory]
    [InlineData(BillingInstruction.NoBilling)]
    [InlineData(null)] // 未選択
    public void 請求なしと未選択の行に備考を送るとNoteNotAllowedで断る(BillingInstruction? billingInstruction)
    {
        var current = new ReportBillingFields(billingInstruction, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildNoteRequest("新しい備考"));

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.NoteNotAllowed), updateResult);
    }

    [Fact]
    public void 見積書ありの行に指示を請求なしにする変更と備考を一緒に送るとNoteNotAllowedで断る()
    {
        var current = new ReportBillingFields(BillingInstruction.WithEstimate, "備考です", Amount: null, IsUrgent: false, IsBilled: false);
        var request = BuildRequest(hasBillingInstruction: true, billingInstruction: BillingInstruction.NoBilling, hasNote: true, note: "新しい備考");

        var updateResult = ReportService.ApplyUpdate(current, request);

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.NoteNotAllowed), updateResult);
    }

    [Fact]
    public void 五千文字ちょうどの備考は入る()
    {
        var note = new string('あ', 5000);

        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildNoteRequest(note));

        var updated = Assert.IsType<ReportUpdateResult.Updated>(updateResult);
        Assert.Equal(note, updated.Fields.Note);
    }

    [Fact]
    public void 五千一文字の備考はNoteTooLongで断る()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildNoteRequest(new string('あ', 5001)));

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.NoteTooLong), updateResult);
    }

    // string.Length は絵文字1つを2と数える。DB の length() と画面の Array.from に合わせ、コードポイントで数える（Q-04）
    [Fact]
    public void 絵文字五千個の備考は文字列の長さが一万でも入る()
    {
        var note = string.Concat(Enumerable.Repeat("😀", 5000));
        Assert.Equal(10000, note.Length);

        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildNoteRequest(note));

        var updated = Assert.IsType<ReportUpdateResult.Updated>(updateResult);
        Assert.Equal(note, updated.Fields.Note);
    }

    [Fact]
    public void 絵文字五千一個の備考はNoteTooLongで断る()
    {
        var note = string.Concat(Enumerable.Repeat("😀", 5001));

        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildNoteRequest(note));

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.NoteTooLong), updateResult);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    [InlineData(" \r\n\t　")] // 全角の空白も含む
    public void 空文字や空白だけや改行だけの備考を送ると備考がnullになる(string note)
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildNoteRequest(note));

        var updated = Assert.IsType<ReportUpdateResult.Updated>(updateResult);
        Assert.Null(updated.Fields.Note);
    }

    // 空白だけの備考は「備考なし」なので、備考を入れられない指示の行に送っても断らない
    [Fact]
    public void 請求なしの行に空白だけの備考を送っても断らない()
    {
        var current = new ReportBillingFields(BillingInstruction.NoBilling, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildNoteRequest("  "));

        Assert.Equal(new ReportUpdateResult.Updated(current), updateResult);
    }

    [Fact]
    public void 前後に空白と改行のある備考を送るとそのまま入る()
    {
        var updateResult = ReportService.ApplyUpdate(WithoutEstimateRow, BuildNoteRequest("  一行目\n二行目\n "));

        var updated = Assert.IsType<ReportUpdateResult.Updated>(updateResult);
        Assert.Equal("  一行目\n二行目\n ", updated.Fields.Note);
    }

    // ---- 至急・請求済み ----

    [Theory]
    [InlineData(BillingInstruction.NoBilling)]
    [InlineData(BillingInstruction.WithEstimate)]
    [InlineData(BillingInstruction.WithoutEstimate)]
    [InlineData(null)]
    public void どの指示の行でも至急と請求済みを変えられる(BillingInstruction? billingInstruction)
    {
        var current = new ReportBillingFields(billingInstruction, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildRequest(isUrgent: true, isBilled: true));

        Assert.Equal(new ReportUpdateResult.Updated(current with { IsUrgent = true, IsBilled = true }), updateResult);
    }

    [Fact]
    public void 至急と請求済みがtrueの行の指示を変えても至急と請求済みはtrueのまま()
    {
        var current = WithoutEstimateRow with { IsUrgent = true, IsBilled = true };

        var updateResult = ReportService.ApplyUpdate(current, BuildInstructionRequest(BillingInstruction.NoBilling));

        var updated = Assert.IsType<ReportUpdateResult.Updated>(updateResult);
        Assert.True(updated.Fields.IsUrgent);
        Assert.True(updated.Fields.IsBilled);
    }

    [Fact]
    public void 至急だけを送ると指示と備考と金額と請求済みは変わらない()
    {
        var current = WithoutEstimateRow with { IsBilled = true };

        var updateResult = ReportService.ApplyUpdate(current, BuildRequest(isUrgent: true));

        Assert.Equal(new ReportUpdateResult.Updated(current with { IsUrgent = true }), updateResult);
    }

    // ---- 断る理由が2つ当たるとき（D-04 の順番） ----

    [Fact]
    public void 請求なしの行に五千一文字の備考を送るとNoteNotAllowedで断る()
    {
        var current = new ReportBillingFields(BillingInstruction.NoBilling, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildNoteRequest(new string('あ', 5001)));

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.NoteNotAllowed), updateResult);
    }

    [Fact]
    public void 見積書ありの行に負の金額を送るとNegativeAmountで断る()
    {
        var current = new ReportBillingFields(BillingInstruction.WithEstimate, Note: null, Amount: null, IsUrgent: false, IsBilled: false);

        var updateResult = ReportService.ApplyUpdate(current, BuildAmountRequest(-1));

        Assert.Equal(new ReportUpdateResult.Rejected(ReportUpdateError.NegativeAmount), updateResult);
    }

    // ---- 補助 ----

    private static ReportUpdateRequest BuildRequest(
        bool hasBillingInstruction = false,
        BillingInstruction? billingInstruction = null,
        bool hasNote = false,
        string? note = null,
        bool hasAmount = false,
        int? amount = null,
        bool? isUrgent = null,
        bool? isBilled = null) =>
        new(hasBillingInstruction, billingInstruction, hasNote, note, hasAmount, amount, isUrgent, isBilled);

    private static ReportUpdateRequest BuildInstructionRequest(BillingInstruction? billingInstruction) =>
        BuildRequest(hasBillingInstruction: true, billingInstruction: billingInstruction);

    private static ReportUpdateRequest BuildNoteRequest(string? note) => BuildRequest(hasNote: true, note: note);

    private static ReportUpdateRequest BuildAmountRequest(int? amount) => BuildRequest(hasAmount: true, amount: amount);

    // 至急・請求済みは false のまま（指示・備考・金額だけを確かめるテスト用）
    private static ReportUpdateResult.Updated BuildUpdatedResult(BillingInstruction? billingInstruction, string? note, int? amount) =>
        new(new ReportBillingFields(billingInstruction, note, amount, IsUrgent: false, IsBilled: false));
}