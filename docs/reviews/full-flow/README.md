# 完整瀏覽器流程與AI就緒度驗證

2026-12-02。起始 HEAD／Runtime：3f37535be889f7de999bdd01de474bd1faa5c6a8，工作樹乾淨；先讀取原 wizard/completion.json 與盤點文件，再重新測試，沒有以歷史結果冒充本次執行。

保留既有介面風格、四模組、18專案、資料模型及審核契約。修正開發後原本堆疊在同頁的功能，以既有區塊分別呈現程式提交、審查報告、RD驗收、授權結案與完成報告；不重做業務功能。前四步Wizard保留。新頁面位於 /work/{project}/{intake}/code、report、acceptance、closure、completed。

案件預設頁依後端實際來源、品質、RD、結案狀態恢復目前進度；可由上一步／下一步查閱已到達頁面。未到達頁面不顯示未授權操作，POST仍使用原權限、CSRF、版本及DB防護。錯誤上傳會返回程式提交頁並顯示具體原因；最終退件後重送新來源、品質及RD重做；已結案報告提供回到結案證據的入口，不再提示重新驗收。沒有新增資料表、Migration或放寬角色權限。

瀏覽器測試使用安裝的Chrome與內建CDP、真實multipart與原生表單，沒有新增瀏覽器套件：

建立KM案件 → 保存文字需求 → 上傳流程圖片、掃描流程PDF及文字需求PDF → 查看實際讀取／未辨識狀態 → 保存短回答／未知 → 編修及保存設計 → 上一步／下一步 → 重新登入恢復步驟 → 工程師確認及下載規格 → 提交含合成問題的ZIP → 查看遮蔽證據報告 → 拒絕不安全ZIP仍可修正 → 修正提交 → 品質人工退回 → 新版本重送 → 品質人工覆核 → RD紀錄 → 最終人工退件 → 新來源再次品質／RD驗證 → 獨立最終DEV核准 → 工程師返回查看結案及歷史報告。

所有角色均為明示DEV測試身分；RD紀錄是平台操作流程合成驗證，沒有執行上傳程式或真實DUT，不代表實際產品已完成使用驗收、OIDC人類核准或公司發布核准。

| 驗收分類 | 結論 | 邊界 |
|---|---|---|
| UI操作流程 | PASS（DEV合成情境） | 全程真實表單、保存／返回／重新登入、問題及最終退件重送、分頁控制 |
| 文件解析 | PASS（本機支援格式及未辨識狀態） | 文字PDF／DOCX／文字擷取；圖片／掃描語意仍待人工，未宣稱已理解 |
| 真實AI設計分析 | BLOCKED | 未取得可確認授權的文字／視覺服務 |
| 真實AI程式碼審核 | BLOCKED | 只有靜態初篩與人工覆核，非模型審查 |
| 身分授權與正式治理E2E | BLOCKED | DEV角色隔離另有測試；正式OIDC與四項治理E2E仍未完成 |

詳見 [AI盤點與集中缺少設定](ai-readiness.md)。模型輸入／輸出契約與Disabled實作為整合準備，不能當成已啟用AI。D-01～D-06全數待人工核准。

本次具體測試結果與證據範圍見 [驗證紀錄](verification.md)。

執行入口仍為 http://127.0.0.1:5080/dev，選擇開發工程師。重現方式：

```powershell
./scripts/start-dev.ps1 -Stop
./scripts/verify.ps1 -EvidenceDirectory artifacts/verification/full-flow/net10
./scripts/smoke-test.ps1 -EvidenceDirectory artifacts/verification/full-flow/net10
./scripts/start-dev.ps1 -Background -ExpectedSha (git rev-parse HEAD)
./scripts/inventory-ai.ps1
./tests/guided_design/prepare-browser-fixtures.ps1
python -X utf8 tests/full_flow/prepare_fixtures.py
node tests/full_flow/capture_full_flow.mjs
```

原工作台38項、HTTP32項、引導文件23項、問答13項、工程師治理30項及持久化5項分別由原測試腳本回歸。Release／核心／架構／Smoke紀錄於 artifacts/verification/full-flow/net10；瀏覽器檢查與每張圖SHA256於 screenshots/manifest.json；最後版本核對為 completion.json。提交前證據節錄置於 evidence/，最終Runtime／截圖在Git忽略的artifacts中。未修改CSIT／KM／Production或密碼，未自動核准政策。
