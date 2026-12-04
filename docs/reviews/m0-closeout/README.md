# AI-SQG｜M0技術收尾證據

**最新整合結果**：[M0最後整合修正與驗證](final-integration-review.md)：SQL 52 PASS／0 FAIL／4 BLOCKED，.NET10 Build及66／3／3通過。新包`AI-SQG-M0-Final-Review.zip`；下列23 PASS／4 GAP為補件前歷史，正式M0仍未核准。

日期：2026-12-01（Asia/Taipei）。起始HEAD實查為`56ff7cae8cf683faeeafc2d3c18c36ffb8561b6d`，工作樹乾淨。第二次技術複審 **Conditional GO** 由使用者提供；**正式M0與D-01～D-06仍待授權人工核准**。

本次保留四模組、18專案與核心契約。安全完成專案範圍.NET10升級、使用者追加授權的本機PostgreSQL安裝與隔離DEV驗證、治理簽核文件與唯讀視覺化擴充評估。沒有正式UI、動畫、3D、新資料表、AI供應商、遠端Repo、Production操作或Phase1業務功能。

| 證據 | 實際結果／文件 |
|---|---|
| [.NET10](net10-validation.md) | SDK10.0.404／runtime10.0.15；18專案Build0警告0錯誤、66核心／3架構／3Smoke通過；net9歷史另存 |
| [PostgreSQL](postgresql-validation.md) | 18.7 Windows專用服務、127.0.0.1:5432、ai_sqg_dev；44表／115FK／41trigger，23 PASS／0 FAIL／4 GAP |
| [治理核准書](governance-decisions.md) | 六項建議、適用範圍、風險、權責與空白核准欄位，全待核准 |
| [看板／3D保留擴充](readonly-visualization.md) | 共用真實核心狀態與授權唯讀投影；不宣稱現有API／事件已能即時顯示，不開發UI或新表 |
| [未結風險](open-risks.md) | 四項DB治理GAP、身分／政策／評測／維運與人工M0條件 |
| [驗證摘要](verification-results.md) | 實際輸出、失敗修正與未執行範圍 |
| [變更清單](change-list.md) | 本次相對起始Commit的完整檔案清單 |

新證據包：`artifacts/reviews/AI-SQG-M0-Closeout-Evidence.zip`，另附SHA-256 sidecar。包內包含版本／來源／hash、net9歷史與net10新結果、PostgreSQL各次結果及最終summary、最新腳本／DDL與文件。原始Office metadata改以既有全文快照；不收SDK／PostgreSQL binaries、資料檔、DPAPI／密碼、機器runtime log或不必要原始碼。Commit與逐檔hash記於包內manifest，避免文件自我參照。

資料已備妥供人工正式M0審核；不得把資料包建立或技術測試通過解讀為M0正式批准。
