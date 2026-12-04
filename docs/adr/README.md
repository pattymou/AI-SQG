> 2026-12-02 DEV 最新流程修訂：開發前改為工程師確認版本與下載規格，四頁 Wizard；程式完成後保留品質覆核、RD 與獨立授權人工結案。工程師確認不是公司品質核准。詳見[最新設計、操作及驗證](../reviews/wizard/README.md)。下列舊流程與證據保留為歷史；D-01～D-06 及 ADR 全部仍待核准。

# ADR｜M0 整合修訂，全部待人工核准

2026-12-01 Gate1補充（ADR-003／004／005／013／014仍Proposed）：依Owner授權修正四步引導與本機文件讀取。於原Adapter專案限定引用PdfPig[0.1.16]，以來源對應、lock file及錯層／浮動版本負向測試維持邊界，沒有新增Project。DOCX採BCL ZIP/XML，圖片及掃描語意未接入核准模型，需人工確認。準備資料沿用DesignArtifact與受控不可覆寫快照，送審與核准前統一檢查來源新鮮度。這是DEV實作紀錄，非公司套件准入、ADR Accepted或D-01～D-06核准；[細節與限制](../reviews/guided-design/README.md)。

Phase1 DEV補充（仍Proposed）：Owner允許以現有18專案實作第一批DEV，沒有將D-01～06或ADR標為Accepted。採Blazor靜態SSR／原生表單，無互動JS套件；依賴既有libpq的參數化DEV Adapter；SharedKernel新增最小交易／身分／授權port支援跨模組同交易，Domain不引用儲存實作。原Adapter專案名稱保留，但增加DEV provider；未重命名／拆新專案。[目前結果與限制](../reviews/phase1/verification.md)。下列Application marker／DenyAll描述為M0歷史。

2026-12-01最後補證（ADR-002／005／007／012仍Proposed）：新建隔離DEV套用`governance-guards.sql`，不增表／專案；DB session_user及owner管理Membership提供40表RLS，不取代OIDC人類授權。Gate延後驗證、最終預期Scope、風險期限／撤銷及交易鎖取得52 PASS；4項真實整合仍BLOCKED。交易隔離與重試限制見[最後審核](../reviews/m0-closeout/final-integration-review.md)。原表23 PASS／4 GAP為補件前歷史，沒有接受任何ADR或D-01～06。

模型基準：2026-11-30，技術證據更新2026-12-01。ADR-001～014沿用原識別與架構方向；本次net10／隔離PostgreSQL實測不變更**全部Proposed**狀態，沒有自行接受ADR、政策、風險或正式M0。

| ADR | 本次提案／理由 | 限制與重審 |
|---|---|---|
| 001 | 保留Modular Monolith、四模組與18專案；不新增Project或base service等層 | Application仍是marker；第一個核准用例後檢視成本，不以專案數量評分 |
| 002 | 單PostgreSQL/各schema；44表、115FK、41個user trigger已在本機隔離DEV實測 | 23 PASS/0 FAIL/4治理GAP，完整核准鏈／讀取授權／時效仍需可信服務與權限防線，不代表正式M0通過 |
| 003 | ASP.NET Core/未來Blazor；本次僅Development loopback health | 不新增正式UI或審核/部署端點 |
| 004 | 四Port保留，envelope1.0及受控Artifact/payload schema；完整Commit值 | 仍全Disabled；真實供應商、儲存讀取、沙箱與手動證據收件留待後續 |
| 005 | 人工批准由trusted principal＋目標授權＋職責分離；預設DenyAll | 不接受isHuman；完整公司RACI、issuer、人員/服務身分及撤銷仍待核准 |
| 006 | 不引入RAG/Neo4j/Qdrant/微服務 | 基本能力查詢仍是MVP，不能一併延後 |
| 007 | 不變Scope/完整Commit/規則版本、Artifact作者來源、重送與晉升鏈 | C#與DDL局部守門不代表已完成durable storage/防竄改 |
| 008 | 經本次使用者授權，專案內SDK10.0.404／target net10.0，Build／66核心／3架構／3Smoke已實測 | 機器net9與歷史報告保留，不改CSIT/KM／全域PATH；ADR及正式M0仍待人工核准 |
| 009 | 無NuGet的console契約測試保留，新增有風險意義的正反案例 | 不冒稱xUnit或正式V-00～05評測；後續CI/整合測試另案 |
| 010 | 未來持久工作/必要outbox由實際可靠交付需求決定 | 本次沒有Orchestrator、queue或事件平台實作 |
| 011 | RequirementIntake與GateCase解耦；DesignArtifact/ModuleProposal先於Baseline | 確認是產物版本紀錄；Freeze還需正式批准，不把AI建議當核准 |
| 012 | Gate3與FinalReleaseDecision分離；RiskAcceptance有期限/補償/再審條件 | 每次使用放行證據須重驗Scope、時效、撤銷與已核定風險政策 |
| 013 | Severity獨立於Verified/Inferred/InsufficientInformation；非程式證據合法 | 受控位置/hash不代表已實際讀過物件；真正證據完整性/授權須整合驗證 |
| 014 | SearchAttempt保存每Repo授權/索引版/新鮮度/失敗/零命中，晉升只逐級批准 | 不可查/過期/失敗不等於沒相似；索引同步worker尚未實作 |

ApprovalReceipt只由Governance.Domain建構，SharedKernel的InternalsVisibleTo僅開給該組件，方便其他Domain驗證同程序核准結果而不引用Governance.Domain。它不是可由API反序列化的通用憑證，不是跨程序數位簽章；未來由可信讀取服務重新建立並核對持久狀態。此選擇避免新增安全框架或專案，但對可信組合根有依賴，須列入人工複審。
