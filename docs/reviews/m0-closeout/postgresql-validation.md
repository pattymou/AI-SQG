# PostgreSQL DEV｜安裝及實際驗證

最後補證：可丟棄DEV`ai_sqg_m0_dev_f997972de437`取得52 PASS／0 FAIL／4真實整合BLOCKED，44表／115FK／56 trigger／40表RLS；既有DEV未部署補件。詳[最後整合審核](final-integration-review.md)。以下23 PASS／4 GAP為補件前歷史，保留供比較。

日期：2026-12-01（Asia/Taipei）。依使用者後續明確授權，在本機建立專用PostgreSQL服務；沒有操作CSIT、KM、其他既有PostgreSQL或Production。初始未找到服務／binaries／DEV設定，Port5432未占用，故沒有覆蓋或移轉既有資料庫。

## 安裝與權限

| 項目 | 實際結果 |
|---|---|
| 來源 | PostgreSQL官方Windows頁面指定的EDB binaries下載來源；18.7-2 win-x64 archive及EDB SHA-256核對成功 |
| 版本 | PostgreSQL **18.7**，仍受官方支援；只解出bin/lib/share，未安裝Docker、pgAdmin或StackBuilder |
| 服務 | **AI-SQG-PostgreSQL-18**，Running，Automatic，使用內建NetworkService，不使用管理員帳號運行 |
| 網路 | **127.0.0.1:5432**；實際監聽與SHOW listen_addresses/port一致；沒有開放IPv6、遠端監聽或防火牆規則 |
| 驗證 | SCRAM-SHA-256，錯誤隨機密碼實際被拒絕；沒有trust驗證 |
| DEV | **ai_sqg_dev**，44張空核心資料表，DDL由NOLOGIN owner角色擁有 |
| 應用帳號 | **ai_sqg_app**，LOGIN／僅CONNECT，SELECT 1成功；不能讀寫治理資料，無superuser/createdb/createrole/replication/bypassrls，不能連postgres/template1 |
| 測試帳號 | ai_sqg_test_client，只在一次性測試庫取得測試用DML；完成後已設為**NOLOGIN** |
| 密碼／連線設定 | 安全隨機生成，實際connection profile與密碼使用Windows DPAPI CurrentUser及受限ACL保存；初始化使用受限本機named pipe，libpq僅在記憶體接收。無聊天／命令列／明文檔案／Git／log密碼；Git內只有本機安全限制、角色候選名與測試工具，沒有實際secret profile或可用憑證 |
| 安裝檔案 | binaries在`artifacts/tools/postgresql18/pgsql`；資料在`artifacts/postgres-dev/data`；secret在`artifacts/local-secrets/postgres-dev`，全部排除Git與審核ZIP |

Windows管理員UAC僅用於本專案服務註冊、ACL修正與重新啟動；沒有新增Windows使用者或修改其他服務。檔案／目錄ACL分別設定，資料目錄僅本機owner/System/Administrators及服務帳號可存取；binaries僅服務讀取。recursive ACL作業限定本工作區，拒絕reparse point。

**維運注意**：資料與密鑰目錄雖在Git忽略的artifacts，屬於正在使用的DEV安裝，不能把整個artifacts當暫存直接刪除或執行`git clean -xfd`；需先由環境owner停止本專用服務並核定備份／清理方式。DPAPI綁定目前Windows使用者，不是可攜式公司secret vault。

來源：[PostgreSQL Windows](https://www.postgresql.org/download/windows/)、[EDB binaries](https://www.enterprisedb.com/download-postgresql-binaries)、[官方版本支援](https://www.postgresql.org/support/versioning/)。本文件不記錄任何秘密值。

## 實際資料庫與測試結果

主要可丟棄測試庫：`ai_sqg_m0_dev_710b41872c7b`。fixture全部為合成資料，含test-only人員／Approved欄值，不是D-01～06、公司風險或M0的正式批准。先前失敗測試庫僅保留診斷用途，沒有清除或覆寫任何外部資料庫。

| 驗證 | 實際結果 |
|---|---|
| DDL建立／模型結構 | `ai_sqg_dev`與全新測試庫成功執行修正後DDL，仍為四schema、44表；沒有新業務表或改核心契約 |
| PK／FK／Index | **44 PK、115 FK、74有效Index**；115包含112組明示FK與3組欄位inline REFERENCES，與草案對應 |
| Trigger／Function | **41個使用者trigger、3個trigger function**；不把PostgreSQL內部FK trigger算入41 |
| Commit／Rollback | 已提交資料可讀；回滾修改不留存；失敗約束測試均在交易內回滾 |
| 關鍵FK／CHECK | 重複PK、跨Project Repo引用、短Commit、缺Evidence的Verified Finding實際被拒絕 |
| 非程式碼證據 | Verified操作影片無程式檔案／行號可合法保存 |
| 歷史保護 | 核准／證據／Finding／Baseline／RuleVersion代表性UPDATE和DELETE被trigger拒絕；完成Run不能覆寫 |
| 合法完成／並發 | Running→Completed可正常完成；兩個SQL connection競爭，同一Run僅一筆commit，另一筆P0001拒絕 |
| 應用權限／SCRAM | app可連DEV，無治理SELECT／DML及管理權；SCRAM verifier型別檢查及錯誤密碼拒絕通過，不輸出verifier |
| 服務重啟 | 以帶唯一requestId的管理員helper重啟本專用服務，確認對應ack；已提交fixture仍在，DEV app新連線恢復 |
| 只讀盤點SQL | `database/dev-validation-readonly.sql`已在專用測試庫實際執行，READ ONLY交易並回滾；它不是完整行為測試的替代 |

最終整合測試：**23 PASS、0 FAIL、4 GAP**。23項涵蓋代表性的行為及所有物件的metadata盤點，並非對115個FK逐一窮舉所有負向情境。

## 已發現並修正的失敗

| 失敗 | 修正與重驗 |
|---|---|
| 第一次DDL：SQLSTATE42601，authorization為保留語法 | 欄位及CHECK引用加雙引號，名稱／業務意義不變；重新在空庫成功建立44表 |
| 合法完成及SQL並發原本P0001誤拒絕 | BEFORE UPDATE尚未計算stored generated column；比較時排除code_baseline_id，其gate/baseline輸入仍禁止修改。最終兩項均通過 |
| 初始化pipe首次拒絕非原始PID | Windows initdb會以受限token重啟子程序；改為驗證同一initdb執行檔及短祖先鏈，未確認前不傳secret；其後初始化成功 |
| 服務啟動／runtime ACL維護失敗 | 分別設定file有效權限與directory繼承，先停本服務再管理其runtime ACL、保留client secret身份；完成loopback連線及實際服務重啟測試 |

來源DDL的最終變更僅保留字引號、generated-column比較與說明註解，不重寫模型或治理政策。測試完成後新增的SQL註解不改語意，summary另外保留實測版與最終檔案SHA。

## 四項未關閉治理缺口（不計為通過）

1. 測試用直接DML角色可讀兩個Project；DDL沒有RLS／授權查詢政策。複合FK只保證關聯完整性，不能證明讀取隔離。
2. 直接SQL可讓Gate3指向錯誤Purpose的既有批准；FK沒有單獨驗證完整Gate鏈／同來源Scope與可信身分。
3. 直接SQL可建立沒有三筆ReleaseGate的FinalReleaseDecision；資料庫目前未強制全部最終治理條件。
4. 直接SQL可保存已過期RiskAcceptance；現有SQL未完整保證風險時間、再審／撤銷與證據消費時的錯誤放行防護。

上述測試均回滾，沒有留下新的假放行／假風險接受。現有.NET契約的負向測試與Host預設DenyAll仍有效，app目前沒有寫入權限；但這不能將四項GAP改報成「DB已完整保護」。需由D-01／D-02／D-05核定可信寫入服務、角色權限及必要DB防線，再另案實作與重驗；本次不自行批准政策或開始Phase1。

重現工具：`scripts/postgres_dev.py`、`scripts/postgres-dev-service.ps1`、`tests/postgres/verify_dev.py`。它們固定本機DEV角色／cluster marker，既有資料目錄不重新initialize；重跑整合驗證前需先人工授權啟動本服務的UAC restart helper，避免拿舊ack冒充新重啟。結果保存於`artifacts/verification/postgresql/`，打包只選非秘密JSON證據。
