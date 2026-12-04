# Phase 0｜Phase 1 準入評估與環境方案

> 歷史受審基準報告；最新整合修訂與待人工複審狀態見 [M0修訂入口](../m0-revision/README.md)。本文保留當時判定，不當成修訂後現況。

日期：2026-11-30（Asia/Taipei）。受審 Commit：`d37ad81eed217efd6a4080b70aecb335ac3689ad`。

**建議：目前 No-Go，不建議直接進入 Phase 1。** 正式來源已全部可讀，但仍為未核准草案；M0六項決策、最終人工批准/風險接受設計及關鍵模型缺口尚未關閉。這是供人工審核的建議，沒有替人作批准、否決或風險接受。

## 1. M0 準入逐項核對

依 W §03 的 M0、P0-01～07 以及 X `WBS工作清單!A5:M11`。

| 條件 | 現況 | 準入前需要的具體證據 |
|---|---|---|
| 範圍與風險分級（D-01/P0-01） | 需求範圍已可比對；不同風險Gate/豁免未核定 | 簽認FR-01～14、簡易/完整Gate適用範圍與風險接受權責 |
| RACI與簽核流程（P0-02） | 四角色方向存在；最終決策與例外未建模 | 送審/退回/核准/風險接受/最終放行的權責表及職責分離 |
| 追溯矩陣（P0-03） | 本次已提供FR14、規範15、V6及十項檢查；待人工接受 | 架構與規範owner簽認差異/處置，不將矩陣產出當成條文已全部符合 |
| Repo政策（D-02/P0-04） | 沒有已核准的真實Repo清單與來源授權 | 指定唯讀範圍、固定版本、跨案可見性、不可讀時的處置 |
| AI資料政策（D-03/P0-04） | Adapter全部Disabled；無供應商批准證據 | 模型/服務選擇、外送/留存/脫敏政策；不啟用未核准服務 |
| 測試設備（D-04） | 無獨立DUT/模擬器/測試帳號安排證據 | 隔離環境與RD代表安排；平台無正式DUT控制/部署權 |
| 門檻與例外（D-05） | 有草案嚴重度，沒有已核定的AI/UX/安全門檻 | 人工核准度量、Critical/High處理及有效風險接受政策；不虛構百分比或秒數 |
| 最低需求輸入（D-06） | Requirement可存在；intake/草案/確認先後未定 | 僅文字、無Repo/圖能開始輔導的流程與不同風險補件條件 |
| ERD/狀態機/契約/部署（P0-05） | 已有草案，重大治理與模型差距詳AR-02/03 | 核准最終批准、Artifact/Proposal/Conformance/ChangeRequest、版本鏈、目錄完整度與部署/runner安全邊界 |
| 標註評測集（P0-06） | 沒有已授權且人工標註的V-00～05資料 | 六案例、合理不拆/不共用反例、未知/權限不足、評分方式與人工責任；P0先核准評測設計，P3/P4再執行完整分析評測 |
| Go/No-Go（P0-07） | 未提供人工核准紀錄 | 明確M0決策、尚未關閉項及阻擋條件；ADR基準由人接受後凍結 |

前次已建立的骨架是使用者授權的技術準備成果，不等於正式P1完成。W的M1還要求RBAC、審核事件、工作狀態與測試；目前皆不完整。Excel的35項「未開始」與0完成率保持原樣，不自行更新。

## 2. .NET 9 → .NET 10 LTS 靜態相容性評估

**結論：現有程式面積小、無第三方PackageReference，預期改動有限；相容性尚未以.NET10 SDK實測，不能宣稱升級成功。** 環境仍只有SDK9.0.321，本次沒有下載、安裝或修改SDK/系統設定。

Microsoft升級指引要求更新SDK pin及TFM，並重新檢查相依套件與行為變更。[ASP.NET Core 9→10 官方指引](https://learn.microsoft.com/en-us/aspnet/core/migration/90-to-100?view=aspnetcore-10.0)；.NET10為受支援LTS，現有9已EOL。[官方支援政策](https://dotnet.microsoft.com/en-us/platform/support/policy)、[.NET8/9終止支援公告](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/)

| 項目／實際檔案 | 評估與必要調整（只提出，不實作） |
|---|---|
| `global.json:2` | 將9.0.321改成實際準備且核准的.NET10 SDK完整版本；目前latestPatch不會自動跨major，也不跨feature band。選定patch/feature band更新策略，勿拿runtime版本填SDK |
| `Directory.Build.props:3` | 單一TargetFramework由net9.0改net10.0，18個專案共同繼承；保留明確`.sln`，不需為升級改格式或重建專案 |
| 全部18個`.csproj` | 無PackageReference，不需憑空新增或升級EF/Npgsql；BCL records/ImmutableArray/一般LINQ與XML、minimal API未發現明確移除API，但此為靜態推論 |
| `scripts/smoke-test.ps1:5` | 寫死Release/net9.0路徑，升級時同步改net10.0或依建置輸出解析；否則可能跑舊DLL或找不到新檔 |
| `Directory.Build.props:8` | AnalysisLevel=latest、TreatWarningsAsErrors=true，換SDK可能產生新的分析警告；先看完整Build結果，再逐條修正，不全域關閉警告 |
| `src/AI.SQG.Host/Program.cs` | WebApplication/Kestrel/DI/AddRazorComponents未見靜態阻斷；應重驗Development-only、loopback、health JSON與未映射業務端點；尚無WASM/完整Blazor元件，不套用不相關WASM遷移步驟 |
| `NuGet.Config` | 現有clear來源可讓零套件骨架驗證；新SDK必須具備對應本機targeting packs。未來新增DB provider要另核准套件來源/版本，不能沿用無來源設定而假設可restore |
| `tests/AI.SQG.Architecture.Tests/Program.cs:38` | 目前拒絕所有PackageReference；未來加入EF/Npgsql需審核後改為明確允許清單，不能直接略過架構檢查 |
| 文件與CI | 升級後更新README/環境/ADR與驗證腳本說明；歷史驗證報告保持原日期與原target，不改成看似曾用net10測過 |

已查閱[官方.NET10相容性清單](https://learn.microsoft.com/en-us/dotnet/core/compatibility/10)。升級後須以編譯、測試及Host行為驗證C#14/LINQ overload與新分析器影響；目前沒有實際錯誤可證明需要修改特定API。這份靜態評估不是全套相容性認證。

### 建議環境準備方式

1. 優先由環境負責人準備專案專屬、可信來源的.NET10 LTS SDK目錄，測試時用完整執行檔路徑及子程序級環境；不變更全域PATH或移除現有SDK。若公司選擇正常side-by-side安裝，另依維運流程處理。
2. 經架構/工具變更授權後，在獨立分支修改SDK pin、TFM、smoke路徑和相關文件；先確認SDK/targeting packs可用，禁止改機器全域設定來掩蓋錯誤。
3. 使用指定SDK執行restore、18專案Release Build、24項核心測試、3項架構檢查與Host smoke；若新增契約或依賴，新增與風險直接相關的驗證。
4. 記錄SDK完整版本、輸出、失敗與修正，再交人工審查。需要回復時以Git回復該分支變更，不解除或覆蓋機器原SDK。

上述方案本次未執行；未在暫存副本偷偷改target，也未用net9結果冒充net10。

## 3. PostgreSQL與Docker是否必要

本次重新確認：psql、pg_isready、docker均不在PATH，未查得postgres或Docker Windows服務。這僅表示本機可用性未成立，不推論其他主機沒有DB或整台電腦絕無其他安裝。

| 工作範圍 | PostgreSQL | Docker | 判斷 |
|---|---|---|---|
| Phase0文件審核、現有骨架Build/契約測試 | 不需要 | 不需要 | 本次已可完成；不為此安裝工具 |
| Phase1 P1-03真實資料層/交易/版本/追加式驗證 | **需要可存取的開發PostgreSQL** | 非必要 | 不一定本機安裝；可用核准獨立開發DB。不可用記憶體測試宣稱已保證PostgreSQL行為 |
| Phase1認證/流程的fake Adapter與單元測試 | 可先做不需DB的部分 | 不需要 | 真正持久化/併發/工作恢復整合測試仍須DB |
| 未來外部Repo Build/Test/掃描 | 視工作儲存需要 | 只是可選隔離技術之一 | 需要經核准的隔離Runner；Docker單獨並不等同完整安全隔離，也不是現在啟用未知程式的理由 |

建議優先順序：核准獨立開發PostgreSQL（專案限定DB/各schema、最小權限帳號、測試資料與備份/清理策略）→ 決定native/公司開發服務/容器的維運方式 → 決定provider/遷移工具與套件來源。若公司已提供隔離開發DB，可不裝本機Docker；若選Docker Desktop或容器方案，再由環境owner評估授權、虛擬化、網路與資源。本次不選定未核准PostgreSQL版本，不建立帳號、不寫連線字串、不做Migration。

## 4. 人工核准後的Phase1建議範圍

保持WBS P1-01～05：完善骨架與CI、可信身分/RBAC/稽核、經核准的核心資料契約與資料層、審核工作狀態/失敗恢復、Adapter fake contract tests。需求輔導UI/三Gate操作是P2；真實AI分析與跨Repo比較是P3，不能因已有骨架就跳過M0或一次擴張成完整業務系統。

本次最終狀態：**審核資料已備妥，等待人工架構審核。** 所有需程式/架構/環境變更的項目僅提出建議。
