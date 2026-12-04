# Solution 與專案結構實際清單

受審 Commit: `d37ad81eed217efd6a4080b70aecb335ac3689ad`。日期：2026-11-30。

18 projects (16 product + 2 test), 36 direct ProjectReference edges, 0 cycles (independent DFS).

| # | Actual project path | Direct dependencies |
|---|---|---|
| 1 | `src/Adapters/Abstractions/AI.SQG.Adapters.Abstractions.csproj` | `AI.SQG.SharedKernel` |
| 2 | `src/Adapters/Disabled/AI.SQG.Adapters.Disabled.csproj` | `AI.SQG.Adapters.Abstractions` |
| 3 | `src/AI.SQG.Host/AI.SQG.Host.csproj` | `AI.SQG.Catalog.Application`, `AI.SQG.Design.Application`, `AI.SQG.Reviews.Application`, `AI.SQG.Governance.Application`, `AI.SQG.Adapters.Disabled` |
| 4 | `src/Modules/Catalog/Application/AI.SQG.Catalog.Application.csproj` | `AI.SQG.Catalog.Domain`, `AI.SQG.Catalog.Contracts` |
| 5 | `src/Modules/Catalog/Contracts/AI.SQG.Catalog.Contracts.csproj` | `AI.SQG.SharedKernel` |
| 6 | `src/Modules/Catalog/Domain/AI.SQG.Catalog.Domain.csproj` | `AI.SQG.SharedKernel` |
| 7 | `src/Modules/Design/Application/AI.SQG.Design.Application.csproj` | `AI.SQG.Design.Domain`, `AI.SQG.Design.Contracts`, `AI.SQG.Catalog.Contracts`, `AI.SQG.Adapters.Abstractions` |
| 8 | `src/Modules/Design/Contracts/AI.SQG.Design.Contracts.csproj` | `AI.SQG.SharedKernel` |
| 9 | `src/Modules/Design/Domain/AI.SQG.Design.Domain.csproj` | `AI.SQG.SharedKernel` |
| 10 | `src/Modules/Governance/Application/AI.SQG.Governance.Application.csproj` | `AI.SQG.Governance.Domain`, `AI.SQG.Governance.Contracts`, `AI.SQG.Reviews.Contracts` |
| 11 | `src/Modules/Governance/Contracts/AI.SQG.Governance.Contracts.csproj` | `AI.SQG.SharedKernel` |
| 12 | `src/Modules/Governance/Domain/AI.SQG.Governance.Domain.csproj` | `AI.SQG.SharedKernel` |
| 13 | `src/Modules/Reviews/Application/AI.SQG.Reviews.Application.csproj` | `AI.SQG.Reviews.Domain`, `AI.SQG.Reviews.Contracts`, `AI.SQG.Catalog.Contracts`, `AI.SQG.Design.Contracts`, `AI.SQG.Governance.Contracts`, `AI.SQG.Adapters.Abstractions` |
| 14 | `src/Modules/Reviews/Contracts/AI.SQG.Reviews.Contracts.csproj` | `AI.SQG.SharedKernel` |
| 15 | `src/Modules/Reviews/Domain/AI.SQG.Reviews.Domain.csproj` | `AI.SQG.SharedKernel` |
| 16 | `src/SharedKernel/AI.SQG.SharedKernel.csproj` | (none) |
| 17 | `tests/AI.SQG.Architecture.Tests/AI.SQG.Architecture.Tests.csproj` | (none) |
| 18 | `tests/AI.SQG.Core.Tests/AI.SQG.Core.Tests.csproj` | `AI.SQG.Catalog.Domain`, `AI.SQG.Catalog.Contracts`, `AI.SQG.Design.Domain`, `AI.SQG.Reviews.Domain`, `AI.SQG.Governance.Domain`, `AI.SQG.Adapters.Disabled` |

## Dependency graph (editable Mermaid)

```mermaid
flowchart TB
    P1["AI.SQG.Adapters.Abstractions"]
    P2["AI.SQG.Adapters.Disabled"]
    P3["AI.SQG.Host"]
    P4["AI.SQG.Catalog.Application"]
    P5["AI.SQG.Catalog.Contracts"]
    P6["AI.SQG.Catalog.Domain"]
    P7["AI.SQG.Design.Application"]
    P8["AI.SQG.Design.Contracts"]
    P9["AI.SQG.Design.Domain"]
    P10["AI.SQG.Governance.Application"]
    P11["AI.SQG.Governance.Contracts"]
    P12["AI.SQG.Governance.Domain"]
    P13["AI.SQG.Reviews.Application"]
    P14["AI.SQG.Reviews.Contracts"]
    P15["AI.SQG.Reviews.Domain"]
    P16["AI.SQG.SharedKernel"]
    P17["AI.SQG.Architecture.Tests"]
    P18["AI.SQG.Core.Tests"]
    P1 --> P16
    P2 --> P1
    P3 --> P4
    P3 --> P7
    P3 --> P13
    P3 --> P10
    P3 --> P2
    P4 --> P6
    P4 --> P5
    P5 --> P16
    P6 --> P16
    P7 --> P9
    P7 --> P8
    P7 --> P5
    P7 --> P1
    P8 --> P16
    P9 --> P16
    P10 --> P12
    P10 --> P11
    P10 --> P14
    P11 --> P16
    P12 --> P16
    P13 --> P15
    P13 --> P14
    P13 --> P5
    P13 --> P8
    P13 --> P11
    P13 --> P1
    P14 --> P16
    P15 --> P16
    P18 --> P6
    P18 --> P5
    P18 --> P9
    P18 --> P15
    P18 --> P12
    P18 --> P2
```

Product entry: `src/AI.SQG.Host/Program.cs`. Core models: `src/Modules/*/Domain/Models.cs`.
Public contracts: `src/Modules/*/Contracts/*.cs`, `src/Adapters/Abstractions/Ports.cs`, `src/SharedKernel/Primitives.cs`.

All projects inherit net9.0 from `Directory.Build.props`; none declares a third-party PackageReference.
This checks direct static project edges, not future runtime workflows or imported MSBuild behavior.
