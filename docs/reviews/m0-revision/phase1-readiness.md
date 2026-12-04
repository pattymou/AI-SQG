# M0 人工複審條件與Phase1準入

2026-12-01最後技術證據：[最後整合審核](../m0-closeout/final-integration-review.md)記錄SQL52 PASS／4端到端BLOCKED及.NET10的66／3／3。可供M0最終人工審核，但不自行批准M0或Phase1；D-01～06、真實身分／授權／政策、完整問題全集與備份還原仍由人工決策與後續核准工作處理。

日期：2026-11-30。**本次修訂已具備送交M0人工複審的模型、契約、測試與圖文資料；M0尚未核准，Phase1仍不得開始。**

本次補齊前次關鍵模型缺口與最低安全不變條件，整理具體D-01～06提案、WBS35/V6差異、完整驗證與資料包。這表示可以安排人審，不表示本助理已批准ADR、政策、風險或準入。正式規格仍是供審草案。

## 人工複審需要決定

1. 接受/修訂四模組的模型與44表DDL草案、Gate1需求起始、設計/來源/重送關聯與最終人工治理；確認沒有把ModuleProposal直接當正式資產。
2. 核定D-01～06及RACI、Critical/High處置/例外、再審與撤銷規則、資料與Repo/AI授權；目前皆待核准。
3. 核定V-00～05來源、人工標註與合格門檻。本次契約測試不是模型品質或RD實測。
4. 核定WBS依賴語意與35項工作估算，決定是否維持20週與緩衝；派生提案沒有代公司定案。
5. 授權下一階段的.NET10、PostgreSQL開發環境與實作範圍。未批准前仍只停在Phase0交付。

## .NET10 LTS必要步驟（尚未執行）

- 本機仍只有SDK9.0.321；`global.json`與`Directory.Build.props`保持net9基準。本次net9 Build/Test**不等於net10成功**。
- 由環境owner核准受支援.NET10 LTS SDK完整版本及專案專屬或side-by-side準備方式；不改全域PATH、不移除舊SDK，若需PATH只限子程序。
- 另案修改global SDK pin、共用TFM為net10.0、`scripts/smoke-test.ps1`輸出路徑及相關說明。現有18個csproj無第三方套件，不需為升級新增EF/Npgsql。
- 確認targeting packs；保持NuGet來源管制。真正加入DB provider時需批准來源/版本與架構測試白名單，不能跳過檢查。
- 用指定SDK重跑Release Build、全部契約/架構測試、Host smoke與新分析警告檢查，留下實際輸出。歷史net9報告保持原target/date。
- 依官方[升級指引](https://learn.microsoft.com/en-us/aspnet/core/migration/90-to-100?view=aspnetcore-10.0)與[相容性清單](https://learn.microsoft.com/en-us/dotnet/core/compatibility/10)逐項核對API/行為；本次未發現需先強制改特定API的實測證據，不作完整相容性保證。

## 工具與實作邊界

PostgreSQL不是本次契約/文件測試前置，但Phase1真實持久化、交易、FK、併發與append-only整合測試需要核准的開發DB；本次沒有安裝或連線。Docker是可選維運/Runner方案，不是強制前置，也不自動等於可安全執行未知程式。

若人審通過，下一階段仍只按已批准P1-01～05實作CI、身分/RBAC、資料層、持久工作/失敗恢復、fake Adapter契約。沒有本次自動延伸到完整AI、跨Repo審核、正式UI或Production部署的授權。
