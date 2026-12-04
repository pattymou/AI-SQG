# M0 修訂｜規格符合性矩陣

2026-12-01最後補證：Gate固定版本鏈、最終決策結構、DB跨案讀取及風險期限／撤銷已於可丟棄DEV驗證；正式人員授權、未解問題全集及業務再審仍BLOCKED，不提升下表為完整功能通過。新增證據與根因逐項見[最後整合審核](../m0-closeout/final-integration-review.md)，不變更原始正式需求或D-01～06待核准狀態。

日期：2026-11-30；原規劃來源仍為 `docs/planning` 的六類/9檔供審草案。前次已全文核對的[歷史矩陣](../phase0/specification-compliance.md)及來源抽取/雜湊保留；本次檢查原始檔未變，使用者最新修正指令優先於舊版「Verified一律必有程式行號」限制。

判定層級為**核心模型/契約與設計**，不是完整業務功能或已核准政策。符合=此層級有直接證據；部分符合=仍缺服務/資料整合；不符合=本次層級仍有明確衝突；尚無法驗證=沒有真實實測。

## 十項架構檢查更新

| 項目 | 本次判定 | 檔案/類別與具體證據 |
|---|---|---|
| 公司級C | 部分符合 | `src/Modules/Catalog/Domain/Models.cs`多專案與搜尋/晉升，四模組不變；Orchestrator/持久工作為Phase1未實作 |
| 首案先做模組分析 | 符合（契約） | `Design/Domain/Models.cs` ModuleProposal有責任、介面、變更原因、重用與不拆理由，可只連Intake；測試無既有Repo |
| 三類模組與晉升 | 符合（局部守門） | `Catalog/Domain/Models.cs` Module只能CreateInternal，PromotionPlan逐級並鎖定證據/版本/owner；ModulePromotion需專用人工收據 |
| 只有需求也可開始 | 符合（契約） | RequirementIntake無Repo/圖前置，ReviewCase綁Intake；`Design/Contracts/IDesignBaselineReader.cs`有IRequirementIntakeDrafts，未建立收件API |
| 企業搜尋/跨案 | 部分符合 | CatalogSearchSnapshot保存各Repo授權/Outcome/索引版/新鮮度/時間/失敗與零命中；Contracts增加指定來源比較；沒有實際索引/搜尋服務 |
| RD流程簡化 | 部分符合 | AcceptanceStep增安全保留、復原、卡點/證據；DesignArtifact支援前置流程提案，未做真RD UX實測或核定量化門檻 |
| Gate2對Gate1 | 部分符合 | SharedKernel.ReviewScope、ReviewRun前置G1收據、DesignConformance與DesignChangeRequest；不同Scope被拒，真正程式差異分析未實作 |
| Gate/重送/最終治理 | 符合（局部契約/圖） | ReviewRun有Version/PreviousRun與一次完成；FinalReleaseDecision與RiskAcceptance獨立，圖增加重大偏離回G1與最後人工，完整Orchestrator仍未實作 |
| Adapter解耦 | 符合（靜態邊界） | 四Port、1.0 envelope、受控產物與工具版本；36條參照仍無循環、無供應商或Domain實作穿透 |
| 18專案是否必要 | 部分符合 | 保留原18及四個Application marker，未再增層；仍需第一個核准用例評估成本，不以數量證明架構品質 |

結果：符合5、部分符合5；不是MVP或M0通過率。縮寫模組路徑均位於`src/Modules/`。

## FR-01～14承接

| FR | 本次模型/契約落點 | 判定與剩餘 |
|---|---|---|
| 01 多專案來源 | Project/Repository/SourceRevision/Membership | 部分符合；實際授權/登錄、設備分類/專案關係仍待Phase1/2設計落地 |
| 02 需求輔導 | RequirementIntake、DesignArtifact/ModuleProposal、IRequirementIntakeDrafts | 部分符合；文字可建草案，沒有正式問答/AI或UI服務 |
| 03 固定版本 | CommitId/ReviewScope、G2/G3固定來源及批准鏈 | 符合契約；真實Git讀取未執行 |
| 04 單案分析 | ModuleProposal與Artifact來源/版本 | 部分符合；結構可保存分析，無模型分析實測 |
| 05 搜尋/比較 | CatalogSearchSnapshot、ScopeAudit、CompareAsync契約 | 部分符合；無真實查詢、對照報告或Repo存取 |
| 06 工具證據 | envelope1.0/Artifact/Disabled、Evidence種類與digest | 符合契約；工具全部停用，未把停用算通過 |
| 07 RD驗收 | Session/Step安全、復原、卡點與證據欄位 | 部分符合；獨立RD、流程對照/UX實測尚無 |
| 08 問題/退件 | Finding.RuleVersionId、三態確信、RunRuleVersion、重送鏈 | 符合局部契約；正式報告/退件服務尚無 |
| 09 權限/稽核 | trusted principal+IApprovalAuthority/DenyAll、Approval/Risk/Final與追加式草案 | 部分符合；OIDC/RBAC/不可覆寫DB與撤銷尚未整合 |
| 10 文件版本 | DesignArtifact種類/來源/作者/前版/確認、DesignVersion不可變集合 | 符合契約；真實儲存與上傳/確認權限尚無 |
| 11 首案建議 | ModuleProposal及不拆理由 | 符合契約；真正AI建議評測未執行 |
| 12 成熟度治理 | 內部起始、逐級ModulePromotion與專用人工批准、新版本 | 符合局部契約；相容性證據內容與owner授權需真實驗證 |
| 13 設計符合性 | DesignConformance/Difference/ChangeRequest、Scope與前置批准 | 部分符合；重大差異可標示重審需求，不是自動偵測/完整退件引擎 |
| 14 能力更新 | 搜尋快照、DDL IndexSnapshot/trigger approval、受控索引完整度 | 部分符合；索引更新工作者/事件與查詢實作尚無 |

## 本次十項必要測試追溯

| 要求 | 核心契約／測試證據 |
|---|---|
| 只有需求開始 | RequirementIntake / Text-only intake requires no repository or diagram |
| 第一支程式模組建議 | ModuleProposal / First program can propose modules without existing assets |
| AI草案不能自動核准 | Artifact預設Draft、Freeze需confirmed+receipt；AI/service identity、defaultDeny、AI draft測試 |
| 非程式碼合法證據 | EvidenceKind七類；Verified screenshot無path/line通過、無證據被拒 |
| 未核准不可正式共用 | 私有Module建構、逐級晉升與專用receipt；不可用Design批准、不可跳級、需證據 |
| 不同Commit/Baseline不能沿用 | ReviewScope精確比對、ReviewRun前置鏈與Final scope驗證 |
| 過期風險不能放行 | RiskAcceptance有效區間、Final.Record及消費時本地期限檢查 |
| 未授權不可核准 | authenticated+subject+authority+SoD；DenyAll、unauth、denied、missing subject、自審及最終角色重疊被拒 |
| 查詢失敗不等於無相似 | SearchConclusion從觀察結果推導；Failed/Denied/Stale/空scope皆不能IsCompleteNoMatch |
| 完成歷史不可覆寫 | ReviewRun終態不可改，並發完成僅一次；唯讀快照、DDL append-only草案 |

正式規範追溯：ARCH-003/004/005、DESIGN-001/002對應Intake/Proposal/Promotion/Conformance；QA-002對應完整Commit、RuleVersion、ToolManifestDigest與重送；GOV-001對應Risk/Final；SEC-001/UX-003仍須真正身分/授權/獨立RD整合；UX-001/002已補保留安全/復原/卡點資料，但沒有實際UX判斷。ARCH-001/002仍需授權DUT案例，QA-001/OPS-001仍需失敗恢復/回歸/維運證據。

V-00～V-05全部維持**尚無法以真實案例驗收**。本次合成契約測試不是標註AI品質測試，未虛構誤報/漏報、命中率或UX秒數。D-01～06仍待核准，35項WBS原狀態不倒填。
