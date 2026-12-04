# AI-SQG｜M0 人工複審資料（整合修訂）

日期：2026-11-30（Asia/Taipei）。起始HEAD已實查為 `d2422197164f9ddf9a30ea740159ad61fefbbd4d`，工作樹乾淨，並非假設沿用SHA。

本次依使用者人工審查指令完成核心模型/契約、測試與文件整合。保留四模組、Modular Monolith、可替換Adapter與18專案；沒有正式UI、業務API、DB連線、Migration、AI供應商或部署功能。原始v0.2 Word/Excel及v0.3圖不覆寫。

**已具備提交M0人工複審的資料；M0仍未核准，不得進入Phase1。** D-01～06、ADR與風險接受政策全部待人核准。測試中的批准/風險接受是合成資料，沒有任何公司正式批准。

| 文件 | 用途 |
|---|---|
| [符合性矩陣](specification-compliance.md) | 十項架構、FR14、V6及本次十項契約需求 |
| [M0風險](architecture-risks.md) | 修正證據與剩餘風險，不自行結案 |
| [準入報告](phase1-readiness.md) | 人工複審條件與.NET10必要步驟 |
| [D-01～06提案](decision-proposals.md) | 具體建議、責任與待核准狀態 |
| [WBS檢查](wbs-assessment.md) | 六決策/35工作/V6、依賴與格式處置 |
| [驗證報告](verification-report.md) | 實際Build/Test/Smoke與未驗證範圍 |
| [變更清單](change-list.md) | 本地Commit的實際檔案範圍 |
| [ERD](../../data-model.md)／[Gate](../../gates.md) | 最新圖及不變條件 |
| [模組與Adapter](../../architecture.md)／[ADR](../../adr/README.md) | 仍為Proposed的修訂架構 |

`AI-SQG-WBS-M0-Proposal.xlsx`為獨立派生提案，並非正式v0.2的替換；另附CSV與audit JSON。僅修正六決策文字、六案例摘要與完成率格式，原週數/工作狀態不倒填，依賴重疊仍需人工排程決策。

交付包位於 `artifacts/reviews/AI-SQG-M0-Revision-Review.zip`，附SHA-256 sidecar與逐檔manifest；排除原始Office個人metadata與機器產物，收完整正文快照。派生WBS提案由新Workbook建立，只含已審閱儲存格與非個人自動化metadata。
