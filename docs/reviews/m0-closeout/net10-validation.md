# .NET10 LTS｜升級與實際驗證

日期：2026-12-01（Asia/Taipei）。起始HEAD實查為`56ff7cae8cf683faeeafc2d3c18c36ffb8561b6d`且工作樹乾淨。使用者授權安全使用專案範圍SDK完成升級，不變更CSIT/KM或其他專案設定。

## 安裝與變更

初始機器SDK只有9.0.321。從Microsoft官方10.0發行metadata選取受支援穩定版 **SDK10.0.404／Runtime10.0.15**，下載win-x64 archive後比對官方SHA-512，才解壓至`artifacts/tools/dotnet10`。沒有全域安裝、登錄寫入、移除舊SDK或修改使用者／機器PATH。

| 檔案 | 實際變更 |
|---|---|
| `global.json` | SDK pin為10.0.404，保留latestPatch與禁止prerelease；驗證腳本要求本次pin的實際版本 |
| `Directory.Build.props` | 共用TargetFramework改net10.0，18個csproj原樣繼承 |
| `scripts/verify.ps1` | 預設選專案內SDK，支援-DotnetPath；記錄SDK資訊，分框架保存log，明確檢查exit code |
| `scripts/smoke-test.ps1` | 使用同一專案host，從props讀TFM，不再寫死net9路徑；子程序環境只指向所選runtime |

四模組、18專案、36個ProjectReference及核心C#契約／66項測試原始碼均未改。沒有新增NuGet、ORM、Web UI、業務端點或供應商。

CLI的DOTNET_ROOT、DOTNET_CLI_HOME、遙測停用、憑證自動生成停用等只作用於程序／子程序；verify執行後還原原值。沒有信任或新增開發HTTPS憑證。機器`C:\Program Files\dotnet\dotnet.exe --list-sdks`之後仍只有9.0.321，專案內host獨立顯示10.0.404。

來源：[Microsoft支援政策](https://dotnet.microsoft.com/en-us/platform/support/policy)、[非管理員SDK安裝方式](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-install-script)、[CLI環境變數](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-environment-variables)。本次採官方archive解壓與hash核對，未執行全域installer。

## 真正的.NET10結果

| 驗證 | 結果 |
|---|---|
| SDK／Runtime | 10.0.404／Microsoft.NETCore.App與ASP.NET Core10.0.15，BasePath位於本專案 |
| Restore／Release Build | 成功，18個net10.0專案，**0警告、0錯誤** |
| 核心契約console測試 | **66/66**通過，包括Scope／人工批准／到期拒絕／並發歷史保護等 |
| 架構console檢查 | **3/3**通過，含非法引用與套件反向案例 |
| Host Smoke | **3/3**通過：Development health200、reviews404、非Development環境名稱的本機啟動預期拒絕 |

第一次Smoke因新腳本的字串替換造成PowerShell解析錯誤，當次未算通過；修正後先做Parser檢查，再重跑Smoke得到3/3。Build與核心契約沒有為了升級而重寫或壓制警告。

這是指定18專案與既有66項契約的驗證，不是所有.NET10 API或後續業務功能的完整相容性保證。

## 歷史與重現

2026-11-30的net9／SDK9.0.321報告與既有審核ZIP保留原日期、SHA與結果。另將原始8個log／health檔複製至`artifacts/verification/net9-baseline-56ff7ca/`並記錄原始hash；沒有重跑舊結果冒充新結果。

本次net10原始輸出獨立位於`artifacts/verification/net10/`，包含sdk-info、restore、build、core-tests、architecture-tests、smoke及機器SDK後續清單。資料包分net9-history／net10目錄收去敏副本。

```powershell
./scripts/verify.ps1
./scripts/smoke-test.ps1
```

預設使用本地`artifacts/tools/dotnet10/dotnet.exe`；若另有核准的SDK，兩腳本都可傳`-DotnetPath`。Git與ZIP不包含SDK binaries。新電腦需先依provenance中的官方URL／版本／SHA核對準備專案SDK，不能只靠機器原有net9啟動這個net10 solution。
