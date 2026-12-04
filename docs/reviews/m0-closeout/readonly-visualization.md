# 一般看板與3D虛擬辦公室｜唯讀擴充確認

日期：2026-12-01。結論：**現有核心狀態與稽核模型可共用為後續唯讀投影的真實來源，無需新增視覺化資料表；現階段沒有可直接驅動畫面的查詢服務或事件發佈實作。** 本次不做動畫、3D、正式UI或新的核心契約。

## 可用資料及呈現規則

| 真實來源 | 未來唯讀視圖的用途／限制 |
|---|---|
| `SharedKernel.ReviewState`、`Reviews.Domain.ReviewCase.State` | Draft/InAnalysis/PendingConfirmation/AwaitingHuman/ChangesRequested/Approved/Rejected/Cancelled；顯示個案真實狀態，不由動畫自行推進 |
| `Reviews.Domain.ReviewRun` | Gate、Scope、Run Version/PreviousRunId、Status、StartedAt/CompletedAt、結果摘要。Completed只表示執行完成，不能單獨顯示「人工核准」 |
| `Governance.Domain.Approval`及Receipt | 顯示明確Purpose、Decision、批准時間與當前Scope是否一致；退回/否決不可發批准收據，舊Commit/基準批准不可套新版本 |
| `RiskAcceptance`／`FinalReleaseDecision` | 顯示風險期限、再審需求、獨立最終決策；Gate3通過不代表放行。消費時重新查時效／撤銷／政策，不能靠畫面顏色授權 |
| `Governance.Domain.AuditLog` | Actor/Action/Target、前後摘要、CorrelationId與RecordedAt，可顯示經授權的歷史時間軸。摘要不是完整事件payload，不能僅靠hash重播還原業務狀態 |
| `CatalogSearchSnapshot` | 呈現失敗、無權、索引過期／不足與完整零命中，不把無資料或工具停用畫成「無風險」 |

檔案位置：`src/SharedKernel/Primitives.cs`、`src/Modules/Reviews/Domain/Models.cs`、`src/Modules/Governance/Domain/Models.cs`、`src/Modules/Catalog/Domain/Models.cs`。

## 目前介面缺口與保留的擴充點

`src/Modules/Reviews/Contracts/IReviewSnapshotReader.cs` 的ReviewSnapshot已有Gate/Scope/版本/前置批准/摘要，尚未包含ReviewState及RunStatus；亦沒有reader的服務實作。AuditLog只有Action字串與摘要，沒有已實作的事件producer、broker、全域順序或可供重播的payload。**不能宣稱現有API現在就能顯示真實即時流程。** `/health`只表示Host健康，不是業務審查狀態。

後續在現有Application/Contracts讀取投影層集中提供一個受Project授權的snapshot，兩種UI共同消費：Case/Run ID、真實State/Status、Gate、Scope、Run Version、Case row_version、AsOfUtc及批准有效性。此為未來介面設計建議，本次未新增DTO、endpoint或表，也不改現有核心契約。

事件可先作為「有變更，請重讀snapshot」通知，不將AuditLog的時間戳或UUID誤當全域單調序號。UI依個案版本與Scope拒絕舊更新；斷線後重新取真實snapshot，不靠本地動畫推算進度。若未來需要可靠事件交付，沿用原ADR-010的實際需求評估，不為3D展示單獨建立事件資料庫。

## 安全與驗收原則

- 一般看板與3D辦公室共用同一查詢與Project授權，不能由前端隱藏按鈕取代後端授權；不可顯示未授權專案、人物或證據。
- 3D座位／位置／移動是client呈現，不回寫ReviewState、Approval或FinalRelease。沒有真實狀態的時候顯示未知／未連線，禁止假進度。
- 後續驗收應使用同一Case/Run/Scope比對兩種UI；退件、版本變更、重送、撤銷、期限及斷線重連均以服務端狀態為準。
- 本次只完成模型與介面缺口檢視；沒有開發或測試視覺化、事件推送或動畫，沒有新增資料表。
