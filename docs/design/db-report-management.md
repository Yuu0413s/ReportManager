# DB 設計: 作業報告書の管理システム

- 作成日: 2026-12-16
- 元にした設計メモ: `docs/design/report-management.md`（6章）
- データベース: SQLite
- C# との対応づけ: Entity Framework Core（EF Core）

---

## ER 図

表は1つで、リレーションは無い。

```mermaid
erDiagram
    Reports {
        INTEGER Id PK "自動で振る"
        TEXT FacilityName "NOT NULL / UK(1)"
        TEXT WorkDate "NOT NULL / UK(2) / 2026-12-16 の形"
        INTEGER SequenceNumber "NOT NULL / UK(3) / 0 は連番なし"
        TEXT OriginalFileName "NOT NULL"
        TEXT StoredFileName "NOT NULL / 保存用に振った名前だけ"
        TEXT BillingInstruction "NULL は未選択"
        TEXT Note "5000文字まで"
        INTEGER Amount "0以上"
        INTEGER IsUrgent "NOT NULL / 初期値 0"
        INTEGER IsBilled "NOT NULL / 初期値 0"
        TEXT CreatedAt "NOT NULL / 日本時間"
        TEXT UpdatedAt "NOT NULL / 日本時間"
    }
```

UK(1)〜(3) は、3つ合わせてユニーク制約（同じ組み合わせの行を2つ作れない）であることを表す。

---

## 項目の一覧

| 項目 | C# の型 | SQLite での中身 | 空を許すか | 初期値 | 理由 |
|---|---|---|---|---|---|
| `Id` | `int` | INTEGER（自動で振る） | 不可 | 自動 | 行を見分ける番号 |
| `FacilityName` | `string` | TEXT | 不可 | なし | ファイル名から必ず取れる。全角・半角と前後の空白をそろえて保存する |
| `WorkDate` | `DateOnly` | TEXT（`2026-12-16`） | 不可 | なし | ファイル名から必ず取れる。この形なら文字列のまま並べても日付順になる |
| `SequenceNumber` | `int` | INTEGER | 不可 | なし | 連番が無いときは 0 を入れる（ユニーク制約を効かせるため） |
| `OriginalFileName` | `string` | TEXT | 不可 | なし | 施設名をそろえて保存するので、元の名前は作り直せない。ダウンロードで元の名前を返すために持つ |
| `StoredFileName` | `string` | TEXT | 不可 | なし | 保存用に振った重ならない名前（例: `3f2a...b9.docx`）。フォルダは `appsettings.json` から組み立てる |
| `BillingInstruction` | `BillingInstruction?` | TEXT | 可 | 空 | 上げた直後は未選択のため |
| `Note` | `string?` | TEXT | 可 | 空 | 請求なし・未選択のときは無いため |
| `Amount` | `int?` | INTEGER | 可 | 空 | 見積書なしのときだけ入る。「0円」と「入れていない」を区別するため空にする |
| `IsUrgent` | `bool` | INTEGER（0/1） | 不可 | 偽 | 印が無い状態がはっきりあるため |
| `IsBilled` | `bool` | INTEGER（0/1） | 不可 | 偽 | 同上 |
| `CreatedAt` | `DateTime` | TEXT | 不可 | 登録した時刻 | 日本時間で保存する |
| `UpdatedAt` | `DateTime` | TEXT | 不可 | 登録した時刻 | 置き換え・指示などの変更のたびに更新する。日本時間で保存する |

### 指示（`BillingInstruction`）の値

| 指示 | 保存する文字列 |
|---|---|
| 請求なし | `NoBilling` |
| 見積書あり | `WithEstimate` |
| 見積書なし | `WithoutEstimate` |

### 制約

| 種類 | 対象 | 内容 |
|---|---|---|
| ユニーク制約 | `FacilityName` + `WorkDate` + `SequenceNumber` | 同じ報告書を二重に登録させない。「置き換えますか？」の判定にも使う |
| CHECK 制約 | `Note` | 5000文字まで |
| CHECK 制約 | `Amount` | 0以上 |
| CHECK 制約 | `BillingInstruction` | `NoBilling` / `WithEstimate` / `WithoutEstimate` のどれか |

- 「金額は見積書なしのときだけ」「備考は見積書あり・なしのときだけ」などの組み合わせの決まりは、データベースでは守らせず、C# のコード（`ReportService`）で守る
- CHECK 制約は、値が空（NULL）のときは通る。`Note`・`Amount`・`BillingInstruction` は空を許すので、これで正しい

### インデックス

- ユニーク制約が作るインデックス（`FacilityName`, `WorkDate`, `SequenceNumber` の順）だけ
- 「施設で絞り込んで作業日で並べる」検索は、このインデックスで速くなる
- 「すべての施設を作業日で並べる」検索用のインデックスは追加しない（件数が少ないため。遅くなったら追加する）

---

## スキーマ定義（EF Core）

実装のときに、この形を元に書く。

### `server/ReportManager.Api/Reports/Report.cs`

```csharp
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
```

### `server/ReportManager.Api/Data/AppDbContext.cs`（表の設定の部分）

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<Report>(entity =>
    {
        entity.HasIndex(report => new { report.FacilityName, report.WorkDate, report.SequenceNumber })
            .IsUnique();

        entity.Property(report => report.BillingInstruction)
            .HasConversion<string>();

        entity.ToTable(table =>
        {
            table.HasCheckConstraint("CK_Reports_Note_Length", "length(\"Note\") <= 5000");
            table.HasCheckConstraint("CK_Reports_Amount_NonNegative", "\"Amount\" >= 0");
            table.HasCheckConstraint(
                "CK_Reports_BillingInstruction",
                "\"BillingInstruction\" IN ('NoBilling', 'WithEstimate', 'WithoutEstimate')");
        });
    });
}
```

### 実装のときの注意

- SQLite は `varchar(5000)` のような長さの指定を守らない。そのため、5000文字の上限は CHECK 制約で守る
- `DateOnly` を SQLite の TEXT に保存する対応は、最近の EF Core にある（どのバージョンからかは不確か。環境構築のときに確かめる）
- 日本時間の求め方は、Windows と Mac でタイムゾーンの名前が違う場合がある。#4 で、タイムゾーンの名前を使わず UTC に 9 時間を足す方法にした（日本には夏時間が無いので、どちらでも同じ時刻になる。`server/ReportManager.Api/JapanTime.cs`）
- CHECK 制約の名前（`CK_Reports_...`）は、EF Core でよく使われる形にした。壁打ちで確認していない Claude の判断

---

## 設計判断

「選んだ理由」はあなたの言葉で埋める欄。今回は理由をもらっていないので、Claude がおすすめした理由を仮に書き、あなたの言葉ではないことを明記している。

| # | 判断 | 選んだ理由 |
|---|---|---|
| 1 | 表は `Reports` の1つだけ | （仮・Claude のおすすめ理由）ログインも作業者の記録も無く、Word ファイル本体はデータベースに入れないため |
| 2 | 連番が無いときは 0 を入れ、空は許さない | （仮・Claude のおすすめ理由）データベースは空どうしを同じ値とみなさないので、空だとユニーク制約が効かないため |
| 3 | 指示は文字列で保存する | （仮・Claude のおすすめ理由）データベースを直接のぞいたときに意味が分かり、選択肢の順番を変えても保存済みの値の意味がずれないため |
| 4 | 備考5000文字・金額0以上・指示の値は、データベースでも守る | （仮・Claude のおすすめ理由）コードに不具合があっても、明らかにおかしな値は入らないようにするため |
| 5 | 保存場所には、保存用に振った名前だけを入れる | （仮・Claude のおすすめ理由）データのフォルダを移しても、設定を1か所変えるだけで済むため |
| 6 | 作成日時・更新日時は日本時間で保存する | （未記入。Claude のおすすめは UTC だった） |
| 7 | 施設の表を分けない（施設名は報告書の表に文字列で持つ） | （仮・Claude のおすすめ理由）施設名の一覧の登録は MVP の外で、施設名はファイル名から決まるため |
| 8 | 作業日だけのインデックスは追加しない | （仮・Claude のおすすめ理由）件数が少なく、遅くなってから追加してもデータは消えないため |
| 9 | 名前は EF Core の初期設定のまま（表 `Reports`、項目 `FacilityName` の形） | （仮・Claude のおすすめ理由）データベースを直接触る場面がほとんど無く、C# のクラスと名前が一致しているほうが迷わないため |
| 10 | 項目名・指示の値は提案のまま | （未記入） |
