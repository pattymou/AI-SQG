> 2026-12-02 DEV 最新流程修訂：開發前改為工程師確認版本與下載規格，四頁 Wizard；程式完成後保留品質覆核、RD 與獨立授權人工結案。工程師確認不是公司品質核准。詳見[最新設計、操作及驗證](reviews/wizard/README.md)。下列舊流程與證據保留為歷史；D-01～D-06 及 ADR 全部仍待核准。

# 規格來源與本次修訂基準

2026-12-01技術收尾更新：使用者提供Conditional GO；已完成專案net10與本地PostgreSQL DEV驗證，四模組／18專案／核心契約不改。正式來源與既有模型基準保留，六項政策與正式M0仍待人工核准。最新證據見[M0收尾入口](reviews/m0-closeout/README.md)。

日期：2026-11-30（Asia/Taipei）。

初始骨架Commit `d37ad81eed217efd6a4080b70aecb335ac3689ad` 建立時工作區無正式文件；該盤點歷史沒有被改寫成「當時已讀」。後續供審來源已放入`docs/planning`，在文件Commit `d2422197164f9ddf9a30ea740159ad61fefbbd4d` 完成六類/9檔全文核對。原始SHA、可讀性及解析限制見[原始符合性矩陣](reviews/phase0/specification-compliance.md)與[來源清單](reviews/phase0/planning-inventory.json)。

本次從實際乾淨HEAD d242219…開始，依使用者人工審查後修正指令補齊模型/契約/測試/圖文。**該指令授權本次修正，不代表核准M0、公司政策或ADR。** 供審Word/Excel仍為v0.2草案、圖為v0.3；原檔不覆寫，派生WBS提案另存。

| 來源 | 本次使用範圍 |
|---|---|
| 系統架構圖v0.3 | 公司級C、需求起始、首案模組、企業目錄/工具隔離 |
| 業務流程圖v0.3 | Gate1/2/3、退回與獨立最終人工核准 |
| 功能規格v0.2 | FR-01～14、V-00～05、核心模型與D-01～06 |
| 審核規範v0.2 | ARCH/DESIGN/UX/QA/SEC/OPS/GOV、證據及風險治理 |
| 工作規劃書v0.2 | P0/M0與35WBS分期，不因已有骨架就跳過M0 |
| 工作追蹤與20週v0.2 | 六決策、35工作、六案例、依賴與格式；20週待重估 |
| 最新人工審查指令 | 非程式碼Verified證據合法、三態確信、精確核准鏈與Final/Risk、可信身分/SoD |

最新[符合性矩陣](reviews/m0-revision/specification-compliance.md)、[風險](reviews/m0-revision/architecture-risks.md)、[待決策提案](reviews/m0-revision/decision-proposals.md)與[準入報告](reviews/m0-revision/phase1-readiness.md)為本次人工複審入口。歷史Phase0報告保留原判定與SHA，不當成目前已修正狀態。
