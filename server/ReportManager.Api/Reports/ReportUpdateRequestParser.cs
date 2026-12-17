using System.Text.Json;

namespace ReportManager.Api.Reports;

// 本文を record で受けず JsonElement から自分で読むのは、項目ごとに「送られていない」「null」「値」を見分けるためと、
// 型の違う値も ProblemDetails の 400 にするため。今の設定の JsonStringEnumConverter（Program.cs）は数字も受け付けるので、
// "billingInstruction": 7 が定義に無い値のまま通り、DB の CHECK 制約で 500 になる
public static class ReportUpdateRequestParser
{
    private const string BillingInstructionName = "billingInstruction";
    private const string NoteName = "note";
    private const string AmountName = "amount";
    private const string IsUrgentName = "isUrgent";
    private const string IsBilledName = "isBilled";

    private const string AllowedNames = $"{BillingInstructionName}・{NoteName}・{AmountName}・{IsUrgentName}・{IsBilledName}";

    // 同じ項目名が2回あるかは、ここでは見ない。JsonDocument を読むときに AllowDuplicateProperties = false で断る（ReportEndpoints.ParseUpdateRequest）。
    // 対になっていないサロゲート（"\ud800" など）で property.Name や GetString() が投げる InvalidOperationException も、ここでは捕まえない。
    // 項目を足したときの捕まえ忘れで 500 にしないため、ReportEndpoints.ParseUpdateRequest の1か所で捕まえる
    public static ReportUpdateRequestParseResult Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new ReportUpdateRequestParseResult.Invalid("本文は JSON のオブジェクトにしてください");
        }

        var hasBillingInstruction = false;
        BillingInstruction? billingInstruction = null;
        var hasNote = false;
        string? note = null;
        var hasAmount = false;
        int? amount = null;
        bool? isUrgent = null;
        bool? isBilled = null;

        // 項目名は大文字小文字まで一致したときだけ受け付ける。画面は決まった名前しか送らないので、違う名前は画面の不具合として断る
        foreach (var property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case BillingInstructionName:
                    if (!TryReadBillingInstruction(property.Value, out billingInstruction))
                    {
                        return new ReportUpdateRequestParseResult.Invalid(
                            $"{BillingInstructionName} には null か NoBilling・WithEstimate・WithoutEstimate を指定してください");
                    }
                    hasBillingInstruction = true;
                    break;
                case NoteName:
                    if (!TryReadNote(property.Value, out note))
                    {
                        return new ReportUpdateRequestParseResult.Invalid($"{NoteName} には null か文字列を指定してください");
                    }
                    hasNote = true;
                    break;
                case AmountName:
                    if (!TryReadAmount(property.Value, out amount))
                    {
                        return new ReportUpdateRequestParseResult.Invalid($"{AmountName} には null か整数を指定してください");
                    }
                    hasAmount = true;
                    break;
                case IsUrgentName:
                    if (!TryReadBoolean(property.Value, out var urgent))
                    {
                        return new ReportUpdateRequestParseResult.Invalid($"{IsUrgentName} には true か false を指定してください");
                    }
                    isUrgent = urgent;
                    break;
                case IsBilledName:
                    if (!TryReadBoolean(property.Value, out var billed))
                    {
                        return new ReportUpdateRequestParseResult.Invalid($"{IsBilledName} には true か false を指定してください");
                    }
                    isBilled = billed;
                    break;
                default:
                    return new ReportUpdateRequestParseResult.Invalid(
                        $"{property.Name} は変えられる項目ではありません。{AllowedNames} のどれかを送ってください");
            }
        }

        if (!hasBillingInstruction && !hasNote && !hasAmount && isUrgent is null && isBilled is null)
        {
            return new ReportUpdateRequestParseResult.Invalid($"変える項目を1つ以上送ってください（{AllowedNames}）");
        }

        return new ReportUpdateRequestParseResult.Parsed(new ReportUpdateRequest(
            hasBillingInstruction, billingInstruction, hasNote, note, hasAmount, amount, isUrgent, isBilled));
    }

    // Enum.TryParse を使わないのは、"0" のような数字の文字列と、大文字小文字の違う値まで通してしまうため
    private static bool TryReadBillingInstruction(JsonElement value, out BillingInstruction? billingInstruction)
    {
        billingInstruction = null;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        billingInstruction = value.GetString() switch
        {
            nameof(BillingInstruction.NoBilling) => BillingInstruction.NoBilling,
            nameof(BillingInstruction.WithEstimate) => BillingInstruction.WithEstimate,
            nameof(BillingInstruction.WithoutEstimate) => BillingInstruction.WithoutEstimate,
            _ => null,
        };
        return billingInstruction is not null;
    }

    private static bool TryReadNote(JsonElement value, out string? note)
    {
        note = null;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        note = value.GetString();
        return true;
    }

    private static bool TryReadAmount(JsonElement value, out int? amount)
    {
        amount = null;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        // TryGetInt32 は 12.5 や 1e3、int の範囲外のときに false を返す
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            amount = number;
            return true;
        }
        return false;
    }

    // 至急・請求済みには「消す」が無いので、null も断る（bool の列に null は入れられない）
    private static bool TryReadBoolean(JsonElement value, out bool booleanValue)
    {
        booleanValue = value.ValueKind == JsonValueKind.True;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
    }
}