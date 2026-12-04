# Phase 0｜架構審核報告

> 歷史受審基準報告；最新整合修訂與待人工複審狀態見 [M0修訂入口](../m0-revision/README.md)。本文保留當時判定，不當成修訂後現況。

日期：2026-11-30（Asia/Taipei）。受審 Commit：`d37ad81eed217efd6a4080b70aecb335ac3689ad`。結論：**公司級 C 方向成立，但核心治理契約尚不完整，建議 M0 No-Go，修訂設計後再由人審核**。本文件是審查意見，不是核准或實作授權。

## 1. 審查範圍與方法

已讀 `docs/planning` 9 份檔案，涵蓋六類指定來源及版本修訂說明；詳見 [符合性矩陣](specification-compliance.md)。三份 Word 與 Excel 明示未核准草案，故本次只提出差異與待決策，不宣稱形成核准設計基準。

全面檢視18個 `.csproj`、所有核心模型與契約、Host/停用 Adapter、兩測試程式、腳本、DDL、ERD、兩份 Gate 圖、模組架構/資料流與10則 ADR。以 XML 解析 ProjectReference 並獨立 DFS 檢查循環，再執行既有 Release Build/測試。本次未改 `src/`、`tests/`、`scripts/`、Solution、全域建置設定或 DDL；未執行受審外部 Repository、資料庫 Migration 或部署。

## 2. 公司級 C 的實際承接程度

正式來源 W §01 將 C 描述為「公司級多專案資料模型、版本化規範、Review Orchestrator、可替換 Tool/LLM Adapter」，F 補充企業能力目錄、需求設計輔導、三類成熟度及設計一致性；**C 不是專案數量或微服務數量**。

現有四模組與 ProjectId、跨專案 ReuseCandidate、RuleVersion 符合方向，不是只能存一個專案的資料設計；單一 ASP.NET Host 也符合 Modular Monolith。缺口在 Orchestrator 的流程/工作契約、提案與核准資產分離、目錄受控更新、設計符合性及最終人工治理，因此不能宣布「完整 C 已落地」。

### 18 個組件與分層

完整實際路徑與36條參照見 [solution-project-inventory.md](solution-project-inventory.md)。

| 組件群 | 專案數 | 實際責任與判斷 |
|---|---:|---|
| SharedKernel | 1 | ProjectId 與共通 enum；無服務。Gate/Certainty 等業務 enum 全共享可能擴大未來變更影響，建議按真正共享程度審查 |
| Catalog Domain/Contracts/Application | 3 | 跨案資產模型/搜尋 reader/空 ModuleMarker；已登錄資產與 ModuleProposal 不可混用 |
| Design Domain/Contracts/Application | 3 | 需求與設計版本/已核准 baseline reader/空 marker；缺文件來源、需求輔導與提案產物 |
| Reviews Domain/Contracts/Application | 3 | Review/規則/證據/RD 操作模型/snapshot reader/空 marker；缺規則逐問題追溯與符合性差異 |
| Governance Domain/Contracts/Application | 3 | 人工決策資料/稽核/成員資格/approval reader/空 marker；缺風險接受與最終放行聚合 |
| Adapter Abstractions/Disabled | 2 | AI、Git、Test、Security 四 Port 與拒絕執行實作；供應商耦合受控，輸出過於通用 |
| Host | 1 | Development-only、loopback、DI、健康端點；沒有治理用例或 UI |
| Core/Architecture Tests | 2 | console harness；局部契約與允許依賴圖，無業務驗收能力 |
| 合計 | 18 | 16 個產品組件＋2測試專案；本次未新增或合併 |

獨立 DFS 檢查 **18節點、36條直接參照、0循環**。Reviews.Application → Governance.Contracts 與 Governance.Application → Reviews.Contracts 不是組件循環，因 Contracts 只依賴 SharedKernel；將來 reader 相互呼叫仍可能形成執行流程遞迴，需由用例設計避免，本次沒有服務實作可動態驗證。

18 個組件對目前約數十個模型確實有維護成本，尤其4個 Application 僅 marker；但 Domain/Contracts 分離提供編譯隔離，並非毫無理由。建議暫保留四模組與 Port 邊界，**不增加 generic repository、base service、每實體獨立專案或事件總線抽象**；等第一個經核准用例顯示成本後，選擇維持三組件或將單模組 Domain/Application 整併、保留 Contracts。整併屬架構變更，須另行人工決定。本次不自行重構。

## 3. ERD／DDL／領域模型差異

| 差異 | 實際證據 | 影響與建議 |
|---|---|---|
| 需求起始案件與設計產物先後 | `Design/Domain/Models.cs:5` Requirement 可獨立存在；`database/schema-draft.sql:89` ReviewCase 必須有 DesignVersion；DesignVersion 有必填文件 URI | F FR-02/DESIGN-001 要求無圖即可開始。決定需求 intake 獨立存在後才建 Gate case，或明確定義 draft version；不可要求人先造不存在的設計文件 |
| DesignArtifact / ModuleProposal 缺位 | `src/Modules/Design/Domain/Models.cs` 僅兩類；`Catalog/Domain/Models.cs` 是登錄 Module | F FR-10/11、W P1-03 指出 AI草案/人工修訂、提案責任/介面/變更原因；需設計稿、文件種類與作者來源、確認/版本、提案與正式資產的關係 |
| Conformance / ChangeRequest 缺位 | ReviewRun 只含 baseline digest；未找到設計差異與變更實體 | F FR-13、P DESIGN-002 要求有差異與重審理由，需對照 DesignVersion/Commit/模組或流程位置，連結原核准與新核准 |
| Finding 未直接綁定規則版本 | `Reviews/Domain/Models.cs:9` RuleVersion、RunRuleVersion 與 `:14` Finding；DDL對應表 | Run 鎖定多規則仍不能知道某個 Finding 來自哪一條。建議 Finding-RuleVersion 明確關聯（一對一或多對多由規範決定） |
| 確信狀態不足與 RuleSet 缺位 | `SharedKernel/Primitives.cs:8` Severity/Certainty；RuleVersion 無適用範圍、啟用日期或 RuleSet | P §04/§08 要求已驗證/推測/不足、RuleSet版本與啟用語意；需核准映射與版本快照，不默默把推測當 Confirmed |
| 重送/跨 Gate 版本鏈不足 | ReviewCase/ReviewRun 無 previous/supersedes 或 Gate2前置 Run；只有 CorrectionRecord 的修正連結 | 同案多 Run 沒有序號/前次關係；Gate 3 的前置 Gate 2 核准及相同來源版本不能明確追溯，Approved/Rejected 之後新個案也無鏈 |
| 最終放行/風險接受缺位 | GateType 僅 Gate1～3、HumanDecision 無風險接受；Approval target 只有單一 Gate | P GOV-001/§08、B步驟9要求三 Gate、未解決風險、接受人/理由/期限/再審條件。需獨立 FinalReleaseDecision/RiskAcceptance 概念或等價契約，不把 Gate 3 驗收當最終放行 |
| 目錄空查詢/陳舊狀態 | ReuseCandidate 必須指定 SourceProject/SourceModule；SearchCoverage 只有4值 | 無命中時沒有可合法綁定的來源候選，也缺同步/索引版本。需獨立 SearchAttempt/ScopeSnapshot 與 CatalogSyncState 或等價模型；不能造假候選 |
| ERD 必選關聯與 DDL 可空欄位不一致 | `docs/diagrams/erd.mmd` 的 Revision→ReviewRun、Capability→ReuseCandidate、DesignVersion/ReviewRun→Approval 都畫必選 parent | DDL `revision_id`/`capability_id` 可空，Approval兩個目標是 XOR。修訂圖的0..1與互斥限制，並明示跨專案 source scope |
| 設計不變性尚無儲存保護 | `docs/data-model.md:112` 已明列未保證；DDL無狀態轉移/追加式 trigger | C# record 只提供值語意，不能防止資料庫覆寫；Approval.isHuman 不能驗證權限。正式寫入服務前補交易、授權、append-only與負向測試 |

以上 `Design/…`、`Catalog/…`、`Reviews/…`、`Governance/…` 皆位於 `src/Modules/`；`SharedKernel/…` 位於 `src/`。本次只指出設計缺口，不擅自新增上述建議實體。

## 4. Gate 流程審查

現有 Draft→InAnalysis→AwaitingHuman→Approved，以及 ChangesRequested→Draft、PendingConfirmation 補件，對基本往返合理。但已提供正式來源要求以下修訂才足以定案：

1. 需求收件/AI輔導/工程師確認須在 Gate 1 核准前完整表達，不以 ReviewCase 的既有必填設計版本阻擋僅需求收件。
2. Gate 1 要先做單案模組與 RD 流程設計，再查授權資產與評估共用；`docs/gates.md` 的 G1大框未表達細分產物。無符合結果仍須保存查詢範圍與未知事項。
3. 圖中 Gate 2 重大偏離返回 Gate 1 的路徑缺失，文字雖有要求，需與 ChangeRequest/新基準連結一致。原核准不可跟著新 Commit自動延用。
4. 退件需區分補證據、程式修正、設計變更；Gate 3 單純補操作證據不應一律要求改程式，但改了程式必須回 Gate 2，改需求/架構則回 Gate 1。
5. Gate 3 是獨立 RD 驗收；之後另有人工最終核准，整合三Gate、同一版本與有效風險接受，才允許交由既有發布流程。本平台不直接發布。
6. 最終狀態保持歷史不變；重送建立新版本/Run，明列前次與被取代關係。取消、拒絕、補件的核准權限、重送入口與併發規則待 D-01/05/06 確認。

建議流程原始碼（供評審討論，未替換現有圖）：

```mermaid
flowchart LR
    I[僅需求 intake] --> C[AI輔導/模組與UX提案/工程師確認]
    C --> G1[Gate 1 人工核准基準]
    G1 --> G2[Gate 2 固定Commit/規則/設計差異]
    G2 --> G3[Gate 3 獨立RD驗收]
    G3 --> F[最終人工核准: 三Gate與風險接受]
    F --> P[交既有發布流程: 平台不部署]
    G2 -->|重大偏離: 新設計版本| C
    G3 -->|改程式: 新Commit| G2
    F -->|證據不足/退回| T[按原因決定受影響關卡]
    T -->|需求或設計變動| C
    T -->|程式或品質證據| G2
    T -->|操作驗收證據| G3
```

退回只重做受影響的關卡及其後續必要核准；具體路由與風險例外須由流程 owner 核准。

## 5. Adapter 與安全界線

四個 Port 的物理隔離良好，Disabled/Failed/Completed 與 CancellationToken 也避免假通過；沒有供應商 SDK 穿透 Domain。主要契約缺口在 `src/Adapters/Abstractions/Ports.cs:6`：所有工具只回傳 Message/ArtifactDigest，缺報告讀取位置、內容類型、版本、manifest與建議/證據索引；Git沒有檔案快照、AI沒有模組/流程結構化提案，與 `docs/architecture.md:92` 的輸出描述尚不一致。

建議釐清：共用結果 envelope（status、correlation、provider/tool/model/prompt版本、schema version、輸入/輸出digest、錯誤/取消語意），搭配工具專屬 payload 或受控 Artifact reference；Git 輸入使用經驗證的完整 Commit 值；保留人工證據導入路徑，未測試≠通過。這些是後續契約提案，不新增本次功能。

`src/Modules/Governance/Domain/Models.cs:19` 的 isHuman 和 SubjectId 可以由一般程式自行傳入，只能檢查資料形式。未來必須由可信 principal、專案 RBAC、職責分離與交易內版本檢查產生決策；本次沒有核准端點，故是正式功能的必要前置缺口，不宣稱已有可利用的公開越權漏洞。

## 6. ADR逐項對照

| ADR | 與正式來源的判定 | 待修訂點 |
|---|---|---|
| 001 模組化單體 | 部分符合 | 四模組方向吻合 W §01；補Orchestrator責任、提案/資產分界，說明保留18組件的代價 |
| 002 PostgreSQL/schema | 部分符合 | 關聯與模組所有權合理；補必需概念、跨模組一致性與追加式儲存設計，DDL尚未實測 |
| 003 ASP.NET/Blazor | 符合（技術方向） | 無完整UI是本次限制；未來需求起始與工程師確認流程須在UI設計承接 |
| 004 Ports/Adapters | 部分符合 | 解耦符合，輸出payload與可重現上下文不足；保留手動證據導入 |
| 005 人工批准 | 不符合（治理完整性） | 補最終人工核准與風險接受；isHuman不能代替授權 |
| 006 不建RAG/圖/向量 | 符合 | F §05/W §01明示非MVP前置；能力基本搜尋仍是MVP，不可一併延後 |
| 007 固定版本/歷史 | 部分符合 | 補DesignArtifact作者來源、重送鏈、Finding規則、Conformance及目錄更新版本 |
| 008 暫用net9 | 不符合（Phase 1環境準入） | 當時暫驗證可追溯；正式Phase 1須轉受支援LTS並重驗，本次不改程式 |
| 009 console harness | 符合（Phase 0骨架） | 24項局部測試可重現；M1還需要RBAC/狀態/工作恢復與CI，不得空跑dotnet test冒充 |
| 010 outbox/inbox | 部分符合 | 原則合理；在工作者真正需要可靠事件時落地，P1-04先確定durable job/失敗恢復，不無條件建大型事件平台 |

全部 ADR 保持 Proposed；此處是評估，不代替原始 ADR 的作者或人工核准者。

## 7. 綜合建議

先完成治理契約及圖文修訂、D-01～06與V-00～05標註評測/來源授權設計，再開M0評審。既有骨架可保留為技術準備，不重寫、不倒填WBS完成率。環境與準入方案見 [phase1-readiness.md](phase1-readiness.md)，每項風險的關閉條件見 [architecture-risks.md](architecture-risks.md)。
