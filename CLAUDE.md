# ReportManager

## 概要
作業報告書（Word）と、その報告書に対する請求の指示（請求なし／見積書あり／見積書なし／至急／請求済み）を、1つの画面でまとめて管理する社内システム。使うのは2名で、ログインは無い。

## 技術スタック
- サーバー: C#（.NET 11、ASP.NET Core Minimal API）
- 画面: React（TypeScript）、Vite、pnpm
- DB: SQLite（EF Core）
- テスト: xUnit（バックエンドのみ）
- Lint・フォーマッタ: Biome（画面）、dotnet format（C#）
- 動かす場所: 社内の Windows サーバー（#9 で配置）

## ディレクトリ構成
```
ReportManager/
├── .github/workflows/ci.yml   push したときにテスト・型チェック・Lint を動かす
├── global.json                .NET SDK の版を固定する
├── dotnet-tools.json          dotnet-ef（マイグレーションの道具）
├── ReportManager.sln
├── docs/
│   ├── conventions/           このプロジェクトの規約（db.md / api.md / testing.md）
│   └── design/                設計メモと DB 設計
├── server/
│   ├── ReportManager.Api/     サーバー
│   │   ├── Program.cs
│   │   ├── Data/              AppDbContext とマイグレーション
│   │   ├── appsettings*.json  データの保存先（Storage:DataDirectory）など
│   │   └── wwwroot/           組み立てた画面の出力先（git に入れない）
│   └── ReportManager.Api.Tests/
└── client/                    画面
    └── src/
```

## コマンド
| コマンド | 用途 |
|---|---|
| `dotnet run --project server/ReportManager.Api` | サーバー起動（http://localhost:5241） |
| `pnpm --dir client dev` | 画面の開発サーバー起動（`/api` はサーバーへ転送される） |
| `pnpm --dir client build` | 画面を組み立てて `wwwroot/` に出す |
| `dotnet test` | サーバーのテスト実行 |
| `pnpm --dir client typecheck` | 画面の型チェック |
| `pnpm --dir client lint` | 画面の Lint とフォーマットの点検 |
| `pnpm --dir client format` | 画面の自動整形 |
| `dotnet format --verify-no-changes` | C# の書き方の点検 |
| `dotnet ef ...` | マイグレーション（`dotnet tool restore` のあとで使える） |

## データの保存先
- `appsettings.json` の `Storage:DataDirectory` で指定する。相対パスは `server/ReportManager.Api/` から数える
- 開発中は `appsettings.Development.json` で、リポジトリの隣の `../ReportManager-data/` を使う
- SQLite のファイル（`ReportManager.db`）と Word ファイルは、リポジトリに入れない
- Word ファイルは `Storage:DataDirectory` の中の `reports/` に、GUID の名前で保存する
- 1回に送れる大きさの上限は `appsettings.json` の `Upload:MaxRequestBytes`（バイト）。無い・0 以下だとサーバーは起動しない。社内サーバーの上限（IIS など。#9）も同じ値にする
- アップロードと指示の変更（`PATCH /api/reports/{id}`）と削除（`DELETE /api/reports/{id}`）は、送り元の `Origin` があり、そのホストとポートが届いた先の `Host` と違えば 403 にする（`Origin` が無い送信は通す。`ReportEndpoints.cs` の `RejectCrossOriginRequestAsync`）。前に中継サーバー（IIS など。#9）を置くときは、`Host` を書き換えない設定にする（開発中の Vite では `changeOrigin: false`）。書き換えると、アップロードも指示の変更も削除も 403 になる

## このプロジェクト固有のルール
（未定。開発しながら追記する）
