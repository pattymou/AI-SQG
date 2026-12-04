# Phase 0｜正式規劃文件符合性矩陣

> 歷史受審基準報告；最新整合修訂與待人工複審狀態見 [M0修訂入口](../m0-revision/README.md)。本文保留當時判定，不當成修訂後現況。

審查日期：2026-11-30（Asia/Taipei）。程式基準：`d37ad81eed217efd6a4080b70aecb335ac3689ad`。本次僅文件審查，不更動程式、資料庫或核准狀態。

## 一、文件可讀性與效力

最初盤點時 `docs/planning` 尚不存在；使用者通知文件已放入後重新盤點，**9/9 檔案已讀取，六類指定文件均具備，無缺件或正文解析失敗**。以下以重新讀取結果為準。各文件只有一個指定版本，未發現較新檔；「目前最新」僅限該資料夾，不代表公司全域最新版。

注意：三份 Word 的文件屬性、Excel 及修訂說明均明載 **規劃草案、尚未核准、Phase 0**；兩圖亦標示草案。它們是使用者本次提供的正式供審來源，**不能當作已人工核准的設計基準**。

| 來源代號 | 實際檔案（相對 Repository 根目錄） | 讀取與證據 |
|---|---|---|
| A | `docs/planning/AI-SQG_系統架構圖_v0.3.svg`、同名 `.png` | SVG 全部文字/節點可解析；PNG 2300×1370 已視覺檢視，核心內容與 SVG 相符 |
| B | `docs/planning/AI-SQG_業務流程圖_v0.3.svg`、同名 `.png` | SVG 可解析；PNG 2300×1390 已視覺檢視；明確有三 Gate 後的「人工最終核准」 |
| F | `docs/planning/AI-SQG_功能需求規格書_v0.2.docx` | ZIP 完整性及 15 個 XML part 通過；全文/表格/頁首頁尾已讀，FR-01～14、V-00～05、D-01～06 |
| P | `docs/planning/AI-SQG_審核規範與驗收基準_v0.2.docx` | ZIP/XML 可解析；全文/表格/頁首頁尾已讀，15 條規範與三種 Finding 確信狀態 |
| W | `docs/planning/AI-SQG_專案工作規劃書_v0.2.docx` | ZIP/XML 可解析；全文/表格/頁首頁尾已讀，35 個 WBS、M0～M5、D-01～06 |
| X | `docs/planning/AI-SQG_工作追蹤與20週時程_v0.2.xlsx` | 5 個工作表全體非空儲存格、4 個公式與 cached value 已讀；35 項工作均未開始、完成率 0 |
| N | `docs/planning/AI-SQG_版本修訂說明_v0.2.md` | UTF-8 可讀；確認新增需求及 20 週須重估 |

完整原始檔 SHA-256 見 [planning-inventory.json](planning-inventory.json)。全文抽取見 [planning-text](planning-text/)；其中行號為抽取行號，**不是 Word 頁碼**。Office 原始檔未修改；未開啟巨集、外部連結或執行內容。

原始SHA以本次收件位元組為準；Git可能正規化SVG/Markdown的換行，清單另提供LF正規化SHA供重新checkout時核對。文字快照保留抽取行號並移除行尾空白、統一LF，不宣稱保留原始排版位元；Office/PNG為二進位，不做換行轉換。

X 的 `openpyxl` 讀取提示未支援擴充格式；另以 ZIP/XML 檢查兩個 extension，確認是完成率資料條及其 ID，已讀取 `L5:L36` 範圍，無額外業務正文。未存回檔案，也未執行 Excel 重算；總數公式 cached=35 並與實際 35 個 WBS 交叉核對。未驗證 Excel 的完整視覺呈現。

## 二、判定方式

- **符合**：在明列的審查層級已有直接證據，不代表整套 MVP 可用。
- **部分符合**：已有設計/模型基礎，但契約、流程或驗證仍不完整。
- **不符合**：既有設計/模型與已提供條文有明確缺口或衝突。
- **尚無法驗證**：需真實輸入、實測或人工決策，本次無足夠證據。

本次評估 Phase 0 的架構承接能力；未要求在本次實作 Phase 2/3 功能。把未實作功能列為差距，是供後續分期與修訂設計使用，**不是授權現在開發**。

## 三、使用者指定十項審查

下列路徑均相對於 `D:\AI-SQG`，程式行號以基準 Commit 為準。

| # | 檢查項目／正式來源 | 判定 | 實際檔案、類別或介面／理由 |
|---|---|---|---|
| 1 | 公司級 C 而非單案審核；W §01、F FR-01/05/14、A ④⑥ | 部分符合 | `src/Modules/Catalog/Domain/Models.cs:5` 的 Project/Repository/Capability/ReuseCandidate 與 `database/schema-draft.sql:50` 明示跨 ProjectId；四模組與版本化 RuleVersion 方向正確。缺 Review Orchestrator、能力目錄更新/完整度模型及設計差異契約，不能以 18 個專案數量認證完整 C |
| 2 | 第一支程式開發前模組分析；F FR-04/11、P ARCH-003/004、V-00 | 部分符合 | `docs/gates.md:50`、`src/Modules/Catalog/Domain/Models.cs:8` Module 有責任邊界設計方向、介面/風險字串；但無 ModuleProposal、變更原因/不拆理由與分析產物契約。`Design/Application/ModuleMarker.cs:4` 無分析服務，尚無 V-00 實測 |
| 3 | 內部/候選/正式共用；F FR-12、P ARCH-005 | 部分符合 | `src/SharedKernel/Primitives.cs:6` ModuleClassification 完整三類，Module 有 owner/version；沒有成熟度晉升、穩定性/相容性證據與人工核准關聯，可直接建立 Shared 值；分類定義符合，升級治理未承接 |
| 4 | 只交需求即可 AI 設計輔導；F FR-02、P DESIGN-001、B 步驟1～5 | 部分符合 | `src/Modules/Design/Domain/Models.cs:5` Requirement 可獨立存在，`docs/gates.md:29` 需求入口符合意圖；`reviews.review_case` 在 `database/schema-draft.sql:89` 強制 design_version_id，`DesignVersion` 要 DocumentUri。缺需求收件/反覆問答/工程師確認與草案來源契約，必須先決定需求案件與 Gate 個案的建立時點 |
| 5 | 既有能力搜尋與跨案比較；F FR-05/14、P ARCH-001、V-01/03/04 | 部分符合 | `src/Modules/Catalog/Contracts/ICapabilityCatalog.cs:7` 提供搜尋與 ScopeDescription；ReuseCandidate 保留來源專案。缺指定多 Repository 比較契約、檢索快照/同步狀態/過期標記；空結果無法留下一筆不依賴候選來源的歷史搜尋紀錄，尚無真實查詢或比對 |
| 6 | RD 流程簡化；F FR-07、P UX-001～003、V-02 | 部分符合 | `src/Modules/Reviews/Domain/Models.cs:16` AcceptanceSession/AcceptanceStep/CorrectionRecord 可記情境、預期/實際與動作次數。未建現況/建議流程對照、安全保留點、卡點/復原/時間與獨立 RD 身分驗證；計數不能證明簡化合理，Gate 1 前置 UX 產物亦未建模 |
| 7 | Gate 2 對照 Gate 1 核准版本；F FR-13、P DESIGN-002、V-05 | 部分符合 | `src/Modules/Design/Contracts/IDesignBaselineReader.cs:5` ApprovedDesignBaseline 含 DesignVersionId/Digest/ApprovalId；ReviewCase 綁 DesignVersionId、ReviewRun 有 BaselineDigest。但沒有 DesignConformance/ChangeRequest、差異清單與批准證明持久綁定；只有 reader 介面，未保證取得的版本已核准且不過期 |
| 8 | 三 Gate 退件/核准/重送與版本；B 步驟7～9、F §03、P GOV-001/§08 | **不符合** | `docs/gates.md:45` 將 Gate 3 人工核准直接連到發布流程，缺 B/F/P 要求的獨立「最終人工核准」整合三 Gate 與風險接受。`src/SharedKernel/Primitives.cs:4` GateType 僅三值；Approval 只有 Gate/TargetId，無最終放行聚合與 RiskAcceptance。ReviewCase/Run 無重送前後版本連結，圖文亦未一致表達重大偏離返回 Gate 1 |
| 9 | AI/Git/測試與核心解耦；W P1-05、P ARCH-004 | **符合（組件依賴層級）** | `src/Adapters/Abstractions/Ports.cs:10` 四個 Port，`src/Adapters/Disabled/DisabledAdapters.cs:5` 隔離實作，`src/AI.SQG.Host/Program.cs:10` 組合；核心 Domain 不引用 Adapter 實作。已重跑精確依賴圖與反向案例。尚無實體供應商，不能宣稱已驗證替換執行或沙箱安全 |
| 10 | 18 專案是否過拆/循環/多餘抽象；P ARCH-003/§09、F FR-11、W P1-01 | 部分符合 | 實際 16 個產品組件＋2 測試專案、36 條 ProjectReference，獨立 DFS 無循環。`tests/AI.SQG.Architecture.Tests/Program.cs:4` 精確允許圖通過。四個 Application 僅 ModuleMarker；Contracts 分離能避免跨模組 Domain 耦合，尚無用例可證明全部層必要；建議保留邊界、停止增層，由審核決定是否整併，不以數量當品質 |

十項結果：符合 1、部分符合 8、不符合 1、尚無法驗證 0。這是架構檢查分布，**不等同 MVP 功能驗收率**。

## 四、FR-01～14 逐項追溯

| FR | 規範／WBS | 判定 | 現有檔案與證據 | 明確差距／後續驗證 |
|---|---|---|---|---|
| FR-01 多專案來源 | SEC-001；P1-03/P2-01 | 部分符合 | `Catalog/Domain/Models.cs` Project/Repository/Revision；`Governance/Domain/Models.cs` ProjectMembership | 專案負責人、設備/系統分類、可見性與關聯專案未完整建模；無登錄服務 |
| FR-02 需求輔導 | DESIGN-001；P2-01/02 | 部分符合 | `Design/Domain/Models.cs` Requirement；`Adapters/Abstractions/Ports.cs` IAiAdvisor | 沒有問答/缺漏/假設清單、AI 草案作者與工程師確認；輸出非結構化設計 |
| FR-03 固定版本 | QA-002；P2-03 | 部分符合 | `Catalog/Domain/Models.cs:14` CommitId；DDL revision 唯一鍵 | GitSnapshotRequest 仍是 string FullCommit；無讀取/來源驗證與執行結果 |
| FR-04 單案設計品質 | ARCH-003/004；P3-02 | 部分符合 | Module 外部介面/維護風險；`docs/gates.md` | 無模組責任/假設/證據的分析輸出；實體 AI 停用 |
| FR-05 搜尋與比對 | ARCH-001；P3-01/03 | 部分符合 | `Catalog/Contracts/ICapabilityCatalog.cs`、ReuseCandidate | 無指定 Repo 組合、差異/成本/不共用理由契約與授權結果實測 |
| FR-06 測試資安證據 | QA-001/002/SEC-001；P2-03/P3-06 | 部分符合 | ITestRunner/ISecurityScanner、AdapterStatus、Evidence | Disabled 明確正確；無工具報告收件/解析、未執行項目清單、artifact 可讀索引 |
| FR-07 RD 驗收 | UX-001～003；P2-04/P3-04 | 部分符合 | AcceptanceSession/Step/CorrectionRecord | 未保證獨立 RD、無卡點/復原/安全步驟/前後流程與原始操作證據綁定 |
| FR-08 報告退件 | QA-002/GOV-001；P2-05 | 部分符合 | FindingSnapshot、RunRuleVersion、ReviewState | Finding 本身沒有適用 RuleVersion 關聯、建議/影響/回覆；重送鏈與報告不存在 |
| FR-09 權限稽核 | SEC-001/GOV-001；P1-02/P2-05 | 部分符合 | Approval/AuditLog/Membership；`docs/security.md` | isHuman 是資料契約不是身分證明；無 RBAC/不可覆寫儲存/正式風險接受 |
| FR-10 文件版本 | DESIGN-001；P1-03/P2-01 | **不符合（模型完整性）** | `Design/Domain/Models.cs:5` 僅 Requirement/DesignVersion + DocumentUri | 缺 DesignArtifact、文件種類、AI/人工來源、修訂/確認、附件多版本關聯；一個 URI 不足承接條文明確要求 |
| FR-11 首案模組建議 | ARCH-003；P3-02 | 部分符合 | Module、Gate 1 文件 | 缺 ModuleProposal 與責任/變更原因/不拆理由，不能把已登錄 Module 當 AI 提案歷史 |
| FR-12 成熟度 | ARCH-005；P1-03/P2-06 | 部分符合 | ModuleClassification、Module owner/version | 缺晉升審核、測試/相容性/維護責任證據與有效版本 |
| FR-13 設計符合性 | DESIGN-002；P2-06/P3-07 | 部分符合 | ApprovedDesignBaseline、ReviewCase/Run | 缺 DesignConformance/ChangeRequest 與重大偏離重審連結；版本核准僅介面意圖 |
| FR-14 受控目錄更新 | ARCH-005/QA-002；P4-06 | **不符合（模型完整性）** | `Catalog/Domain/Models.cs` Capability/ReuseCandidate；SearchCoverage | 無核准後更新事件、同步工作/版本/時間、不同步完整度狀態。SearchCoverage.Failed 不能替代陳舊索引判定 |

本表縮寫路徑 `Catalog/…` 等均位於 `src/Modules/`；Port 路徑位於 `src/Adapters/`。FR 結果為部分符合 12、不符合 2；不是要求本次立即完成實作。

## 五、審核規範追溯（15 條）

| 規範 | 判定 | 直接證據與限制 |
|---|---|---|
| ARCH-001 | 部分符合 | ReuseCandidate/ICapabilityCatalog；缺多 Repo 變更影響矩陣與合理不共用比較 |
| ARCH-002 | 部分符合 | `docs/security.md` 提供邊界原則、四個 Port 解耦；沒有受審 DUT Web UI 案例，Page Object 建議產物未建模 |
| ARCH-003 | 部分符合 | 四模組與 Domain/Contracts 分離；ModuleProposal/變更原因/不拆理由及 V-00 不足 |
| ARCH-004 | 符合（平台靜態邊界） | Ports、DisabledAdapters 與 Host 組合根；不代表已評測外部專案變動隔離能力 |
| ARCH-005 | 部分符合 | 三分類＋owner/version；晉升必備證據/人工決定未建模 |
| UX-001 | 部分符合 | AcceptanceSession.Scenario、AcceptanceStep 計數；缺現況/建議與安全保留點 |
| UX-002 | 部分符合 | RepeatedInputs 欄位；未記已知資料來源、可帶入/批次與不宜簡化理由 |
| UX-003 | 部分符合 | RdSubjectId 有欄位；未驗證非開發者與任務中斷/復原證據 |
| QA-001 | 尚無法驗證 | 本次只測平台骨架；未提供受審專案、失敗/重試/回歸案例，不將骨架測試當受審軟體品質證據 |
| QA-002 | 部分符合 | CommitId、RuleVersion、RunRuleVersion、digest；Finding 規則綁定與可重現工具產物未完整 |
| SEC-001 | 部分符合 | 服務本機 Development guard、Adapter 停用、專案識別碼；OIDC/RBAC/去敏/物件儲存隔離未實作 |
| OPS-001 | 部分符合 | `/health` 與 AuditLog 概念；無 durable job、重試、失敗恢復與備份設計細節 |
| GOV-001 | **不符合（治理模型）** | Approval 無風險接受類型/期限/再審條件；缺整合三 Gate 的最終放行決策 |
| DESIGN-001 | 部分符合 | Requirement 與需求先行文件；缺 AI/人工來源、工程師確認、需求起始案件契約 |
| DESIGN-002 | 部分符合 | IDesignBaselineReader 與 BaselineDigest；缺 DesignConformance/ChangeRequest 與批准連結 |

P §04 的 Unknown 與「已驗證／推測／資料不足」需要明確映射：目前 Severity 多 Informational、無 Unknown；Certainty 只有 Confirmed/PendingConfirmation，合併了推測與資料不足。建議將 Unknown 視為確信/完整度狀態而非硬塞風險嚴重度，但須由規範 owner 核准映射，**本次未修改 enum**。

## 六、正式 V-00～V-05 驗收

六案均標 **尚無法驗證**：未提供經授權且人工標註的案例、模型結果或獨立 RD 操作證據。既有 24 項測試只覆蓋局部資料契約。

| 案例 | 本次已有基礎 | 仍缺證據 |
|---|---|---|
| V-00 首案僅需求 | Requirement/模組分類/停用 IAiAdvisor | 模組/流程提案、假設、不拆理由與人工評分 |
| V-01 授權相似專案 | CapabilitySearchResult/ReuseCandidate | 指定多 Repo、固定 SHA、來源授權與比對報告 |
| V-02 RD 簡化 | AcceptanceSession/Step | 非開發 RD、任務/現況與建議、必要安全步驟及實測 |
| V-03 合理不共用 | Internal/SharedCandidate 類別 | 有根據的維持獨立反例、成本/差異判定 |
| V-04 證據不足 | Certainty/SearchCoverage/FindingSnapshot | 推測/不足分離、Finding 規則版本/來源與缺件報告 |
| V-05 設計偏離 | ApprovedDesignBaseline/ReviewRun | 差異模型、重大變更觸發、重新 Gate 1 核准鏈 |

## 七、文件內部差異與澄清事項

| ID | 實際來源定位 | 具體問題／影響 | 建議（未更改來源） |
|---|---|---|---|
| DOC-01 | X `WBS工作清單!I11` vs X `決策與風險!A6:E11`、W §07 | P0-07 寫「五項待決策」，實際 D-01～06 共六項；會漏掉首案最低輸入與核准原則 | 六項全部納入 M0，正式修訂該儲存格後由 owner 確認 |
| DOC-02 | X `專案總覽!A23:B26` vs `v0.2修訂摘要!A13:C18`、F §07 | 總覽僅列 V-01～04，未列 V-00/V-05；其他文件明確要求六案 | 總覽補齊兩案，避免以舊摘要驗收 |
| DOC-03 | X `WBS工作清單!E16:G16/E18:G18/E25:G25/E28:G28` | P1-05 W5 開始卻依賴到 W6 的 P1-04；P2-02 W7 依賴到 W8 的 P2-01；P3-03 W12 依賴到 W13 的 P3-02；P3-06 W14 依賴到 W15 的 P3-05。若為完成後開始則衝突，若允許部分交付需說明 | M0 重估時標 FS/SS 或部分交付點，不直接把 20 週當承諾 |
| DOC-04 | 三份 Word 首頁、N「仍待核定」、W §09 vs 既有骨架 | 文件稱 Phase 0 不開始程式開發；既有 Commit 已含骨架。前次使用者明確授權建立骨架，但這不代表正式 M0 或 M1 已通過 | 紀錄為既有技術準備成果，仍等待 M0；不倒填 Excel 完成率/核准紀錄 |
| DOC-05 | X `WBS工作清單` XML extension 的資料條 `L5:L36` vs 工作列5～39 | v0.2 已有35工作，部分完成率視覺範圍仍只32列；不影響文字、數值與本次核對 | 後續文件修訂擴充格式範圍；本次不存回 Excel |
| DOC-06 | B「核准後才入庫」 vs F FR-01/02/14/§06 | 可能把需求草案登錄與核准能力入庫混成同一時點 | 建議區分草案專案/候選暫存與核准後能力發布；由流程 owner 確認，不限制僅需求收件 |

沒有把上述問題自行裁定成新的業務要求。詳見 [架構審核](architecture-assessment.md)、[風險](architecture-risks.md) 與 [Phase 1 準入](phase1-readiness.md)。
