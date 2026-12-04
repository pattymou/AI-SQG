> 2026-12-02 DEV 最新流程修訂：開發前改為工程師確認版本與下載規格，四頁 Wizard；程式完成後保留品質覆核、RD 與獨立授權人工結案。工程師確認不是公司品質核准。詳見[最新設計、操作及驗證](reviews/wizard/README.md)。下列舊流程與證據保留為歷史；D-01～D-06 及 ADR 全部仍待核准。

# AI-SQG｜M0 修訂架構（待人工複審）

**Phase1 DEV補充**：Owner已另外授權DEV實作，Application不再只有marker。Catalog管理專案／能力／範圍查詢；Design保存文字、附件與版本；Reviews協調Gate1；Governance供應操作授權與獨立DEV決策。Host使用Blazor SSR／簽章Cookie；既有Adapter專案新增libpq／附件與明示AI替身，Git／測試Runner／安全掃描仍停用。18專案與依賴邊不變。見[目前DEV架構圖](reviews/phase1/architecture.mmd)與[驗證邊界](reviews/phase1/verification.md)。以下M0正文為歷史設計基準，不能當正式身分或政策已上線。

模型基準：2026-11-30，技術收尾更新2026-12-01。保留 Modular Monolith、Catalog/Design/Reviews/Governance 四模組與18專案；沒有新增Project、NuGet、正式UI、審核API或供應商整合。技術複審Conditional GO，正式M0與ADR尚未核准。最新[收尾證據](reviews/m0-closeout/README.md)包含net10與本機PostgreSQL實測及四項未關閉治理GAP。

| 模組 | 本次核心資料與責任 | 跨界限制 |
|---|---|---|
| Catalog | 僅內部起始Module、ModulePromotion/Plan、Capability/ReuseCandidate、CatalogSearchSnapshot/各Repo觀察與索引來源 | AI提案不等於正式資產；晉升必須逐級、證據與專用人工收據 |
| Design | RequirementIntake、DesignArtifact、ModuleProposal、DesignVersion、DesignBaseline、DesignChangeRequest | 只交文字可起步；人工確認是來源紀錄，正式Freeze另需可信人工核准 |
| Reviews | 固定Scope的ReviewRun/重送、RuleVersion/RuleSetVersion、Finding/Evidence、DesignConformance、RD驗收 | 風險與確信分開；固定Commit/基準/前置批准；完成結果不得覆寫 |
| Governance | Approval/Request、IApprovalAuthority、RiskAcceptance、FinalReleaseDecision、AuditLog/Membership | 預設DenyAll；不得用isHuman或客戶端傳入的Subject當授權；最終放行與Gate3分離 |

各模組仍為Domain、Contracts、Application。Domain只依賴SharedKernel；跨模組只走Contracts。Application目前仍僅marker，沒有完整業務協調器或儲存服務。本次加入的是可驗證核心資料契約與局部不變條件，非Phase1實際審核流程。18專案/36條ProjectReference保持不變。

```mermaid
flowchart TB
    H["ASP.NET Core Host / Development / 組合根"] --> C["Catalog.Application"]
    H --> D["Design.Application"]
    H --> R["Reviews.Application"]
    H --> G["Governance.Application"]
    C --> CC["Catalog.Contracts / Domain"]
    D --> DC["Design.Contracts / Domain"]
    R --> RC["Reviews.Contracts / Domain"]
    G --> GC["Governance.Contracts / Domain"]
    D --> Q["跨模組只引用 Contracts"]
    R --> Q
    G --> Q
    D --> P["Adapter Abstractions / envelope 1.0"]
    R --> P
    H --> A["Disabled Adapters"]
    A -. implements .-> P
    H --> AUTH["IApprovalAuthority: 預設 DenyAll"]
    AUTH -. "未配置: 驗證過的身分 / RBAC / 職責分離" .-> TRUST["未來可信安全邊界"]
    CC --> S["SharedKernel: 固定來源 / Scope / 不透明核准收據"]
    DC --> S
    RC --> S
    GC --> S
```

## 可信人工批准邊界

`Governance.Domain.Approval.Record` 同時要求已認證principal、有NameIdentifier、可信`IApprovalAuthority.AuthorizeHuman`回覆授權、不得自己核准自己，並檢查前置版本鏈。最終批准者不得與三個Gate核准人相同。這是骨架的保守限制，**不是自行核定公司的完整RACI或政策**，仍待D-01/D-05。

Host只註冊DenyAllApprovalAuthority，不提供任何核准端點。只有測試使用FixtureAuthority；它不是真OIDC，不會註冊至Host。未來可信authority必須驗證issuer、human/service身分、專案角色、目標資料與提交者、職責分離、凍結基準存在與撤銷/風險政策；不能把已認證或一個claim單獨視為已授權。

ApprovalReceipt建構子僅對Governance.Domain開放，唯讀且不能透過一般client DTO建構。它只是在同一可信程序內的核准結果，不是跨程序數位簽章或防惡意載入組件的機制；讀取持久資料後必須經可信邊界重新驗證，永不接受客戶端自帶收據。

## 資料流

```mermaid
flowchart LR
    I["文字需求 Intake / 無 Repo 無圖"] --> P["AI 草稿與 ModuleProposal"]
    P --> E["工程師確認 / 追加 Artifact 版本"]
    E --> B["可信人工批准 / Freeze DesignBaseline"]
    B --> G2["Gate 2: 固定 Commit / 規則版本 / 前置批准"]
    G2 --> CF["DesignConformance / 證據確信分級"]
    CF -->|"重大偏離 / DesignChangeRequest"| P
    CF --> G3["Gate 3: 獨立 RD / 安全步驟 / 復原"]
    G3 --> F["最終人工決策: 三 Gate + 風險期限"]
    F --> X["只交付證據給既有發布程序"]
    S["Catalog SearchAttempt / 各 Repo 授權與索引新鮮度"] --> P
    F --> U["受控能力索引快照 / 晉升事件"]
    U --> S
    A["AI / Git / Test / Security: Disabled"] -. "版本化輸入輸出 / 受控 Artifact" .-> P
```

`RequirementIntake`不依賴Repo/圖；產物與提案形成DesignVersion，工程師確認後由人工決策凍結DesignBaseline。ReviewScope同時保存Project、DesignVersion、Baseline ID、DesignDigest與可選SourceRevision。Gate1的Baseline ID可以先預留；Gate2/3必須是固定來源，正式儲存層還須確認該凍結基準已存在。

ReviewRun選定RuleVersionIds，重送明列版本與PreviousRunId；Gate2需要Gate1的批准，Gate3需要相同Commit/基準的Gate2批准。DesignConformance重大差異建立DesignChangeRequest回Gate1，不悄悄重寫舊基準。

最終治理另行核對三Gate鏈、所有未解風險的有效RiskAcceptance與最終獨立授權。FinalReleaseDecision只是交給既有發布程序的證據；消費時再次檢查Scope、期限及未來的撤銷/政策，平台沒有部署命令。

## Adapter契約

`src/Adapters/Abstractions/Ports.cs`保留四Port，結果envelope固定SchemaVersion=1.0，保存CorrelationId、SourceIdentifier、ToolName/Version、InputDigest、OutputDigest及不可變Artifact清單。每個Artifact有受控StoreId/ObjectKey、MediaType、PayloadSchemaVersion及SHA-256。Completed必須有output與產物；Disabled/Failed不能偽裝有成功輸出。

Git輸入改用SharedKernel.CommitId，僅允許完整40/64十六進位Commit。控制位置不接受任意URI、路徑逃逸或認證字串，實際讀取仍須由具權限儲存Adapter處理。四個Adapter仍全部Disabled；未送出任何公司資料、未執行外部程式。

## 儲存及部署責任

維持PostgreSQL各模組schema與未來模組專屬交易服務。`database/schema-draft.sql`加`database/governance-guards.sql`已於新建隔離DEV驗證44表、115FK、56 trigger及40表RLS；Gate固定版本鏈、最終決策結構及風險到期／撤銷／消費時Scope檢查通過。補件未套用既有DEV或Production，沒有新增表／專案。DB登入membership不是公司人員授權；可信principal、未解問題全集、完整快照摘要與政策仍BLOCKED，見[最後整合審核](reviews/m0-closeout/final-integration-review.md)。

Host仍只允許Development並綁定127.0.0.1:5080，僅有health。正式OIDC、應用DB存取層、工作者/outbox、CI與Runner皆未建置；本地PostgreSQL DEV服務僅供技術驗證。正式規格原檔保留，六項決策見[待人工核准書](reviews/m0-closeout/governance-decisions.md)。


2026-12-01?????????????????????DEV???????????????[?????](reviews/workbench/README.md)???AI?OIDC????D-01?D-06??????
