# M0 最後整合修正與驗證

日期：2026-12-01（Asia/Taipei）。起始 HEAD 實查 `e25f10ccac5e09c9403f6b613073d6062e801a97`，工作樹乾淨。M0、ADR 與 D-01～D-06 仍待授權人工核准。

## 環境與變更範圍

Owner 視窗紀錄為 `completed / ownerSubmitted=true`；本次另用既有 DPAPI 設定建立管理員及應用新連線成功。沒有重設密碼、修改密碼規則或讀取其他系統帳密。PostgreSQL 18.7，服務 `AI-SQG-PostgreSQL-18`，Running / Automatic，僅 `127.0.0.1:5432`、SCRAM。管理角色為 `ai_sqg_dev_admin`，不是 `postgres`。

保留四模組、18 專案及 C# 核心契約。新增 `database/governance-guards.sql`，僅允許新建 `ai_sqg_m0_dev_*` 且 cluster marker 正確的隔離 DEV。**既有 `ai_sqg_dev` 只讀，沒有部署補件或執行 Migration**；其原 44 表草案不能當作新防護已上線。本次不操作 CSIT、KM、Production、遠端 Repo 或正式 AI API，不新增表／專案／正式 UI。

測試角色沿用既有密碼，僅驗證期間 LOGIN，結束恢復 NOLOGIN。`ai_sqg_app` 仍只可 CONNECT `ai_sqg_dev`，無治理讀寫權、角色繼承及管理旗標。沒有為通過測試擴大應用權限。

## 四項根因與判定

|防護|已確認根因|修正與證據|DB 層|端到端|
|---|---|---|---|---|
|跨專案存取|複合 FK 只防錯誤關聯，原 DDL 無逐列查詢政策|`can_access_project()` 以 `session_user` 對 owner 管理的 Membership；40 表 RLS。測試帳號只屬 A，可讀 A、看不到 B；偽造 GUC、自增 Membership、寫入 B 被拒，並發讀取隔離|PASS|BLOCKED：共用應用登入尚無可信人類與專案對應|
|Gate 核准鏈|原 FK 只檢查批准存在，不驗證 Purpose／版本／完成狀態／前置邊|`validate_gate_snapshot()`、`check_scope()` 與 deferred trigger；Gate2 綁 Freeze 批准，Gate3 固定同 Commit。合法鏈通過；跳關、錯版本、缺完成 Run 及並發未提交完成被拒|PASS|BLOCKED：可信 issuer、人類／服務區分、RBAC／RACI 未整合|
|最終放行|原 FinalReleaseDecision 可缺三 Gate 關係|`validate_release()` 要求三 Gate、同版本鏈、獨立最終 subject、批准快照／時序；`release_is_effective()` 另核對預期 DesignVersion/Baseline/Digest/Revision。缺 Gate、錯版本、Rejected、同 Gate 核准者及競爭覆寫被拒|PASS（結構／固定版本）|BLOCKED：真實授權、未解問題全集與正式快照重建未實作|
|風險接受期限|原 SQL 未檢查批准與期限時序，消費端未重驗到期／撤銷／版本|`validate_risk_snapshot()` 檢查批准、Finding 來源與期限；消費端以伺服器時間及追加式 `RiskAcceptanceRevoked` 稽核重驗。過期歷史保留但不能新放行；既有證據到期／撤銷即失效；並發撤銷先提交則等待放行被拒|PASS（技術條件）|BLOCKED：撤銷者真實權限、業務再審條件及發布證據消費者未整合|

**四項整體判定仍各為 BLOCKED，不能把局部 DB PASS 當成完整治理已上線。** Host 維持 DenyAllApprovalAuthority，沒有正式批准／放行端點。SQL 合成 subject／Approved 字串僅供測試，不是可信人工授權，也不是公司決策。

## 實際驗證

最終隔離資料庫：`ai_sqg_m0_dev_f997972de437`，只含合成資料。

|驗證|結果|
|---|---|
|DDL／PK／FK／Index|44 表、44 PK、115 FK，所有索引有效|
|Trigger／RLS|56 user triggers（原 41 加 15）；40 張專案範圍表啟用 RLS，四張共用規則表不屬專案列|
|原有 27 項回歸|27 PASS；原 23 項行為保留，四個缺口探測明確斷言拒絕或篩除未授權列，未放寬安全預期或 SQLSTATE|
|新增治理測試|25 PASS，含正向／反向／版本／時間／撤銷，以及跨案讀取、未提交完成、撤銷對放行、最終決策競爭|
|PostgreSQL 合計|**52 PASS、0 FAIL、0 GAP、4 BLOCKED**；BLOCKED 為另外列出的真實整合工作|
|.NET 10 Release Build|SDK 10.0.404／runtime 10.0.15，18 個 net10.0 專案，0 警告／0 錯誤|
|核心契約／架構／Smoke|66/66、3/3、3/3 PASS；沒有拿 .NET 9 舊結果替代|
|Host 邊界|Development health 成功、無審核端點、本機測試子程序的 Production 環境啟動遭拒，沒有操作真正 Production|
|服務重啟|經 UAC 授權僅重啟本 AI-SQG 服務，資料及應用連線恢復；重啟分支不改 ACL／密碼|

入口：`tests/postgres/verify_dev.py`、`governance_cases.py`、`scripts/verify.ps1`、`scripts/smoke-test.ps1`。Commit/Rollback fixture 改用已授權 A 專案的 Repository，仍由原測試角色執行，沒有藉管理員繞過 RLS。新增 15 Trigger 才更新盤點預期，44 表／115 FK／原拒絕條件不變。

第一輪取得 47 PASS / 4 BLOCKED，再補消費時預期 Scope、舊快照 fail-closed 及並發／來源測試至52項；最終另強化舊快照測試的「證據原本有效且尚未撤銷」前置斷言，完整重驗如上。三輪原始 JSON 均保留，不覆寫舊報告或 ZIP。最新結果見`final-evidence/postgresql-final.json`；原始檔位於`artifacts/verification/postgresql/`，.NET證據位於`artifacts/verification/m0-final/net10/`。

## 並發與剩餘風險

治理寫入、風險撤銷與證據消費使用專案級 advisory transaction lock。Deferred check 允許同交易追加批准／基準／關聯。寫入支援 Read Committed 或需重試 40001 的 Serializable，拒絕 Repeatable Read；消費端只接受新鮮 Read Committed／等效 Read Uncommitted，其他固定快照隔離 fail-closed。測試包含兩個獨立 SQL session，沒有以單程序模擬並發。

RLS 不取代 GRANT；owner／SUPERUSER／BYPASSRLS 仍屬信任邊界。`can_access_project` 的 SECURITY DEFINER 固定 search_path 且 PUBLIC 無 EXECUTE。測試權限僅給可丟棄庫內測試角色，Membership 寫入另撤除；正式應用仍無治理權限。`db:<session_user>` 只是本次 DB 原生邊界，不是核准公司人員政策。

消費函式需要預期完整 Scope，仍需未來可信服務從實際目標解析，不能信任前端傳來的版本。有效性是查核當下結果，不能當永久 token；真正發布程序使用時須重驗，平台沒有部署能力。SQL 只檢查跨列 digest 一致，不宣稱已重建 C# canonical snapshot 或封存全部快照成員。

`RiskAcceptanceRevoked` 沿用 AuditLog，未增加表。事件名稱／授權／業務再審政策均為供審技術提案；完整未解 Finding 全集、風險分級豁免、真實人類授權仍 BLOCKED。既有備份／還原、外部證據物件及正式 V-00～V-05 尚未完成實測，不能用本次結果取代。

參考：[PostgreSQL 18 RLS](https://www.postgresql.org/docs/18/ddl-rowsecurity.html)、[交易隔離](https://www.postgresql.org/docs/18/transaction-iso.html)。

## 人工審核與資料包

D-01～D-06 全部待核准、ADR 全部 Proposed，沒有代填核准欄位；正式規劃原檔不變。可提交技術證據供最終 M0 人工審核，是否接受上述技術邊界與 BLOCKED 由授權審核者決定；本次不宣布 M0 通過、不轉入 Phase1。

審核包：`D:\AI-SQG\artifacts\reviews\AI-SQG-M0-Final-Review.zip`。包含必要 AI-SQG 原始碼／csproj／SQL／測試、設計、歷史與最新驗證、簽核書及逐檔 SHA-256 manifest。排除 DPAPI／資料庫檔／runtime log／密碼／.git／安裝檔／其他系統原始碼。Office 原檔改用既有全文抽取與來源 hash，不收原始 Office metadata。最終 Commit／ZIP SHA 由包內 manifest／sidecar／交付回覆提供，避免文件自我參照。
