# 開發環境盤點

盤點日期：2026-11-30（Asia/Taipei）；工作區 D:\AI-SQG，獨立空目錄，未接觸 CSIT、KM 或 Production。

| 項目 | 實際結果 |
|---|---|
| OS | Windows 11 Pro，10.0.26300，64-bit |
| PowerShell | 5.1.26100.10068 |
| .NET SDK | 僅 9.0.321，無 workloads |
| ASP.NET runtime | 8.0.34、9.0.23 |
| .NET runtime | 6.0.36、8.0.34、9.0.23 |
| Git | 2.54.0.windows.1，可用；原目錄非 Repository |
| PostgreSQL | psql、pg_isready 不在 PATH；未查得 postgres Windows 服務或標準安裝目錄；未連線查證其他主機 |
| Docker | PATH 未找到 |
| Node / Python | PATH 可用；非執行平台必要依賴 |
| Git 身分 | 未取得既有 user.name / user.email；提交使用明示的本機自動化身分，不修改全域設定 |
| 套件 | 不引入 NuGet 套件；使用 SDK 與 ASP.NET shared framework |

現有 .NET 8/9 已於 2026-11-10 結束支援，依 [Microsoft 官方生命週期](https://dotnet.microsoft.com/en-us/platform/support/policy) 及 [官方公告](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/)。本次暫以 net9.0 驗證骨架，正式開發前須由維運準備受支援 LTS SDK（暫定 .NET 10）並重新驗證。未擅自安裝 SDK、PostgreSQL、Docker 或變更服務。

初次 `dotnet nuget list source` 觸發 SDK 自動首用初始化，CLI 顯示建立開發 HTTPS 憑證；未執行 trust。後續指令設定程序級 `DOTNET_SKIP_FIRST_TIME_EXPERIENCE` 與遙測停用；未修改系統環境變數。此自動副作用納入盤點，不將其誤述為完全無環境寫入。

無 PostgreSQL，故本次只提供 PostgreSQL DDL 設計，未聲稱完成資料庫初始化、遷移、連線或整合測試。
