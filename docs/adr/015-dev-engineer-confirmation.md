# ADR-015：DEV 工程師確認與正式品質核准分離

狀態：Proposed，2026-12-02。Owner 授權 DEV 實作不等於公司正式採納，D-01～D-06 仍待核准。

原模型以獨立人工 Gate1 Approval 作為所有開發前置。Owner 本次明確改為工程師先確認設計並開發，程式完成後才取得品質、RD與最終授權。直接把工程師自我確認寫成 Approved 會混淆品質證據且破壞職責分離，因此採不同型別及資料分支。

保留四模組／18專案／44表；EngineerDesignBasis 是版本化輸入，不是 ApprovalReceipt。design_baseline 新增模式、確認者、確認時間、確認摘要；舊 HumanApproved 保留原三核准鏈，新 EngineerConfirmedDEV 沒有開發前核准。Gate2 固定工程師確認摘要、版本與來源，Gate3 依賴精確 Gate2，FinalReleaseDecision 整合工程師確認與品質／RD的兩筆核准及獨立最終人工證據。既有風險有效期限、撤銷、版本適用、RLS、不可覆寫與角色授權仍生效。

Wizard 游標保存在 review_case；讀取無副作用，導航有 CSRF、身分、版本及可變狀態檢查。確認之後封存設計快照，重大偏離返回 ChangesRequested，重新產生版本和工程師確認，舊版本不得沿用核准。

取捨：同時保留舊正式設計鏈與新 DEV 工程師鏈增加分支，但避免歷史證據改義。不得把 DEV 模式搬入正式環境；正式政策、身分、風險權責與 AI 達標準則須另行核准。本機 AI 不可用時只顯示明示規則初稿與人工覆核。

驗證：新增契約／HTTP／真實瀏覽器測試，加上舊流程回歸。詳見 ../reviews/wizard/verification.md。沒有自行核准政策、風險或正式發布。

最終退件另以 ChangesRequested 決策保留理由與來源，無放行證據；前台與後端依不可覆寫決策顯示需修正。006 DB guard 阻止同來源再放行，工程師新提交需重做品質／RD。沒有賦予最終審核者直接更新案件狀態或新增資料表的權限。
