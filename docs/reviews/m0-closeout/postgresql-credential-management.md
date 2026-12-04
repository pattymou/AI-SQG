# PostgreSQL DEV 帳密管理確認與 Owner 交接

後續確認（2026-12-01）：Owner已完成安全視窗輸入，狀態為completed／ownerSubmitted=true；最後整合工作另以新連線確認管理員及應用帳號成功。沒有再次重設密碼或改規則；詳[最後整合審核](final-integration-review.md)。下文「等待輸入」為工具建立當時的歷史狀態。

日期：2026-12-01（Asia/Taipei）。僅處理 AI-SQG 本機 PostgreSQL；不是 M0 核准或 Phase 1 工作。
檢查起點 HEAD：`d6c63820a1637308842060764379496708b77371`，當時工作樹乾淨。

## 實際帳號與安裝來源

服務 `AI-SQG-PostgreSQL-18` 為 Running / Automatic；PostgreSQL 18.7，僅監聽 `127.0.0.1:5432`，HBA 僅允許 loopback SCRAM-SHA-256。Windows 服務使用 NetworkService，與 PostgreSQL 資料庫登入密碼無關。

|角色|用途|登入及權限|
|---|---|---|
|`ai_sqg_dev_admin`|安裝時指定的 bootstrap 管理員，日常維護與受控驗證|LOGIN、SUPERUSER、CREATEDB、CREATEROLE、REPLICATION、BYPASSRLS；僅供管理，不供應用程式使用|
|`ai_sqg_app`|未來應用帳號|LOGIN；以上管理權限全部為否，無角色繼承；只可 CONNECT `ai_sqg_dev`，該庫 CREATE/TEMP 均為否；governance USAGE 被拒絕|
|`ai_sqg_owner`|物件及 AI-SQG DEV 資料庫擁有者|NOLOGIN；非管理員|
|`ai_sqg_test_client`|先前拋棄式驗證使用的測試角色|目前 NOLOGIN；非管理員，不作應用帳號|

另有 PostgreSQL 內建 `pg_*` 系統角色，不是額外應用帳號。**沒有名為 `postgres` 的角色**；`postgres` 是維護資料庫名稱，其擁有者為 `ai_sqg_dev_admin`。本次不額外新增 postgres 帳號。

來源可追溯至 `scripts/postgres_dev.py` 的 `secret()`、`password_pipe()` 及 `initialize()`：`secrets.token_urlsafe(48)` 產生初始亂數密碼，DPAPI 加密保存；`initdb -U ai_sqg_dev_admin` 經 ACL 限制且驗證執行檔身分的本機 named pipe 取得初始化密碼。Owner 當時沒有親自設定；此為腳本流程與現存加密設定的查核結果，並非聲稱已取得安裝當下的操作錄影。

## DPAPI 儲存與使用範圍

根目錄：`D:\AI-SQG\artifacts\local-secrets\postgres-dev\`，由 Git 的 `artifacts/` 規則排除。

- `ai_sqg_dev_admin.dpapi`：管理員密碼密文。
- `ai_sqg_app.dpapi`：應用帳號密碼密文。
- `ai_sqg_test_client.dpapi`：已停用測試登入的原有密碼密文。
- `connection-profile.dpapi`：本機端點、資料庫名稱與角色等連線設定密文，不是第二份管理員密碼。

採 CurrentUser DPAPI，未設 LOCAL_MACHINE；綁定建立時的 Windows 使用者身分及其 DPAPI 金鑰環境。目錄 ACL 僅允許該 Windows 使用者、SYSTEM、Administrators。Windows 管理員仍屬信任邊界，不能宣稱此機制抵抗已控制本機的管理員。密碼只在受控程序記憶體短暫解密，不傳入命令列、不輸出、不寫明文檔案。Python/Tkinter 無法保證所有記憶體副本均可抹除。

同一帳號正常登入時可使用現有工具。**換 Windows 帳號、遺失使用者設定檔／DPAPI master keys 或重灌後，僅複製 `.dpapi` 檔案不構成復原方法。** 網域復原能力須由公司 IT 另外確認；本機並未證實已有此能力。一般帳號密碼變更與強制重設的風險不同，任何重設／重灌前均應先確認 DPAPI 與離線復原方案。

## Owner 親自設定與受控設定更新

工具：`scripts/postgres-owner-password.py`。以目前可解密 DPAPI 的 Windows 使用者執行 `pythonw.exe` 開啟遮罩輸入視窗；不得從聊天、命令列或環境變數提供新密碼。

1. 前置只讀檢查：實際資料目錄、cluster marker、loopback、SCRAM、敏感 SQL 記錄防護、管理員及應用新連線、應用權限及角色繼承。
2. Owner 在視窗輸入並確認新密碼，按「設定並驗證」才執行；關閉或取消不變更。依 Owner 指示移除工具自行加入的最低 16 字元限制，不增加密碼複雜度規則；不讀取或比對其他系統的密碼。
3. 管理員密碼以 libpq 在程序內產生 SCRAM verifier，交易內執行 ALTER ROLE；不將密碼明文送入 SQL。先準備 DPAPI 復原密文，原子替換管理員密文後 COMMIT。
4. 使用更新後設定建立新的管理員與應用連線。應用密碼、其權限及服務帳號均不變更；不需要重新啟動服務。
5. 成功後刪除舊密文復原副本；狀態只記錄非秘密結果至 `artifacts/postgres-dev/owner-password-status.json`。其他使用同一受控管理員密文的工具自動取得新密碼，沒有發現另一份需同步的管理員設定。

異常時嘗試 ROLLBACK，並以新連線確認資料庫實際接受哪份密文；僅修復本機密文的一致性，不自動再做第二次密碼變更。若結果不明，保留 private 目錄下 `owner-rotation-old.dpapi`／`owner-rotation-new.dpapi` 等密文並停止，待授權檢查。殘留復原檔案或 lock 會阻擋再次操作。程序崩潰也可能留下 lock；不得未檢查程序與資料庫狀態就刪除。跨檔案與資料庫的程序崩潰一致性仍須人工復原，不宣稱分散式原子性。

Owner 應自行將新密碼保存至公司核准密碼管理器，並訂定交接人及緊急存取方式；此工具不會代替 Owner 建立外部託管，也不會把密碼回傳 Codex。

## 登入、重設與備份復原途徑

|項目|目前狀態|
|---|---|
|受控管理員登入|DPAPI + libpq 新連線已實測成功|
|Owner 互動重設|遮罩視窗與一致性保護已準備；Owner 提交前不執行密碼變更|
|應用登入|SCRAM 新連線已通過；沒有管理權限，governance 資料讀取實際回傳 SQLSTATE 42501|
|遺失 DPAPI／管理密碼的緊急途徑|尚無已演練的獨立復原憑證；須使用 Owner 另行保存的密碼或由 Windows 管理員在另行授權的維護程序處理；本次不切換 trust、不改 HBA|
|備份工具|既有同版 `pg_dump`、`pg_dumpall`、`pg_restore`、`createdb`、`psql` 均存在|
|備份與還原實績|未找到本專案受控備份目錄或成功還原演練紀錄；本次未建立備份或做還原，不能宣稱復原已驗證|

最小待執行備份方案：在私有 ACL 目錄建立 `pg_dump -Fc` 的 `ai_sqg_dev` 單庫備份；以互動 `--password` 提示由 Owner 輸入，禁止將密碼加入 URI、參數或腳本。角色／權限另用 `pg_dumpall --roles-only --no-role-passwords` 保存，不將 SCRAM verifier 放進報告或 Git；另外備份受控設定與版本清單。資料備份本身可能含敏感內容，須另以公司核准方式加密、限制存取並離機保存，不能只放同一顆磁碟。

還原演練：先在隔離 DEV 建立新的 `ai_sqg_restore_<識別碼>`，還原所需 NOLOGIN 角色／權限，在新資料庫以 `pg_restore --exit-on-error --single-transaction` 還原，驗證結構／資料／權限。**不得用既有 `ai_sqg_dev` 或其他資料庫作覆寫目標。** 新電腦須用 Owner 託管的憑證重新設定資料庫登入與 CurrentUser DPAPI；資料庫 dump 不包含完整叢集角色，不能只依賴單庫 dump。

## 本次驗證範圍與待完成

- PostgreSQL 18.7、服務運行、loopback / SCRAM、管理員及應用現有新連線：通過。
- `ai_sqg_app` 無管理員旗標及無角色繼承；其他現存非 template 資料庫 CONNECT 皆為否。維護庫 postgres 雖仍有 PUBLIC TEMP，但應用無 CONNECT，無法利用；本次不額外修改權限。
- 工具輸入條件、Unicode DPAPI 合成資料往返、只回滾的 SQL 語法檢查：通過；未在測試中變更實際管理員密碼。
- `scripts/test_postgres_owner_password.py` 六項離線合成資料測試全數通過，覆蓋成功更新、COMMIT 失敗後受控設定復原、未解決復原檔案阻擋新變更等；不得當作 Owner 真實輪替成功的替代證據。`git diff --check` 通過。
- **Owner 真實密碼提交、輪替後連線結果：等待 Owner 在安全視窗操作；以狀態檔 completed 及後續只讀稽核為準。**
- 未完成：獨立憑證託管確認、離機加密備份、還原演練及 Windows 帳號／重灌交接測試。

參考：[Microsoft DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)、[PostgreSQL 18 備份與還原](https://www.postgresql.org/docs/18/backup-dump.html)。
