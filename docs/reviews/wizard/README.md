# 工程師四頁流程整合修訂

2026-12-02。依 Owner 本次指示實作，僅隔離 DEV。起始 HEAD：d4092a496372d7736aafe8b78d82ef63fa7bafdd。這份文件取代舊 DEV 操作說明中「開發前必須獨立人工核准」的要求；原正式 Word／Excel、ADR、D-01～D-06 不改為已核准。

原問題是四步長頁、畫面步驟由準備資料推算，且開發前與公司品質核准共用基準。現在每次 GET 只渲染一個步驟，進度與案件 wizard_step 同源；帶版本的 POST 保存導航，離開、重新登入均讀取最後步驟。第4步工程師確認後，仍停在第4步下載開發規格，再按開始開發進入程式提交。沒有開發前獨立審核障礙。

| 步驟 | 操作與結果 |
|---|---|
| 1 提出需求與文件 | 合併建案、文字需求、選填附件；儲存草稿或下一步 |
| 2 讀取與引導補充 | 實際本機讀取狀態、最多三個當輪問題；短回答不重問，未知保留 |
| 3 設計與模組建議 | 編修本機規則初稿、責任／介面、共用候選與不拆分理由；非真正AI |
| 4 確認設計與下載 | 顯示未驗證事項，工程師明確確認、版本化、下載規格、開始開發 |
| 開發後 | 提交ZIP／Git參照、受控靜態初篩、問題修正重送、品質人工覆核、RD驗收、獨立授權結案 |

實際入口：[本機 DEV](http://127.0.0.1:5080/dev) → 開發工程師 → 我要開發新程式。已建立的舊送審／核准案件保留歷史流程；新的工作台正常操作採工程師確認。舊進階 API 仍有原本準備及獨立核准防護，不會自動轉換已核准歷史。

EngineerConfirmedDEV 與 HumanApproved 是兩種不同資料形狀。工程師確認沒有 ApprovalReceipt、approval_id 必為 NULL；確認者來自可信 DEV session，非表單身分。後續品質審核固定綁定確認摘要、設計版本及來源，RD 必須依賴該次品質核准，最終放行仍由獨立授權人工執行。此 DEV 結案不是 Production 發布命令。

真實文字／視覺 AI 未啟用：本次沒有模型推論、沒有傳送公司資料；本機規則草案不是AI架構分析，圖片及掃描流程語意未理解。現有人工品質覆核是明示 DEV 替代，不能記成 AI 達標。授權模型與資料範圍、正式 OIDC、授權 Git 擷取、真實 RD/DUT 驗收及四項治理 E2E 仍待整合。D-01～D-06 全部待人工核准。

參考：[修訂設計](plan.md)、[DEV功能規格](functional-spec.md)、[驗證紀錄](verification.md)、[流程／狀態圖](../../diagrams/wizard-dev.mmd)、[資料關聯](../../diagrams/wizard-erd.mmd)、[ADR 提案](../../adr/015-dev-engineer-confirmation.md)。

重跑方式（以已備妥的隔離 DEV 為限）：

```powershell
./scripts/start-dev.ps1 -Stop
./scripts/verify.ps1 -EvidenceDirectory artifacts/verification/wizard/net10
./scripts/smoke-test.ps1 -EvidenceDirectory artifacts/verification/wizard/net10
./scripts/start-dev.ps1 -Background -ExpectedSha (git rev-parse HEAD)
python -X utf8 tests/wizard/verify_workflow.py
./tests/guided_design/prepare-browser-fixtures.ps1
node tests/wizard/capture_wizard.mjs
```

Migration：database/wizard-dev-005.sql，執行器 scripts/wizard-dev.py。僅 ai_sqg_phase1_dev／AI-SQG DEV cluster；先 CurrentUser DPAPI 備份及隔離還原，再交易套用、checksum 標記。Host 開啟資料連線時檢查實際 Migration checksum。回復不刪欄、不改寫已產生版本，應以受控備份還原至新的隔離資料庫並核對證據；不可直接對其他環境套用。

後續 006（database/wizard-dev-006.sql）補齊獨立最終人工退件：保存 FinalRelease／ChangesRequested，沒有 ApprovalReceipt 或 FinalReleaseDecision；同一來源無法再結案，必須新來源重做品質與RD。DB close guard 同步拒絕，保留既有003 checksum註記且不擴大角色權限；005、006 都由 Host 驗證各自 checksum。最終退件狀態由不可覆寫決策推導，原本 Approved 品質／RD歷史不被覆寫成退件。

007補上每版工程師確認的唯一索引；008／009讓原工程師撤回舊待審案件，包括已有歷史基準但新版本仍待審的情況。原已核准歷史不轉換；最新已核准版本不可假冒撤回。005～009皆有checksum及DEV目標限制。
