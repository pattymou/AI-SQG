> 2026-12-02 DEV 最新流程修訂：開發前改為工程師確認版本與下載規格，四頁 Wizard；程式完成後保留品質覆核、RD 與獨立授權人工結案。工程師確認不是公司品質核准。詳見[最新設計、操作及驗證](reviews/wizard/README.md)。下列舊流程與證據保留為歷史；D-01～D-06 及 ADR 全部仍待核准。

# Gate 1／2／3 與最終治理｜M0 修訂

Phase1 DEV已依Owner授權實作Gate1文字草案→工程師確認→人工退回／核准→新版本重送／Freeze；[實際狀態圖](reviews/phase1/gate1.mmd)。僅獨立DEV reviewer可核准，不是正式人員／公司政策核准；Gate2／3／FinalRelease沒有啟用業務端點，四項真實E2E仍BLOCKED。下列全Gate設計保留為後續核定基準。

狀態：Proposed，等待人工複審；不代表已啟用正式審核流程。AI只產生提案，核准需要可信身分、目標授權與職責分離。D-01～06仍待核准。

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> InAnalysis: 僅需求可開始
    InAnalysis --> PendingConfirmation: 證據不足或工具不可用
    PendingConfirmation --> InAnalysis: 補件建立新快照
    InAnalysis --> AwaitingHuman: 草案與證據版本完整
    AwaitingHuman --> ChangesRequested: 授權人工退回
    ChangesRequested --> Draft: 新設計版本或新 Run / 保留前次關聯
    AwaitingHuman --> Approved: 可信身分 + 授權 + 職責分離
    AwaitingHuman --> Rejected: 人工否決
    Draft --> Cancelled
    InAnalysis --> Cancelled
    PendingConfirmation --> Cancelled
    AwaitingHuman --> Cancelled
    Approved --> [*]: 後續變更建立新個案或版本
    Rejected --> [*]
    Cancelled --> [*]
```

ReviewState為設計規格；未實作完整狀態機服務。ReviewRun已實作的只是局部契約：固定來源/基準/前置批准、重送版本鏈及一次性完成；未建佇列/排程/工作恢復。

```mermaid
flowchart TD
    I["Requirement Intake: 僅文字即可"] --> A["AI 釐清 / 首案模組化 / RD 流程建議"]
    A --> S["記錄搜尋範圍 / 授權 / 索引版本 / 新鮮度"]
    S --> E["已驗證 / 推測 / 資訊不足分開；不可查不等於無相似"]
    E --> V["DesignArtifact + ModuleProposal / 工程師確認版本"]
    V --> H1{"Gate 1 授權人工審核"}
    H1 -->|"退回 / 新草案版本"| A
    H1 -->|"批准並凍結"| B["DesignBaseline / ApprovalReceipt"]
    B --> G2["Gate 2 固定 Commit / RuleVersion / 前置 Gate1 批准"]
    G2 --> C{"DesignConformance"}
    C -->|"重大偏離 / DesignChangeRequest"| A
    C -->|"符合 / 補證據後重跑"| H2{"Gate 2 人工品質決策"}
    H2 -->|"退回: 新 Commit 或新 Run"| G2
    H2 --> G3["Gate 3 獨立 RD 驗收 / 固定同來源及基準"]
    G3 --> H3{"RD 人工驗收"}
    H3 -->|"僅補操作證據: 新 Run"| G3
    H3 -->|"改程式: 新 Commit"| G2
    H3 -->|"需求或架構改動"| A
    H3 -->|"通過不代表放行"| F{"FinalReleaseDecision / 獨立最終人工"}
    F --> R["核對三 Gate 鏈 / 未解風險 / 有效 RiskAcceptance"]
    R -->|"到期 / 版本不符 / 未授權"| HOLD["不得使用放行證據 / 回受影響關卡"]
    R -->|"全部有效"| X["核准證據交既有發布程序 / 平台不部署"]
```

1. **Gate1**：RequirementIntake只需文字，無Repo、無架構圖也可開始。先做單案責任/可變介面/不拆理由與RD流程建議，再搜尋授權能力，形成三類成熟度「建議」。工程師確認產物，可信人工批准精確版本後FreezeBaseline。AI或工程師確認不等於正式批准，提案也不直接發布正式共用資產。
2. **Gate2**：Run固定Revision/Repository/完整Commit、DesignVersion/Baseline/Digest、規則與Gate1批准。重大DesignConformance差異需DesignChangeRequest回Gate1。Verified問題須可驗證證據，截圖/影片/流程文件等不需程式行號；推測與不足分別標示。
3. **Gate3**：需要相同Scope的Gate2批准，獨立RD保存任務、安全保留點、卡點、復原與證據。僅補操作證據建立新Run；改程式回Gate2；改需求/架構回Gate1。Gate3通過本身不發出最終放行。
4. **最終治理**：FinalReleaseDecision整合三Gate核准鏈、同一來源/基準、所有未解風險的RiskAcceptance與獨立最終人工核准。過期接受、版本不符、缺Gate或職責不分離都不可放行。證據只是允許進入既有正式發布程序，平台不部署Production。
5. **重送與歷史**：完成/失敗Run不可改成新結果；以新RunId、遞增Version、PreviousRunId保留前次。設計/Artifact/Module版本與人工決策均追加保存，不覆寫歷史；需要跨Case重開時仍須在未來服務記錄原因與Audit。

2026-12-01最後補證：SQL已於可丟棄DEV驗證Gate2對Freeze批准、Gate3對同Commit的Gate2、三Gate與獨立最終subject，以及使用時風險效力。追加RiskAcceptanceRevoked會使相關證據失效；其他預期Scope或舊快照不得沿用。真實授權與未解問題全集仍BLOCKED，見[最後驗證](reviews/m0-closeout/final-integration-review.md)。

批准者身分與權限不能由isHuman、字串Subject或前端claim自行宣告；Host只有DenyAllApprovalAuthority。實際authority、RACI、嚴重度阻擋/例外、再審條件及撤銷者權限均需核定後實作。完整V-00～05實測尚未發生。


2026-12-01?????????????????????DEV???????????????[?????](reviews/workbench/README.md)???AI?OIDC????D-01?D-06??????
