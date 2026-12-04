> 2026-12-02 DEV 最新流程修訂：開發前改為工程師確認版本與下載規格，四頁 Wizard；程式完成後保留品質覆核、RD 與獨立授權人工結案。工程師確認不是公司品質核准。詳見[最新設計、操作及驗證](reviews/wizard/README.md)。下列舊流程與證據保留為歷史；D-01～D-06 及 ADR 全部仍待核准。

# 本次執行結果

執行日期：2026-11-30（Asia/Taipei）。工作區：D:\AI-SQG。SDK：9.0.321。組態：Release / net9.0。

| 驗證 | 實際結果 |
|---|---|
| 離線 Restore | 成功；NuGet.Config 清除來源，無第三方套件 |
| Solution Build | 18 個專案成功，0 警告、0 錯誤 |
| 核心契約 console 測試 | 24/24 通過 |
| 架構 console 檢查 | 3/3 通過：18 專案精確依賴圖、違規依賴反向案例、未核准套件反向案例 |
| Development Host | 本機 127.0.0.1:5080/health，HTTP 200，architectureApproved=false |
| 業務端點不存在 | 本機 /reviews 回傳 HTTP 404 |
| 非 Development 啟動保護 | 本機子程序僅使用 Production 環境名稱測試，非零退出並出現預期 guard；未連接任何 Production 系統 |
| Git diff --check | 無空白錯誤；提交前再檢查 staged 內容 |
| PostgreSQL | 工具/服務未找到，DDL 未執行，無資料庫整合測試 |

核心測試涵蓋完整 SHA-1/SHA-256、短 Commit/branch/非 hex 拒絕、搜尋覆蓋語意、證據快照不可被來源 list 變更、證據的專案/問題綁定、確定問題必備位置/證據、不足保留待確認、人工決策的局部資料契約、外部 Adapter 停用與取消。這些不等同授權系統或正式 Gate 驗收。

重現：`./scripts/verify.ps1`，然後 `./scripts/smoke-test.ps1`。原始輸出在 `artifacts/verification/`，刻意不提交 build 產物與執行 log；本文件是提交內的結果摘要。首次建置完成後，因新增證據隔離測試而再執行完整腳本，最終結果如上。Host 程式未變，smoke 無須重複執行。

本次最終 log SHA-256（重跑會因時間/建置耗時而不同）：

| Log | SHA-256 |
|---|---|
| core-tests.log | C1A863B72B557240542DBDE90C83157DEA6BF499A77A9D37B79FAA45893D30B7 |
| architecture-tests.log | 1C967779E2D4080BDB3D92B8A535F7FD63FD690922A0C2B0AD8D7225F22850EC |
| smoke-tests.log | CBF262CE21A471E77C1CD9DCD1F413B28130AD1E7F751EE99A92E43C38C0949C |

本地 Git 採 main 分支，無 remote。沒有既有 Git 作者設定，故提交使用 `AI-SQG Local Automation <ai-sqg-local@localhost>`，以單次 git -c 設定，不冒用使用者或變更全域設定。完整 SHA 由交付回覆提供，避免自我參照。

## 審核前未完成項目

1. 六份正式規格與 C 架構定義未取得，設計/ADR 保持 Proposed；本地 Commit 不代表人工核准。
2. 既有 net9.0 已 EOL；準備受支援 LTS SDK 後改 target/global.json 並重驗。
3. PostgreSQL 版本、DDL 實測、遷移策略、備份及追加式保護尚未實作。
4. 認證授權、真正的 Gate 流程、審核門檻、職責分離、發布整合未實作。
5. AI/Git/Test/Security 實體 Adapter、可信工具與隔離工作者待核准。
6. Blazor UI、RD UX 驗收、效能與安全整合測試尚未開發。

建議下一階段先集中核對 [缺件與決策清單](specification-baseline.md)，由架構與治理負責人核准。之後準備 LTS/PostgreSQL 與安全環境，再安排第一個業務切片。本次到此停止，不直接展開正式業務功能。
