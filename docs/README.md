# AI-SQG 架構文件入口

最新：[完整流程驗證與AI整合準備](reviews/full-flow/README.md)。開發後沿用既有功能分頁，真實文字／視覺及程式AI均仍BLOCKED，正式身分與治理狀態不變。

2026-12-02 最新：Owner 授權的[工程師四頁流程](reviews/wizard/README.md)、[DEV 狀態圖](diagrams/wizard-dev.mmd)、[ERD 增量](diagrams/wizard-erd.mmd)、[ADR-015 提案](adr/015-dev-engineer-confirmation.md)。開發前改為工程師確認，非公司品質核准；保留後續品質、RD、最終人工核准／退件。下列舊規格及驗證為歷史，不覆寫正式文件。

最新：Owner授權的[Phase1第一批DEV](reviews/phase1/README.md)已實作，附[驗證](reviews/phase1/verification.md)與[資料保護](reviews/phase1/database-runbook.md)。M0／ADR／D-01～06仍待人工核准，真實身分與正式治理E2E保持BLOCKED；下列M0內容保留供比較。

日期：2026-12-01（Asia/Taipei）。目前狀態：**技術複審Conditional GO；net10及隔離PostgreSQL DEV驗證已完成，正式M0/ADR/六項政策仍待人工核准。**

| 文件 | 內容 |
|---|---|
| [最新M0收尾證據](reviews/m0-closeout/README.md) | net10、PostgreSQL實測／四項GAP、治理核准書、看板／3D唯讀介面確認 |
| [本次M0複審包](reviews/m0-revision/README.md) | 修改/測試/待決策/派生WBS與交付入口 |
| [規格來源](specification-baseline.md) | 初始缺件歷史、後續正式供審來源與本次指令 |
| [模組架構](architecture.md) | 四模組、18專案、資料流、Adapter與信任邊界 |
| [資料模型](data-model.md) | 核心ERD/44表DDL草案與儲存限制 |
| [Gate流程](gates.md) | 需求起始、三Gate與獨立最終人工治理 |
| [安全](security.md) | trusted authority、預設拒絕、Scope/證據與到期檢查 |
| [ADR](adr/README.md) | 001～014，全部Proposed |
| [環境初始盤點](environment.md) | 首次建立時的工具與首用副作用紀錄 |
| [驗證方式](verification.md) | SDK9的console測試與HTTP smoke |
| [初始Phase0歷史](reviews/phase0/specification-compliance.md) | 原d37ad81骨架審查，勿視為本次現況 |

`diagrams/*.mmd`與Markdown圖均為可編輯Mermaid原始檔，未宣稱已渲染PNG/PDF。使用者提供的正式規劃圖SVG/PNG與Word/Excel保持原檔；本次只更新本專案設計與獨立提案，不覆寫正式v0.2。
