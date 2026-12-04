# 四頁工程師流程驗證紀錄

2026-12-02，Windows 本機隔離 DEV，.NET SDK 10.0.404／Runtime 10.0.15，PostgreSQL 18.7。保留四模組、18專案。這是技術驗證，不代替 Owner UX 驗收、公司政策或正式發布核准。

| 驗證 | 結果 | 證據／重現來源 |
|---|---|---|
| .NET10 Release Build | PASS，0錯誤／0警告 | artifacts/verification/wizard/net10/build.log |
| 核心契約 | 82/82 PASS（原71＋新增11） | core-tests.log；tests/AI.SQG.Core.Tests |
| 架構依賴 | 5/5 PASS，18專案，無新套件 | architecture-tests.log |
| 新工程師確認／品質／RD／最終核准與退件 | 30/30 PASS | tests/wizard/verify_workflow.py；http-results.json |
| 原HTTP／權限／並發 | 32/32 PASS | tests/phase1/verify_http.py |
| 原完整工作台／修正重送／歷史 | 38/38 PASS | tests/workbench/verify_flow.py |
| 文件與舊正式核准路徑 | 23/23 PASS；真實AI案例D仍BLOCKED | tests/guided_design/verify_flow.py |
| 問答不重複／未知可初稿 | 13/13 PASS | tests/guided_design/verify_qa_progress.py |
| Host重啟與持久化／權限盤點 | 5/5 PASS | tests/phase1/verify_persistence.py |
| DEV Smoke及非DEV拒絕 | 3/3 PASS | scripts/smoke-test.ps1；net10/smoke-tests.log |
| Chrome實際操作 | 12/12 PASS，9張截圖，1366×768／1920×1080、100% | tests/wizard/capture_wizard.mjs；screenshots/manifest.json |

完整四頁驗收：建立案件 → 上傳合成流程圖片 → 讀取（圖片語意仍待人工） → 少量回答與未知保留 → 本機規則初稿 → 離開／重新登入恢復步驟3 → 保存至步驟4 → 工程師確認 → 下載規格 → 開始開發，出現程式提交。每頁只一個 data-wizard-step，進度條與游標一致，均無水平溢出。額外保存確認按鈕、下載與開始開發按鈕的捲動截圖，檢查固定進度列未遮擋操作。

新增後端驗證覆蓋：沒有前置獨立人工審核、工程師確認不製造Approval、錯誤版本及身分拒絕、原始碼必修問題、品質退回重送、過期來源核准拒絕、欠缺RD不得結案、獨立最終人工退件、退件後舊來源由API及DB拒絕放行、新來源重做品質與RD、不可覆寫、偽造確認者、兩個並發確認僅一成功、重大偏離新版本及舊基準失效。沒有執行上傳程式。

005～009僅套用 ai_sqg_phase1_dev／AI-SQG DEV cluster。套用前已有DPAPI備份與新隔離資料庫實際還原；44表、115FK、40個RLS表、70個非系統Trigger。005只增加工程師基準INSERT及游標欄位UPDATE，並有相應模式／身分／版本／封存守衛；006～009不擴權。007唯一索引封住NULL approval_id對原唯一性約束的新分支缺口；008／009只允許原工程師撤回未核准送審，保留歷史版本。工程師仍不能寫Approval，reviewer不能寫FinalRelease，五角色均非管理員、無BYPASSRLS。重啟後資料、附件、Cookie及稽核歷史通過驗證。跨電腦DPAPI／完整異機災難復原未驗證。

過程中一次流程測試被重啟測試中斷，已在重啟結束後重跑；新增006最初遇到原003函式註記，移至獨立欄位checksum，保留原註記後才套用。新增退件衝突最初回400，已改為明確409狀態衝突，沒有放寬驗證或調整拒絕預期來換取通過。最終結果以成功重跑輸出為準。

Git內 evidence/ 是提交前同一實作的合成測試證據；最終Commit的Build、Runtime SHA、瀏覽器截圖及SHA256 manifest存於 Git忽略的 artifacts/verification/wizard。最終啟動以 scripts/start-dev.ps1 -ExpectedSha 核對真正Assembly SHA；不是將文字設定檔SHA當作執行版本。

仍 BLOCKED：真正文字／視覺AI分析、授權Git擷取、正式OIDC與四項真實治理E2E。AI未接入時只有本機解析、明示規則草案／靜態初篩與人工補充品質審核，不能宣稱AI設計或品質分析已完成。D-01～D-06、ADR與正式公司政策全部待人工核准。
