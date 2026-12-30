# Production Plan vs Actual Variance Report Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build an end-to-end report in FSCM Portal (`Admin` and `Operator`) comparing published system production schedules against full factory actual production (`Packed`, `Dispatched`, `Received`) across 3 repositories (`FSCM-Traceability`, `FSCM-Backend`, `FSCM-Frontend`).

**Architecture:** `FSCM-Traceability` exposes a pre-aggregated internal integration endpoint `/api/integration/production-actuals` grouped by production date, line, SKU, and destination warehouse. `FSCM-Backend` resolves winning daily `Published` schedules (`range > month > year`, extracting V2 per-line daily breakdown or `"UNASSIGNED"`), merges factory actuals via `IFactoryGateway` with graceful `FactoryAvailable = false` degradation, and serves `GET /api/v1/reports/production-variance`. `FSCM-Frontend` adds `/reports?kind=production-variance` with fiscal-year/month/custom range presets, 4 reconciliation tabs, and 5-sheet `.xlsx` export.

**Tech Stack:** .NET 10, ASP.NET Core Minimal APIs & Controllers, EF Core / Npgsql (PostgreSQL), xUnit, React + TypeScript + Vite, TanStack Query, ExcelJS, Node `node:test`.

**Spec:** [2026-12-30-production-plan-vs-actual-report-design.md](../specs/2026-12-30-production-plan-vs-actual-report-design.md)

## Global Constraints

- Inclusive date range must allow up to 366 calendar days (`to.DayNumber - from.DayNumber < 366` in C# and `days <= 365` in JS, supporting leap years).
- Keep `ActualScheduledCartons` (`ProductionScheduleId != null && !IsSupplemental`) strictly separate from `ActualSupplementalCartons` (`ProductionScheduleId == null || IsSupplemental`).
- Scheduled production variance: `VarianceCartons = ActualScheduledCartons - ScheduledCartons`; warehouse variance (Tab 4): `WarehouseVarianceCartons = ReceivedScheduledCartons - ScheduledForWarehouseCartons`.
- Factory `lines` invariant: `PackedCartons + DispatchedCartons + ReceivedCartons == ScheduledCartons + SupplementalCartons`.
- Same-pallet late arrivals (`FactoryReceiptSupplement` where `OriginalPalletId == ReceivedPalletId`) count toward `receivedScheduled/Supplemental`; cross-pallet replacements (`OriginalPalletId != ReceivedPalletId`) never double-credit `OriginalPalletId`.
- `Summary` KPIs filter by `(fromDate, toDate, productId, productionLine, search)` ONLY — never by `warehouseId` or `status`.
- `warehouseId` filters Tab 4 (`ByWarehouse`) ONLY (`Packed` factory inventory has no warehouse).
- Never render `Actual = 0` when `FSCM-Traceability` is unavailable (`null` gateway, 404, 502, 503); return `FactoryAvailable = false` with `null` actuals/variance and a clear Vietnamese warning in `Notes`.
- RBAC permission `api:BusinessReports.ProductionVariance` maps to screen `"reports"` for `Admin` and `Operator` only, including an idempotent SQL migration for live databases.

## Review Focus

- Leap-year 366-day fiscal range (`2028-01-01..2028-12-31`) must pass validation in both `FSCM-Traceability` and `FSCM-Backend` + `FSCM-Frontend`.
- `ScheduledCartons == 0` with `ActualTotalCartons > 0` must yield `FulfillmentPercent = null` (no divide-by-zero) and `Status = "unscheduled"`.
- Cross-pallet replacement dispatch received at warehouse must be counted once on the replacement batch/pallet without double-crediting the original pallet.
- Older `Published` `"range"` or `"month"` plans overriding specific days of a `"year"` V2 plan must prevent double-counting scheduled cartons or V2 line loads on those days.
- Non-Admin/Operator roles (`WarehouseKeeper`, `SalesManager`, `Retailer`) must receive `403 Forbidden` even if they hold screen `"reports"`.

---

### Task 1: `FSCM-Traceability` — Integration Endpoint & Aggregation Query

**Files:**
- Modify: `FSCM-Traceability/Models/Contracts.cs`
- Modify: `FSCM-Traceability/Services/FactoryReportService.cs`
- Modify: `FSCM-Traceability/Program.cs`
- Test: `FSCM-Traceability/tests/ProductionActualsReportTests.cs` (and check existing `ProductionCoordinationTests.cs` helpers)

**Interfaces:**
- Produces HTTP endpoint `GET /api/integration/production-actuals?from=yyyy-MM-dd&to=yyyy-MM-dd` guarded by `X-Traceability-Key`:
  - `ProductionActualsReport(DateOnly FromDate, DateOnly ToDate, ProductionActualLineRow[] Lines, ProductionActualWarehouseRow[] Warehouses)`
  - `ProductionActualLineRow(DateOnly ProductionDate, string ProductionLine, string? ProductionLineName, Guid ProductId, string Sku, string ProductName, long BatchCount, long PalletCount, long ScheduledCartons, long SupplementalCartons, long PackedCartons, long DispatchedCartons, long ReceivedCartons)`
  - `ProductionActualWarehouseRow(DateOnly ProductionDate, string ProductionLine, Guid ProductId, string Sku, string ProductName, Guid DestinationWarehouseId, long DispatchedScheduledCartons, long DispatchedSupplementalCartons, long ReceivedScheduledCartons, long ReceivedSupplementalCartons)`

- [ ] **Step 1: Write failing tests in `FSCM-Traceability/tests/ProductionActualsReportTests.cs`**
  Cover: (a) 366-day leap range `2028-01-01..2028-12-31` succeeds and `367` days throws 400; (b) `lines` splits scheduled (`ProductionScheduleId != null && !IsSupplemental`), supplemental (`IsSupplemental == true`), and free-form unscheduled (`ProductionScheduleId == null`), with `packed + dispatched + received == scheduled + supplemental` across `Packed`, `Dispatched`, `Received`; (c) `warehouses` separates `productionLine` and 4 counters (`dispatchedScheduled/Supplemental`, `receivedScheduled/Supplemental`), counts physical accepted+damaged from `ReceiptInspectionJson`, includes same-pallet `FactoryReceiptSupplement` late arrivals, and does not double-credit cross-pallet supplements; (d) endpoint requires valid `X-Traceability-Key` (if hosted/unit-tested cleanly).
- [ ] **Step 2: Run tests to verify failure (`dotnet test FSCM.Traceability.slnx` when local PG available, else compile check)**
- [ ] **Step 3: Add contracts in `FSCM-Traceability/Models/Contracts.cs`, implement `FactoryReportService.ProductionActualsAsync(DateOnly from, DateOnly to, CancellationToken ct)`, and map `/api/integration/production-actuals` in `Program.cs`**
  Use grouped EF/SQL projections for `FactoryProductionBatch -> FactoryPallet -> FactoryCarton` + `FactoryProductionLine`, loading `FactoryReceiptSupplement` only for received pallets with `OriginalPalletId == ReceivedPalletId` to compute exact per-pallet scheduled/supplemental physical received counts.
- [ ] **Step 4: Run `dotnet build FSCM.Traceability.slnx --configuration Release` and tests**
- [ ] **Step 5: Commit in `FSCM-Traceability` (`feat/production-variance-report`)**

---

### Task 2: `FSCM-Backend` — Gateway, Contracts, and RBAC Migration

**Files:**
- Modify: `FSCM-Backend/src/FSCM.Application/Features/Reports/BusinessReportContracts.cs`
- Modify: `FSCM-Backend/src/FSCM.Persistence/WarehouseWork/FactoryHttpGateway.cs`
- Modify: `FSCM-Backend/src/FSCM.Domain/Authorization/ApiPermissionCatalog.cs`
- Modify: `FSCM-Backend/src/FSCM.Domain/Authorization/ScreenOperationDependencies.cs`
- Create: `FSCM-Backend/src/FSCM.Persistence/Migrations/20261230090000_MapProductionVarianceReport.cs`
- Modify: `FSCM-Backend/tests/FSCM.UnitTests/Roles/RoleServiceTests.cs` (add RBAC verification test for `BusinessReports.ProductionVariance`)

**Interfaces:**
- Produces in `FSCM.Application.Features.Reports`:
  - `ProductionVarianceReportQuery(DateOnly FromDate, DateOnly ToDate, Guid? ProductId = null, string? ProductionLine = null, Guid? WarehouseId = null, string? Status = null, string? Search = null)`
  - `ProductionVarianceStatus` constants (`"short"`, `"on_target"`, `"over"`, `"unscheduled"`, `"unavailable"`)
  - `FactoryProductionActualsReport`, `FactoryProductionActualLineRow`, `FactoryProductionActualWarehouseRow`
  - `ProductionVarianceSummary`, `ProductionVarianceSkuRow`, `ProductionVarianceDateRow`, `ProductionVarianceLineSummary`, `ProductionVarianceLineRow`, `ProductionVarianceWarehouseRow`, `ProductionVarianceLineOption`, `ProductionVarianceReportResult`
- Produces on `IFactoryGateway`: `Task<FactoryProductionActualsReport> ProductionActualsAsync(DateOnly from, DateOnly to, CancellationToken ct)` (default implementation returning `new(from, to, [], [])` or implemented in `FactoryHttpGateway`; in `ProductionPlanService` / report store distinguish `factory == null`).

- [ ] **Step 1: Add RBAC test in `FSCM.UnitTests/Roles/RoleServiceTests.cs` verifying only `Admin` and `Operator` hold `api:BusinessReports.ProductionVariance` on screen `"reports"`**
- [ ] **Step 2: Run unit test to verify failure**
- [ ] **Step 3: Add contracts in `BusinessReportContracts.cs`, `ProductionActualsAsync` on `IFactoryGateway` / `FactoryHttpGateway`, permission entry in `ApiPermissionCatalog.cs` + `ScreenOperationDependencies.cs`, and SQL migration `20261230090000_MapProductionVarianceReport.cs`**
- [ ] **Step 4: Run `dotnet test tests\FSCM.UnitTests\FSCM.UnitTests.csproj` and verify pass**
- [ ] **Step 5: Commit Task 2**

---

### Task 3: `FSCM-Backend` — Pure `ProductionVarianceReportBuilder`

**Files:**
- Create: `FSCM-Backend/src/FSCM.Application/Features/Reports/ProductionVarianceReportBuilder.cs`
- Create: `FSCM-Backend/tests/FSCM.UnitTests/Reports/ProductionVarianceReportBuilderTests.cs`

**Interfaces:**
- Consumes: Task 2 contracts + `ScheduledVarianceSlice(DateOnly Date, Guid ProductId, string Sku, string ProductName, Guid WarehouseId, string WarehouseCode, string WarehouseName, string ProductionLine, string? ProductionLineName, int Cartons)` + `WarehouseLookupRow(Guid Id, string Code, string Name)`.
- Produces:
  - `ProductionVarianceReportBuilder.Validate(ProductionVarianceReportQuery query)`
  - `ProductionVarianceReportBuilder.Build(ProductionVarianceReportQuery query, IReadOnlyCollection<ScheduledVarianceSlice> scheduled, FactoryProductionActualsReport? actuals, bool factoryAvailable, IReadOnlyDictionary<Guid, WarehouseLookupRow> warehouses, IReadOnlyList<string> notes)` returning `ProductionVarianceReportResult`

- [ ] **Step 1: Write unit tests in `ProductionVarianceReportBuilderTests.cs`**
  Cover: (a) 366-day leap validation passes, 367 rejects; (b) `Variance = ActualScheduled - Scheduled` ignores `ActualSupplemental` in variance & `% Đạt`; (c) `WarehouseVariance = ReceivedScheduled - ScheduledForWarehouse` counts `InTransit` (`Dispatched - Received`) as missing at warehouse; (d) `Scheduled == 0` -> `FulfillmentPercent = null` and `Status = "unscheduled"`; (e) `productionLine` filter narrows `Summary`, `BySku`, `ByDate`, `ByLine`, `ByWarehouse` equally and reconciles totals; (f) `warehouseId` filter affects `ByWarehouse` only, leaving `Summary` & Tabs 1–3 unchanged; (g) `status` filter filters table rows without altering `Summary`; (h) `factoryAvailable = false` yields `null` actuals/variance and `"unavailable"` status while keeping `ScheduledCartons`.
- [ ] **Step 2: Run unit test to verify failure**
- [ ] **Step 3: Implement `ProductionVarianceReportBuilder.cs`**
- [ ] **Step 4: Run `dotnet test tests\FSCM.UnitTests\FSCM.UnitTests.csproj` and verify all tests pass**
- [ ] **Step 5: Commit Task 3**

---

### Task 4: `FSCM-Backend` — Persistence Store, Controller & Postgres Integration Tests

**Files:**
- Create: `FSCM-Backend/src/FSCM.Persistence/Reports/ProductionVarianceReportStore.cs`
- Modify: `FSCM-Backend/src/FSCM.Persistence/DependencyInjection.cs`
- Modify: `FSCM-Backend/src/FSCM.API/Controllers/BusinessReportsController.cs`
- Create: `FSCM-Backend/tests/FSCM.IntegrationTests/Persistence/ProductionVarianceReportTests.cs`

**Interfaces:**
- Consumes: `AppDbContext`, `IFactoryGateway` (optional in constructor `IFactoryGateway? factory = null`), `ProductionVarianceReportBuilder`, `ProductionPlanService.Calendar` precedence (`range (2) > month (1) > year (0)`, `PublishedAt`, `Id`), `ProductionPlanLine.AnalysisJson`.
- Produces:
  - `ProductionVarianceReportStore.ReadAsync(ProductionVarianceReportQuery query, string actorRole, CancellationToken ct)`
  - Endpoint `GET /api/v1/reports/production-variance` on `BusinessReportsController`

- [ ] **Step 1: Write Postgres integration tests in `ProductionVarianceReportTests.cs`**
  Cover: (a) RBAC HTTP test (`Admin` & `Operator` -> `200`, `WarehouseKeeper` & `SalesManager` -> `403`, also verifies migration grants exist on migrated DB); (b) V2 annual `Published` plan overridden on specific dates by a `Published` `"range"` V1 plan -> exact daily precedence, V2 lines split by `Evidence.Schedule.Lines` + `"UNASSIGNED"` remainder; (c) fake `IFactoryGateway` returning `/api/integration/production-actuals` merges cleanly into all 4 tabs; (d) `IFactoryGateway` returning HTTP 404 or 503 degrades cleanly (`FactoryAvailable = false`, `200 OK` with warning note).
- [ ] **Step 2: Run unit/compile check (`dotnet build`) to confirm pre-implementation test setup**
- [ ] **Step 3: Implement `ProductionVarianceReportStore.cs`, register scoped service in `DependencyInjection.cs`, add `[HttpGet("production-variance")]` in `BusinessReportsController.cs`**
  Remember graceful handling in gateway call: if `factory is null`, or `PickingOperationException` with `Code is "not_found" or "service_unavailable" or "bad_gateway"`, capture warning note and pass `factoryAvailable: false` to builder!
- [ ] **Step 4: Run `dotnet build FSCM.slnx --no-restore` & `dotnet test tests\FSCM.UnitTests\FSCM.UnitTests.csproj`**
- [ ] **Step 5: Commit Task 4**

---

### Task 5: `FSCM-Frontend` — Route, Report View, Filters & Excel Export

**Files:**
- Modify: `FSCM-Frontend/src/features/reports/types.ts`
- Modify: `FSCM-Frontend/src/features/reports/reportLayout.ts`
- Modify: `FSCM-Frontend/src/app/routes.tsx`
- Modify: `FSCM-Frontend/src/features/reports/OperationsReportsPage.tsx`
- Create: `FSCM-Frontend/src/features/reports/ProductionVarianceReportView.tsx`
- Modify: `FSCM-Frontend/src/features/reports/reports.css` (only if extra badge/tab styling needed; reuse existing styles first)

**Interfaces:**
- Consumes: `GET /reports/production-variance` (`http.get`), `productionPlans.settings()` (fiscal years), `listWarehouseOptions` (`@/shared/api/directoryReads`), `downloadExcel` (`@/shared/lib/excel`).
- Produces: `'production-variance'` report view in `OperationsReportsPage` with:
  - Period preset selector (`fiscal` / `month` / `custom`, respecting 366-day max)
  - Global filters (`search`, `productionLine`, `status`) + Tab-4-only `warehouseId` filter
  - Warning banner + `—` empty cells when `factoryAvailable === false`
  - 4 tabs (`Theo SKU`, `Theo Ngày × SKU`, `Theo Dây chuyền`, `Tiến độ về Kho`)
  - 5-sheet Excel export (`doi-chieu-san-xuat-{from}_{to}.xlsx`)

- [ ] **Step 1: Add TypeScript interfaces to `types.ts`, register `'production-variance'` in `reportLayout.ts` (`REPORT_TITLES`, `REPORT_OPERATIONS`, `ALIAS_MAP`), `routes.tsx` (`menuLinks`), and `OperationsReportsPage.tsx`**
- [ ] **Step 2: Create `ProductionVarianceReportView.tsx` and export helper covering all 4 tabs, summary cards, preset selector, degraded banner, and `.xlsx` download**
- [ ] **Step 3: Run `npm run lint` and `npm run build` in `FSCM-Frontend` to verify TypeScript & ESLint cleanly pass**
- [ ] **Step 4: Commit UI changes** (after/with Task 6 tests)

---

### Task 6: `FSCM-Frontend` — Tests & Cross-Repo Verification

**Files:**
- Modify: `FSCM-Frontend/tests/operations-reports.test.cjs`
- Create: `FSCM-Frontend/tests/production-variance-report.test.cjs`

- [ ] **Step 1: Update `operations-reports.test.cjs` (`REPORT_TITLES` key list + include `ProductionVarianceReportView.tsx` in Excel export check)**
- [ ] **Step 2: Add `production-variance-report.test.cjs` testing permission gating (`Admin`/`Operator` allowed, `WarehouseKeeper`/`SalesManager` denied), static rendering of `ProductionVarianceReportView` in both available & `factoryAvailable: false` modes across tabs, `productionPlans.settings()` fiscal year preset helper, and Excel workbook generation with `ExcelJS`**
- [ ] **Step 3: Run `npm run lint && npm test && npm run build` in `FSCM-Frontend`, plus `dotnet build` / `dotnet test` in `FSCM-Backend` and `FSCM-Traceability`**
- [ ] **Step 4: Commit Task 5 & Task 6 in `FSCM-Frontend`**

---

## Self-Review

1. **Spec coverage:** Every requirement in Sections 1–4 of the spec maps directly to Tasks 1–6 (endpoint, RBAC migration, V1/V2/override calendar precedence, supplement & same-pallet reconciliation, Tab 4 warehouse receipt variance, `warehouseId` isolation, degraded mode, fiscal year preset UI, 4 tabs, 5-sheet `.xlsx` export).
2. **Step scan:** Every test assertion, endpoint route, DTO field, filter interaction, and verification command is explicitly named; no ambiguous "TBD" steps.
3. **Type consistency:** `productionLine` is present on both `lines` and `warehouses` in `FSCM-Traceability` and consumed consistently by `FactoryHttpGateway` and `ProductionVarianceReportBuilder`; `ProductionVariance` action name matches `ApiPermissionCatalog`, migration SQL, `reportLayout.ts`, and tests.
4. **Review Focus:** All 5 failure modes (`366` days leap year, division by zero on `Scheduled == 0`, cross-pallet vs same-pallet supplements, `range/month` overriding V2 `year`, non-Admin/Operator 403) have explicit automated tests in Tasks 1–4 & 6.
