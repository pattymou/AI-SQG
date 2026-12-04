> 2026-12-02 DEV 最新流程修訂：開發前改為工程師確認版本與下載規格，四頁 Wizard；程式完成後保留品質覆核、RD 與獨立授權人工結案。工程師確認不是公司品質核准。詳見[最新設計、操作及驗證](docs/reviews/wizard/README.md)。下列舊流程與證據保留為歷史；D-01～D-06 及 ADR 全部仍待核准。

# AI-SQG｜AI 軟體品質治理平台

最新：[完整瀏覽器流程與AI就緒度](docs/reviews/full-flow/README.md)。保留既有UI與四步Wizard，補齊開發後的獨立分頁、完整表單操作驗證及離線多模態／程式AI契約；真實AI設計與程式審查仍BLOCKED，尚未取得核准模型服務，沒有外送公司資料。[集中缺少設定](docs/reviews/full-flow/ai-readiness.md)。

最新操作：提出需求／文件 → 實際讀取與少量補充 → 編修設計／分工 → 工程師確認並下載開發規格。一次一頁，可保存、返回、重新登入續辦；開發前不等待獨立人工審核。未知保留待確認，不冒認AI理解。[最新流程與驗證](docs/reviews/wizard/README.md)。

四模組 Modular Monolith，保留 Catalog、Design、Reviews、Governance、18 個專案、44 張資料表及既有核准契約。

確認後保存帶確認者、時間及摘要的不可覆寫 DEV 開發版本，不產生正式品質核准。程式提交綁定該版本與來源，受控靜態初篩、品質人工覆核、修正重送、RD驗收後，由獨立授權人核准或退件；最終退件不得直接重用舊來源放行。舊人工設計核准案件及三Gate歷史仍保留，不自動轉換。

**尚未啟用真實文字／視覺 AI。** 本機規則追問、設計準備及靜態程式檢查不是模型分析。案例 D、正式 OIDC 與四項真實治理 E2E 仍 BLOCKED，D-01～D-06 待核准；不代表 Owner 使用者驗收、公司正式放行或 Production 部署。

人工複驗：[本機 DEV](http://127.0.0.1:5080/dev)，選「開發工程師」。詳見[四頁操作](docs/reviews/wizard/README.md)、[模型盤點與缺少設定](docs/reviews/guided-design/ai-inventory.md)、[本次驗證](docs/reviews/wizard/verification.md)。

後續工程師工作台保留程式 ZIP／Git 參照提交、靜態證據報告、修正重送、獨立 RD 使用驗收及授權 DEV 結案；真實 Git 擷取及 DUT 執行尚未接入。保留[原工作台紀錄](docs/reviews/workbench/README.md)、[字體改善紀錄](docs/reviews/ui-readability.md)、[M0 紀錄](docs/reviews/m0-closeout/README.md)及[待核准治理決策](docs/reviews/m0-closeout/governance-decisions.md)。

.NET 10 SDK 10.0.404／Runtime 10.0.15 位於專案 artifacts；PostgreSQL 18.7 僅 127.0.0.1:5432，業務測試只用 ai_sqg_phase1_dev。Host 僅允許本機 Development，五個專用 DEV 登入均無管理員權限；最新 DEV 修訂使用已備份驗證的 005 前向 Migration，增加受限工程師基準 INSERT／游標欄位更新權限，並同步加上身分、版本及不可覆寫守衛；未更改密碼或授予管理員權限。PDF 解析只增加 Adapter 內版本鎖定的必要套件，未安裝全域工具。

管理員與應用秘密、Cookie、附件、備份位於 Git 忽略且受 ACL／CurrentUser DPAPI 保護的 artifacts/local-secrets/postgres-dev，請勿清除此正在使用的資料目錄。

```powershell
# 已在執行時，先以同一腳本 -Stop 停止本專案 Host 再建置
./scripts/verify.ps1 -EvidenceDirectory artifacts/verification/wizard/net10
./scripts/smoke-test.ps1 -EvidenceDirectory artifacts/verification/wizard/net10
./scripts/start-dev.ps1 -Background -ExpectedSha (git rev-parse HEAD)
python -X utf8 tests/wizard/verify_workflow.py
./tests/guided_design/prepare-browser-fixtures.ps1
node tests/wizard/capture_wizard.mjs
```

只修改 AI-SQG，不修改 CSIT、KM、正式規格 Word／Excel 或 Production；未建立遠端 Repository，未將公司文件傳往外部 AI。
