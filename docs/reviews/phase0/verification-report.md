# Phase 0｜本次驗證報告

日期：2026-11-30（Asia/Taipei）。受審程式基準：`d37ad81eed217efd6a4080b70aecb335ac3689ad`；SDK9.0.321，Release/net9.0。以下均為本次實際執行，與原 `docs/verification-results.md` 的初始歷史報告分開保存。

| 檢查 | 結果 | 證據與限制 |
|---|---|---|
| 規劃文件可讀性 | 9/9檔案、六類文件全部可讀 | 三Word全文/表格/頁首頁尾、Excel五表、SVG文字/XML、PNG視覺檢視、修訂MD；細節與格式限制見符合性矩陣 |
| 原始規劃文件保全 | 9/9 SHA-256與抽取前相同 | `planning-inventory.json`；Office未存回，未重算Excel，未執行巨集/外部連結 |
| Restore | 成功 | 使用現有`NuGet.Config`，無第三方來源或新增套件 |
| Release Build | 18專案，0警告、0錯誤 | 執行既有`./scripts/verify.ps1`；未改程式 |
| 核心契約 | 24/24通過 | 完整SHA、證據一致性/不可變快照、局部人工決策資料、Disabled及取消；不是授權或Gate驗收 |
| 架構檢查 | 3/3通過 | 精確允許圖、非法依賴反向案例、未核准套件反向案例 |
| 獨立依賴分析 | 18節點、36邊、0循環 | 另以Python XML解析所有csproj及DFS，與原測試結果交叉核對，輸出實際專案清單 |
| Host smoke | 3/3通過 | 本次執行`./scripts/smoke-test.ps1`：loopback `/health` HTTP200、architectureApproved=false；`/reviews` HTTP404；以本機Production環境名稱啟動子程序時預期拒絕。沒有操作任何Production系統 |
| .NET10 | **未執行** | 本機僅SDK9；只有官方文件與現有API的靜態相容性評估，未安裝或修改target |
| PostgreSQL/遷移 | **未執行** | 工具/服務未找到，無DB連線/SQL執行或Migration |
| 正式V-00～05 | **尚無法驗證** | 無人工標註/授權資料與AI/RD實測，24項測試不可替代六案例 |

原始Build/Test/Host log位於工作區 `artifacts/verification/`。資料包另外提供移除工作區絕對路徑的UTF-8 log副本；不包含本機帳號、機器憑證、原始錯誤堆疊或環境變數匯出。副本與原始log的雜湊分開記錄，不宣稱去敏副本與原始位元相同。

程式變更核對：提交只允許`docs/`內的正式規劃來源與本次審核文件；`src/`、`tests/`、`scripts/`、`database/`、Solution及建置設定必須相對受審Commit無差異。完成前檢查staged diff與空白錯誤；ZIP另驗證CRC、清單、逐檔雜湊、必要內容、禁止路徑及敏感資料特徵。打包規則見 [review-package.md](review-package.md)。

沒有執行未知來源專案、修改CSIT/KM、建立remote、上傳原始碼、變更系統SDK/服務，或把AI結論當成正式核准。
