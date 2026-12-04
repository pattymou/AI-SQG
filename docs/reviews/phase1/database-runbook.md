# Phase 1 DEV｜資料庫、Migration與備份

僅`ai_sqg_phase1_dev`，127.0.0.1:5432，PostgreSQL18.7／cluster `AI-SQG DEV`，Owner `ai_sqg_owner`（NOLOGIN）。原`ai_sqg_dev`、M0測試庫、CSIT、KM與Production未執行本次Migration。

## 版本與防護

`scripts/phase1-dev.py prepare`先驗證端點、版本、叢集標記、Owner、SCRAM及敏感SQL記錄防護，建立專用DEV庫，備份並實際還原到新的`ai_sqg_phase1_restore_<識別碼>`，成功才套用：

1. `database/schema-draft.sql`與`governance-guards.sql`：完整M044表／115FK／56Trigger／40表RLS；只新增精確`ai_sqg_phase1_dev`白名單，不放寬其他資料庫或防護語意。
2. `database/phase1-dev.sql`：DEV身分／專案建立／受控稽核、Actor與Gate1轉換保護、明示DEV規則版本及最小操作權限。
3. `database/phase1-dev-002.sql`：封存已送審版本的附件／模組關聯、禁止直接登錄正式共用、決策限目前送審版、終態必有對應核准／退回證據。

最終仍44表、115FK、40表RLS，Trigger共67。初始DDL整批交易；後續002獨立前向交易。DB COMMENT保存001與002雜湊，執行紀錄保存在`artifacts/verification/phase1/migration.json`；已存在不符的非空結構會拒絕覆寫。002曾先套用時，僅能以本機既有成功receipt核對雜湊後補齊標記。Host在每個連線檢查指定資料庫、叢集與已驗證Migration標記，沒有自動Migration或自動部署。

## 權限及秘密

|DEV測試身分|專用DB角色|權限邊界|
|---|---|---|
|dev-engineer|ai_sqg_p1_engineer|建立專案、自己會員範圍內草案／附件／能力／送審；不能寫Approval或Baseline|
|dev-reviewer|ai_sqg_p1_reviewer|僅有會員範圍讀取、目前Gate1決策與Freeze；不能建立需求／正式放行|
|dev-observer|ai_sqg_p1_observer|僅會員範圍唯讀；查詢會追加自己的搜尋稽核，不能變更業務資料|

三角色全部NOSUPERUSER／NOCREATEDB／NOCREATEROLE／NOREPLICATION／NOBYPASSRLS／NOINHERIT，沒有Owner membership。RLS以真正`session_user`判斷，拒絕GUC或前端subject替代。專案建立函式只能給固定DEV工程師／reviewer本案membership，不接受任意subject或角色；無一般會員管理API。原`ai_sqg_app`仍無本庫CONNECT，未擴權。

管理員只由準備／備份腳本使用，Host完全不載入其密碼。三個DEV登入為程式管理的安全亂數密碼，CurrentUser DPAPI保存於`artifacts/local-secrets/postgres-dev/phase1-logins.dpapi`，不顯示、不進Git。管理員Owner密碼未變更，沒有新增密碼規則。

附件位於同一私有ACL根目錄的`phase1-artifacts/`，Cookie簽章金鑰位於`phase1-cookie-keys/`並再以DPAPI保護。應用檢查Project位置前綴、受控StoreId、路徑／reparse point與SHA256，不能用偽造附件位置讀另一案或秘密檔；下載不交給WebRoot靜態服務。

Native libpq的所有值使用PQexecParams綁定參數；密碼僅送入記憶體連線參數。交易／連線每次操作獨立，例外關閉連線即回滾；SQL錯誤只回一般訊息，不回SQL／密碼。可信Windows Owner／DB Owner仍屬信任邊界，不能聲稱抵抗被控制的本機管理員。

## 備份與復原

`python scripts/phase1-dev.py backup`使用既有官方pg_dump自訂格式，先在程序記憶體取得資料，再DPAPI加密至`artifacts/local-secrets/postgres-dev/phase1-backups/`；沒有明文dump檔。pg_dump／pg_restore各自的短暫子程序環境帶PGPASSWORD，命令列、全域環境與log不含密碼；子程序結束後移除該環境副本，不宣稱能抵抗本機管理員讀取程序記憶體。

備份會實際還原到新的受限庫，對比Project、Intake、DesignVersion、Baseline、Approval及AuditLog筆數。還原庫撤除PUBLIC CONNECT，不覆寫現有資料庫。附件另外ZIP後DPAPI加密，逐檔解密／讀取驗證SHA256；這是封裝完整性驗證，不是離機附件還原演練。receipt只含位置、密文hash、筆數與結果，無資料內容或秘密。

實際Migration前與驗證後備份／本機資料庫還原均已完成，receipt見`artifacts/verification/phase1/`及供審evidence。備份是CurrentUser綁定；換Windows帳號或重灌不能僅複製DPAPI檔復原。**離機加密保存、獨立憑證託管、角色／Cookie／附件全套跨機復原與備份保留政策仍未驗證**，不得把本機還原當正式災難復原保證。後續變更先產生新備份及前向Migration，不自動Drop、Disable Trigger或降低RLS。
