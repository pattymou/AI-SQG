# Phase 0｜重大風險與改善優先順序

> 歷史受審基準報告；最新整合修訂與待人工複審狀態見 [M0修訂入口](../m0-revision/README.md)。本文保留當時判定，不當成修訂後現況。

日期：2026-11-30。受審程式：`d37ad81eed217efd6a4080b70aecb335ac3689ad`。風險均為審查發現或待決策，**未自動修改程式、需求、核准或WBS**。

P0：進入Phase 1前須取得明確決策/修訂基準；P1：必須納入已核准Phase 1/2的設計與驗收，相關功能開放前完成；P2：維護與一致性改善，可由架構審核排程。優先序不是產品Finding的Critical/High分級，也不是已發生安全事故的宣稱。

| ID | 優先序／判定確定性 | 證據與正式來源 | 風險／影響 | 建議責任與關閉證據 |
|---|---|---|---|---|
| AR-01 | **P0／已確認未核准** | 三份Word首頁、N「仍待核定」；X `決策與風險!A6:E11` 皆待確認；`docs/adr/README.md:3` Proposed | M0未通過，D-01～06/評測門檻/來源授權沒有已批准決策；把本次審核當Go會繞過治理 | 平台負責人＋主管：完成六決策、RACI、V-00～05評測設計/授權與人工M0紀錄；未關閉即No-Go |
| AR-02 | **P0／已確認模型缺口** | B步驟9、F §03、P GOV-001/§08；`docs/gates.md:45`、`src/SharedKernel/Primitives.cs:4`、`Governance/Domain/Models.cs:6` | Gate3核准與最終放行混用，缺RiskAcceptance的接受人/理由/期限/再審條件，無法整合三Gate與有效例外 | 治理owner＋架構：核准獨立最終決策與風險接受設計、版本失效規則、職責矩陣；後續實作再測過期/越權/跨版本拒絕 |
| AR-03 | **P0／已確認模型缺口** | F FR-10/11/13、W P1-03；`Design/Domain/Models.cs`、`Catalog/Domain/Models.cs`、`Reviews/Domain/Models.cs` | 缺DesignArtifact/ModuleProposal/DesignConformance/ChangeRequest，若直接固化資料庫將使AI草案來源、工程師確認、偏離設計與重新核准無法追蹤 | 架構＋技術審核者：先核准概念模型、版本/作者/差異/提案與正式資產對應；更新ERD/契約/ADR後再進P1資料層 |
| AR-04 | **P0／已確認EOL、相容性待實測** | `global.json:2` SDK9.0.321、`Directory.Build.props:3` net9.0；Microsoft官方生命週期 | 既有net9已EOL，不能作正式Phase1長期環境；僅靜態看來可升級，不能宣稱net10 Build已通過 | 開發環境負責人：核准受支援.NET10 LTS SDK準備方式、pin版本，另案修改target/global/smoke路徑，取得18專案Build/測試/smoke證據 |
| AR-05 | P1／流程風險需決策 | F FR-02/DESIGN-001；`database/schema-draft.sql:89`、`Design/Domain/Models.cs:7` | 需求起始要求尚未設計的DesignVersion/DocumentUri，可能迫使工程師先補架構圖或造假URI；Requirement本身可獨立儲存，故不是已證實UI阻擋 | 架構＋RD代表：定義intake/草案/正式GateCase建立時點；V-00僅文字、無Repo/無圖可走輔導而不能直接核准 |
| AR-06 | P1／已確認一致性缺口 | `Reviews/Domain/Models.cs:6`、DDL ReviewCase/Run/Approval、`docs/data-model.md:112`；P DESIGN-002/QA-002 | Gate2/3 Revision可空，Approval與baseline未強制同快照，無supersedes/前置Gate2Run，完成資料可覆寫；舊批准可能被誤用 | 架構＋資料層負責人：定義不變快照、重送鏈、交易狀態轉移、Gate/Revision/Approval檢查與追加式儲存；後續驗證重大偏離/重送/併發/過期核准 |
| AR-07 | P1／已確認契約缺口 | `Governance/Domain/Models.cs:19` isHuman；`Host/Program.cs`無認證；P SEC-001/UX-003 | 布林值不能證明人類身分或核准權，SubjectId/RdSubjectId不能自行宣稱；跨案讀取易洩漏私有資訊。當前無業務端點，不宣稱現有公開漏洞 | 身分/資安owner：決定OIDC、專案RBAC、核准職責分離與獨立RD檢查；功能開放前負向授權/下載/跨案測試 |
| AR-08 | P1／已確認目錄模型缺口 | F FR-05/14、W P4-06；`Catalog/Contracts/ICapabilityCatalog.cs:6`、`Catalog/Domain/Models.cs:11` | 缺無命中查詢歷史、明確scope snapshot、索引新舊/不同步、核准後更新與指定多Repo比較；無法證明查過什麼，也可能拿過期結果當不存在 | Catalog owner＋Repo權責人：核准搜尋/索引/比較資料契約與失敗完整度語意；未查/無權/過期/空結果均須有不同證據 |
| AR-09 | P1／已確認輸出契約不足 | `src/Adapters/Abstractions/Ports.cs:6` AdapterResult、GitSnapshotRequest.FullCommit；W P1-05/P3-01/02 | 通用Message+digest無可讀payload或artifact位置、版本/來源與結構化輸出，Git字串可繞過CommitId；不利替換、證據重現及人工證據收件 | Adapter/架構owner：核准版本化envelope＋工具專屬payload/ArtifactRef、來源去敏/工具版本/逾時取消規則，後續以fake provider與人工導入測試 |
| AR-10 | P1／已確認追溯缺口 | `Reviews/Domain/Models.cs:9`、`:14`；`SharedKernel/Primitives.cs:8`；P §04/§06/§08 | Run選用規則集合但Finding無規則關聯；無RuleSet/適用範圍/啟用日期；推測與資料不足合併，易失去V-04證據粒度 | 規範owner＋架構：核准Finding-RuleVersion對應、RuleSet快照與三態確信映射；後續驗證規則改版不改歷史、推測不成已驗證 |
| AR-11 | P1／已確認UX模型不足 | `Reviews/Domain/Models.cs:16` AcceptanceSession/Step；P UX-001～003、F V-02 | 只有次數與結果，缺任務阻力、復原/中斷、前後流程、必要安全步驟與獨立RD證據；可能把減少點擊當唯一成功 | RD代表＋流程owner：核准Gate1前置UX提案與Gate3實測格式、安全保留/反例和人員獨立性；不得自訂未核准秒數/成功率 |
| AR-12 | P2／已確認圖文差異 | `docs/diagrams/erd.mmd` vs DDL可空FK/XOR；`docs/data-model.md:101` vs RuleVersion欄位 | ERD將可空來源/互斥批准畫成必選；規則啟用/失效只存在文字，可能導致實作誤讀 | 架構：核准後同步圖、DDL草案與模型欄位，提供可追溯差異清單；本次不改原架構 |
| AR-13 | P2／過拆尚待用例證明 | 四個`src/Modules/*/Application/ModuleMarker.cs:4`；`tests/AI.SQG.Architecture.Tests/Program.cs:25` | 目前無循環，但空Application增加維護成本；精確XML圖不是完整MSBuild/執行期依賴分析，不能證明流程解耦與有用抽象 | 架構：保留編譯邊界，停止增層；第一個用例後檢視是否整併。未來補真正用例/授權/工作恢復測試，更新核准套件白名單 |
| AR-14 | P2／已確認文件不一致，排程語意待確認 | 符合性矩陣DOC-01～06；X五決策/六決策、缺V-00/05摘要、前置依賴重疊 | M0條件與驗收摘要可能漏項；20週可能被誤認成已可執行且有資源承諾的計畫 | 計畫owner：集中修訂摘要/決策數、定義FS/SS依賴、重估35工作與緩衝，保留原版，不自動改完成率 |

表中模組縮寫路徑位於 `src/Modules/`，Host縮寫位於 `src/AI.SQG.Host/`。P0共4項、P1共7項、P2共3項；尚無人對這些風險作接受或關閉。

## 建議改善順序

1. 人工釐清D-01～06、最終批准/風險接受及正式文件草案效力，確認M0審核責任與門檻。
2. 在任何資料庫實作前，集中修訂Artifact/Proposal/Conformance/ChangeRequest與版本鏈；同步ERD、Gate圖、契約與ADR。
3. 核准.NET10環境方案；準備V-00～05標註案例與來源/資料政策，再開M0評審。
4. 只有M0人工Go之後，按P1範圍建立資料層、RBAC、durable job及fake Adapter測試；不得直接跳到P2/P3完整審核功能。

未引入RAG/Neo4j/Qdrant、未操作Production、未自動建立遠端Repo、未將AI意見當成核准，這些限制目前均有遵守；後續不得為關閉風險而繞過。
