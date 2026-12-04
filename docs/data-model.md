> 2026-12-02 DEV 最新流程修訂：開發前改為工程師確認版本與下載規格，四頁 Wizard；程式完成後保留品質覆核、RD 與獨立授權人工結案。工程師確認不是公司品質核准。詳見[最新設計、操作及驗證](reviews/wizard/README.md)。下列舊流程與證據保留為歷史；D-01～D-06 及 ADR 全部仍待核准。

# 核心資料模型與 ERD｜M0 修訂

Phase1 DEV：既有44表及Domain模型不變，Migration001／002新增DEV actor／狀態與送審封存防護，最終115FK／67Trigger／40表RLS；使用真實ReviewCase、ReviewRun、DesignVersion、Approval與AuditLog保存操作及未來看板／3D來源，未增加事件表或動畫。[實測與限制](reviews/phase1/verification.md)。下列41Trigger／23 PASS描述為早期歷史，非最新DEV結果。

模型基準：2026-11-30；驗證更新：2026-12-01；正式M0仍未核准。完整可編輯DDL：[schema-draft.sql](../database/schema-draft.sql)。維持44表／四schema；已在本機隔離DEV實際執行，44PK／115FK／74有效Index／41個user trigger，23項通過、0技術失敗、4項治理GAP。只修正保留字引號與generated-column trigger比較，沒有新增表或改核心契約；未操作Production。詳見[DB驗證報告](reviews/m0-closeout/postgresql-validation.md)。

```mermaid
erDiagram
    Project ||--o{ Repository : owns
    Repository ||--o{ Revision : immutable
    Project ||--o{ Module : versions
    Module ||--o{ Capability : exposes
    Module ||--o{ ModulePromotion : source_version
    Approval ||--o| ModulePromotion : authorizes
    ModulePromotion ||--|{ PromotionEvidence : requires
    Project ||--o{ SearchAttempt : audits
    SearchAttempt ||--o{ SearchScope : repositories
    SearchScope ||--o{ SearchMatch : observed
    Repository ||--o{ IndexSnapshot : versions
    SearchAttempt ||--o{ ReuseCandidate : supports
    Capability |o--o{ ReuseCandidate : optional_match
    Project ||--o{ RequirementIntake : starts_with_text
    RequirementIntake ||--o{ Requirement : revisions
    RequirementIntake ||--o{ DesignArtifact : authored_revisions
    RequirementIntake ||--o{ ModuleProposal : first_program
    RequirementIntake ||--o{ DesignVersion : drafts
    DesignVersion ||--|{ VersionArtifact : includes
    DesignArtifact ||--o{ VersionArtifact : captured
    DesignVersion ||--|{ VersionProposal : includes
    ModuleProposal ||--o{ VersionProposal : captured
    DesignVersion ||--o{ DesignBaseline : frozen
    Approval ||--o| DesignBaseline : human_only
    RequirementIntake ||--o{ ReviewCase : intake_not_design_required
    ReviewCase ||--o{ ReviewRun : resubmissions
    ReviewRun |o--o| ReviewRun : predecessor
    DesignBaseline |o--o{ ReviewRun : required_for_code_gates
    Revision |o--o{ ReviewRun : required_for_Gate2_Gate3
    Approval |o--o{ ReviewRun : prerequisite_for_code_gates
    ReviewRule ||--|{ RuleVersion : immutable_versions
    RuleSetVersion ||--|{ RuleSetMember : pins
    RuleVersion ||--o{ RuleSetMember : belongs
    ReviewRun ||--|{ RunRuleVersion : pins
    RuleVersion ||--o{ RunRuleVersion : selected
    RunRuleVersion ||--o{ Finding : exact_rule
    Finding ||--o{ Evidence : verified_requires_one
    ReviewRun ||--o{ DesignConformance : compares
    DesignConformance ||--o{ ConformanceDifference : records
    ConformanceDifference ||--|{ DifferenceEvidence : supports
    Evidence ||--o{ DifferenceEvidence : linked
    DesignConformance ||--o{ DesignChangeRequest : major_returns_Gate1
    ReviewRun ||--o{ AcceptanceSession : RD
    AcceptanceSession ||--o{ AcceptanceStep : safety_recovery
    Finding ||--o{ CorrectionRecord : fixes
    Finding ||--o{ RiskAcceptance : human_time_limited
    Approval ||--o| RiskAcceptance : authorizes
    Approval ||--o{ ApprovalPrerequisite : child
    Approval ||--o{ ApprovalPrerequisite : prior
    Approval ||--o| FinalReleaseDecision : independent_final
    FinalReleaseDecision ||--|{ ReleaseGate : exactly_three
    Approval ||--o{ ReleaseGate : Gate_receipts
    FinalReleaseDecision ||--o{ ReleaseRisk : unresolved_findings
    RiskAcceptance ||--o{ ReleaseRisk : effective_acceptance
    Project ||--o{ AuditLog : append_only
    Project ||--o{ ProjectMembership : authorization
```

## 版本與關聯

| 模型 | 版本與不變條件／程式位置 |
|---|---|
| RequirementIntake / Requirement | `Design/Domain/Models.cs`；Intake只有文字、人員與時間即可建立，無Repo/Design前置 |
| DesignArtifact / DesignVersion | 種類、AI/人工/匯入來源、作者、版本、前版、確認人/狀態、受控位置與摘要；已記錄產物的修改/確認以新版本追加。DesignVersion複製不可變集合，digest涵蓋所有產物/提案內容與來源 |
| ModuleProposal / ModulePromotion | Design保存責任、介面、變更原因、重用可能與不拆理由；Catalog.Module.CreateInternal固定內部起始，逐級晉升需Plan摘要、Owner、相容性、證據與專用批准；產生新Module版本ID，舊版本不變 |
| DesignBaseline | 預留Baseline ID不等於已核准；Freeze需所有產物EngineerConfirmed及精確DesignVersion/Digest的正式人工收據。Baseline與版本不可覆寫 |
| ReviewScope / SourceRevision | SharedKernel明確Project、DesignVersion/Baseline/Digest與來源Revision/Repository/完整Commit；不同Commit或Baseline不能套用舊批准 |
| ReviewCase / ReviewRun | Case改綁Intake，不要求先具設計圖；Run才綁Scope。Gate1無程式來源，Gate2/3必須固定來源與前置批准；Run有Version/PreviousRunId/PrerequisiteApprovalId/選定規則，完成或失敗後拒絕重寫，同程序完成以lock保護 |
| RuleVersion / RuleSetVersion / Finding | 規則具適用範圍/有效期間，集合版本鎖定規則；Finding必有RuleVersionId，DDL複合FK確保它在該Run選定集合內。Severity與Verified/Inferred/InsufficientInformation分開 |
| Evidence / FindingSnapshot | 程式、截圖、影片、測試紀錄、流程圖、設計文件與其他；必有受控位置/digest/來源。Verified必有至少一份可驗證證據，不強制程式路徑或行號；有行號時必須正整數且有路徑 |
| DesignConformance / DesignChangeRequest | 差異綁Run及Scope，保存設計元素、實作、理由、重大與證據；重大變更要求設計重審，新版本連結原Baseline |
| RD驗收 | Session的Scenario/RdSubject與Step保存安全保留點、復原、卡點、證據及操作計數；後續服務須驗證非開發RD，不以點擊次數單獨決定合格 |
| Approval / Prerequisite | Purpose區分Baseline、Gate2/3、Promotion、Risk、Final；不可變Snapshot/Scope/人員/理由/時間與前置批准。只有Approved才可產生同程序Receipt |
| RiskAcceptance / FinalReleaseDecision | 接受理由、授權者、期限、補償控制、再審條件及Finding/Scope摘要；有效區間為批准時間含、到期時間不含。最終決策整合三Gate與每個未解Finding，要求獨立最終批准，不提供部署能力 |
| SearchAttempt / SearchScope / SearchMatch | 獨立搜尋快照可保存零命中，不需假造來源候選；每Repo授權、結果、索引版、新鮮度、索引時間、失敗碼；任何失敗/不可讀/過期都不能形成完整零命中 |
| IndexSnapshot / ReuseCandidate | 受控索引版及觸發批准與搜尋候選關聯。實際同步worker未實作；Core Contract不會因索引未更新就推定公司沒有既有能力 |
| AuditLog / Membership | 稽核追加式草案；成員資格由可信來源提供，不能由客戶端自填當證明 |

縮寫模組路徑位於`src/Modules/`。C#核心類別為主要值/快照契約；部分關聯表、目錄索引、儲存用欄位只有DDL草案，並非完整ORM映射。

## DDL對應與限制

Project scoped表採`(project_id,id)`複合鍵；跨案搜尋只在明示source_project_id FK例外。Revision、產物/提案/版本、證據/批准/風險/最終決策等採追加式trigger草案。ReviewRun只允許Running→terminal一次，不能改其來源/基準/規則關聯；後續新審核用新Run。資料庫owner/管理員可繞過trigger，因此不宣稱DB草案是防竄改系統。

Gate1的Run/批准可先保留Baseline UUID，因尚未Freeze，不直接FK到已凍結表。Gate2/3用產生欄位code_baseline_id強制FK到真實DesignBaseline。跨schema批准與Freeze同交易建立，FK為deferred；代表性FK、交易、trigger與並發已實測，完整Gate授權／跨案讀取／風險時效仍未由SQL單獨保證。

ERD以核心概念與正規化關係呈現；可選Revision/前置批准標為0..1。不同Purpose的批准只對應一個target；三Gate批准與最終批准是不同實體關係，不是Approval同時指向兩個互斥目標。

M0最後補件`database/governance-guards.sql`沿用Membership、ApprovalPrerequisite、ReleaseGate、ReleaseRisk與AuditLog，沒有新表；在可丟棄DEV驗證Gate/Scope鏈、40表RLS及風險期限／撤銷。`RiskAcceptanceRevoked`以target_id指向接受紀錄，舊Final歷史保留但消費時失效；`release_is_effective`必須傳入預期DesignVersion/Baseline/Digest/Revision。詳[最終驗證](reviews/m0-closeout/final-integration-review.md)。

仍需正式服務保證：前版同Intake/Project、Artifact/Proposal與Version完整對應、證據實際可讀、有效索引與匹配來源、未解問題全集、真實人類授權、完整摘要重建及再審條件。局部DB/C#測試不能代替真實整合。
