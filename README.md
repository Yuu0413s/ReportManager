# ReportManager

作業報告書（Word）と請求の指示を、1つの画面でまとめて管理する社内システム。

## 必要なもの
- .NET SDK 11
- Node.js と pnpm

## 開発の始め方
```bash
dotnet tool restore
pnpm --dir client install

# サーバー（http://localhost:5241）
dotnet run --project server/ReportManager.Api

# 画面（別のターミナルで）
pnpm --dir client dev
```

## テスト・点検
```bash
dotnet test
pnpm --dir client typecheck
pnpm --dir client lint
dotnet format --verify-no-changes
```

## 設計
- 設計メモ: `docs/design/report-management.md`
- DB 設計: `docs/design/db-report-management.md`
