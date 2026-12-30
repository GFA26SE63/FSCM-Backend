# Thiết kế Báo cáo đối chiếu Kế hoạch lập lịch & Thực tế sản xuất

- **Ngày thiết kế:** 2026-12-30
- **Phạm vi repository:** `FSCM-Traceability` (nhà máy), `FSCM-Backend` (API & lập lịch/báo cáo), `FSCM-Frontend` (Cổng quản trị FSCM)
- **Hướng kiến trúc đã chọn:** **Hướng A + Lựa chọn 1** — Xem báo cáo trong cổng FSCM (`Báo cáo nghiệp vụ & tài chính`), lấy đủ 100% sản lượng thực tế từ `FSCM-Traceability` qua endpoint tích hợp mới, tách rõ **sản xuất theo lịch** và **bổ sung/ngoài lịch**, tính chênh lệch theo phần **theo lịch**.

---

## 1. Mục tiêu & Bài toán

### 1.1 Ý định
Cung cấp cho `Admin` và `Operator` một màn báo cáo chính thức trong FSCM để đối chiếu trực tiếp giữa **số lượng hệ thống đã lập lịch công bố** và **số lượng thực tế nhà máy đã sản xuất**, qua đó phát hiện sớm mức thiếu/vượt sản lượng theo **SKU**, **Ngày × SKU**, **Dây chuyền sản xuất**, và **tiến độ xuất/nhập về Kho**.

### 1.2 Mục tiêu (Goals)
- Lấy **đầy đủ 100% sản lượng thực tế đã sản xuất** bên nhà máy theo `ProductionDate`, bao gồm cả lô vừa đóng gói còn giữ tại nhà máy (`Packed`), hàng đang vận chuyển (`Dispatched`), và hàng kho đã xác nhận nhận (`Received`).
- Đảm bảo con số đối chiếu trung thực bằng cách **tách rõ**:
  - `ActualScheduledCartons`: số thùng sản xuất thuộc lịch (`ProductionScheduleId != null && !IsSupplemental`)
  - `ActualSupplementalCartons`: số thùng sản xuất bổ sung hoặc ngoài lịch (`ProductionScheduleId == null || IsSupplemental`)
  - `ActualTotalCartons = ActualScheduledCartons + ActualSupplementalCartons`
  - `VarianceCartons = ActualScheduledCartons - ScheduledCartons` (không dùng sản lượng bù đơn cũ/ngoài lịch để che lấp phần thiếu hụt kế hoạch kỳ mới)
- Giữ tổng số liệu nhất quán giữa các góc nhìn (tab) của cùng một kỳ báo cáo.
- Hỗ trợ chọn nhanh **Năm tài chính** (đọc từ cấu hình năm tài chính hiện có), **Tháng**, hoặc **Khoảng ngày** (tối đa 366 ngày dương lịch, bao trọn năm nhuận), lọc theo SKU, Dây chuyền, Kho, Trạng thái chênh lệch, và xuất workbook Excel `.xlsx` nhiều sheet.

### 1.3 Ngoài phạm vi (Non-goals)
- Không cho chỉnh sửa kế hoạch sản xuất hay ghi nhận sản xuất lô trực tiếp trên màn báo cáo.
- Không thay đổi thuật toán dự báo/xếp lịch (`DemandForecastV2`, `ProductionScheduler`, `ProductionSupply`) hoặc thay thế màn `/reports` hiện có của `FSCM-Traceability`.
- Không hiển thị chi tiết đến từng serial sản phẩm (`UID`) hoặc từng mã thùng (`CID`) trên báo cáo tổng hợp.

### 1.4 Điều phải tránh (Anti-goals)
- Không hiển thị `Actual = 0` (sai lệch giả `-100%`) khi `FSCM-Traceability` mất kết nối hoặc chưa cập nhật API; phải đánh dấu rõ trạng thái chưa có dữ liệu nhà máy (`FactoryAvailable = false`) và giữ trống (`—`) phần số liệu thực tế/chênh lệch.
- Không gán nhầm hàng `Packed` (chưa lập phiếu xuất xưởng PXN) vào bất kỳ kho nhận nào.
- Không để database DEV/Staging đang chạy bị lỗi `403 Forbidden` do thiếu dòng `SYS_ROLE_PERMISSION` / `SYS_SCREEN_API_MAPPING`.

---

## 2. Các phương án đã cân nhắc & Quyết định

| Phương án | Cách làm | Trade-off | Kết quả |
|---|---|---|---|
| **Hướng A** *(Đã chọn)* | Thêm API tích hợp pre-aggregated `/api/integration/production-actuals` bên `FSCM-Traceability`; `FSCM-Backend` hợp nhất với lịch `Published` và hiển thị ở `FSCM-Frontend` (`/reports?kind=production-variance`) | Đủ 100% sản lượng (`Packed` + `Dispatched` + `Received`), không cần mở DB cross-database, nhưng cần deploy cả 3 repo | **Đã chọn** |
| Hướng B | Chỉ tổng hợp từ DB `FSCM-Backend` (`Dispatched` + `Received`) | Không cần sửa `FSCM-Traceability`, nhưng bỏ sót hoàn toàn các lô đã sản xuất xong (`Packed`) còn tại nhà máy | Loại |
| Hướng C | Đặt báo cáo đối chiếu trong `FSCM-Traceability` (`/reports`) | Dùng sẵn DB nhà máy nhưng không thuộc cổng vận hành/báo cáo hợp nhất của FSCM cho Operator | Loại |

**Quy tắc tính chênh lệch đã chọn (Lựa chọn 1):** Hiển thị đầy đủ cả 3 cột thực tế (`Theo lịch`, `Bổ sung / ngoài lịch`, `Tổng thực tế`), nhưng `Chênh lệch` và `% Đạt` mặc định đối chiếu `Thực tế theo lịch` với `Lập lịch`.

---

## 3. Thiết kế chi tiết theo từng thành phần

### 3.1 `FSCM-Traceability` — Endpoint tích hợp sản lượng thực tế

Bổ sung endpoint nội bộ dùng chung middleware khóa `X-Traceability-Key` (`/api/integration/*`):

- **Route:** `GET /api/integration/production-actuals?from=yyyy-MM-dd&to=yyyy-MM-dd`
- **Validation:**
  - `from != default`, `to != default`, `from <= to`, và `to.DayNumber - from.DayNumber < 366` (cho phép đủ 366 ngày trong năm nhuận như 2028; ngược lại trả `400 Bad Request`).
- **Nguồn dữ liệu & Quy tắc tổng hợp (SQL aggregation theo `ProductionDate` thuộc `[from..to]`):**
  - Mọi lô (`FactoryProductionBatch`) có `ProductionDate` nằm trong `[from, to]`, join `FactoryPallet` và `FactoryCarton`, cùng bảng `FactoryProductionLine` (lấy `Name` của line nếu có).
  - Xác định từng carton thuộc **theo lịch** hay **bổ sung/ngoài lịch**:
    - `isScheduled = batch.ProductionScheduleId != null && !carton.IsSupplemental`
    - Ngược lại (`batch.ProductionScheduleId == null || carton.IsSupplemental`) là bổ sung/ngoài lịch.
  - Phản hồi JSON gọn nhẹ đã gom nhóm ở mức ngày (tránh trả danh sách pallet/carton thô gây nặng payload):

```json
{
  "fromDate": "2027-01-01",
  "toDate": "2027-01-31",
  "lines": [
    {
      "productionDate": "2027-01-05",
      "productionLine": "A",
      "productionLineName": "Dây chuyền A",
      "productId": "guid",
      "sku": "SKU001",
      "productName": "Sữa...",
      "batchCount": 2,
      "palletCount": 4,
      "scheduledCartons": 120,
      "supplementalCartons": 10,
      "packedCartons": 30,
      "dispatchedCartons": 40,
      "receivedCartons": 60
    }
  ],
  "warehouses": [
    {
      "productionDate": "2027-01-05",
      "productionLine": "A",
      "productId": "guid",
      "sku": "SKU001",
      "productName": "Sữa...",
      "destinationWarehouseId": "guid",
      "dispatchedScheduledCartons": 90,
      "dispatchedSupplementalCartons": 10,
      "receivedScheduledCartons": 55,
      "receivedSupplementalCartons": 5
    }
  ]
}
```

- **Quy ước số đếm trên `FactoryPallet` & `FactoryReceiptSupplement` *(Engineering call)*:**
  - Trên `lines`:
    - `packedCartons` = tổng carton trên pallet có `Status == "Packed"`.
    - `dispatchedCartons` = tổng carton trên pallet có `Status == "Dispatched"` (đang đi đường / chờ kho nhận).
    - `receivedCartons` = tổng carton gốc thuộc các pallet có `Status == "Received"` (giữ bất biến `packedCartons + dispatchedCartons + receivedCartons == scheduledCartons + supplementalCartons`).
  - Trên `warehouses` (chỉ gom các pallet có `DestinationWarehouseId != null` và `Status is "Dispatched" or "Received"`):
    - `dispatchedScheduledCartons` / `dispatchedSupplementalCartons`: đếm toàn bộ `FactoryCarton` trên các pallet `Status is "Dispatched" or "Received"`, phân tách theo `batch.ProductionScheduleId != null && !carton.IsSupplemental`.
    - `receivedScheduledCartons` / `receivedSupplementalCartons`: chỉ xét các pallet có `Status == "Received"`. Tập mã carton thực nhận tại kho của pallet `p` gồm:
      1. Các mã carton trong `ReceiptInspectionJson` có `Disposition != "Missing"` (nếu `ReceiptInspectionJson == null` thì lấy toàn bộ carton của pallet `p`); **hợp với**
      2. Các mã `ReceivedCartonCodes` trong bảng `FactoryReceiptSupplement` có `OriginalPalletId == p.Id && ReceivedPalletId == p.Id` *(bù thiếu nhận muộn trên chính pallet gốc — vì hệ thống giữ nguyên trạng thái `"Missing"` trong `ReceiptInspectionJson` gốc của pallet này)*.
      - Mỗi carton thực nhận được phân loại `scheduled` nếu `batch.ProductionScheduleId != null && !carton.IsSupplemental`, ngược lại tính vào `supplemental`.
      - **Không** cộng ngược các phiếu nhận bù khác pallet (`OriginalPalletId != ReceivedPalletId`) về pallet gốc vì pallet xuất bù (`ReceivedPalletId`) đã có dòng thống kê riêng theo lô/ngày sản xuất của nó — tránh đếm trùng sản lượng.

---

### 3.2 `FSCM-Backend` — Gateway, Tổng hợp báo cáo & Phân quyền

#### 3.2.1 Gateway tích hợp (`IFactoryGateway` / `FactoryHttpGateway`)
- Bổ sung `Task<FactoryProductionActualsReport> ProductionActualsAsync(DateOnly from, DateOnly to, CancellationToken ct)` gọi `GET api/integration/production-actuals?from=yyyy-MM-dd&to=yyyy-MM-dd`.
- Contracts mới trong `FSCM.Application.Features.Reports` (và/hoặc `WarehouseWork`): `FactoryProductionActualsReport`, `FactoryProductionActualLineRow`, `FactoryProductionActualWarehouseRow` (khớp đúng schema trên gồm `productionLine` và 4 trường tách `dispatched`/`received` ở `warehouses`).

#### 3.2.2 Endpoint báo cáo & Hợp đồng dữ liệu (`BusinessReportsController`)
- **Route:** `GET /api/v1/reports/production-variance`
- **Query params (`ProductionVarianceReportQuery`):**
  - `fromDate` (`DateOnly`, bắt buộc)
  - `toDate` (`DateOnly`, bắt buộc; validate `fromDate != default`, `toDate >= fromDate`, `toDate.DayNumber - fromDate.DayNumber < 366`)
  - `productId` (`Guid?`, tùy chọn)
  - `productionLine` (`string?`, tùy chọn — uppercase `A..Z` hoặc `"UNASSIGNED"`)
  - `warehouseId` (`Guid?`, tùy chọn — **chỉ lọc riêng cho bảng Tab 4 `ByWarehouse`** *(Engineering call)*; không lọc lên `Summary` và Tabs 1–3 để tránh loại bỏ oan sản lượng `Packed` còn tại nhà máy chưa gán kho)
  - `status` (`string?`: `"" | "short" | "on_target" | "over" | "unscheduled"`)
  - `search` (`string?`: tìm gần đúng theo SKU / tên sản phẩm / tên hoặc mã kho)
- **Phân quyền (RBAC):**
  - Thêm `new("BusinessReports", "ProductionVariance", "Admin", "Operator")` trong `ApiPermissionCatalog.All`.
  - `ScreenOperationDependencies.Rest("BusinessReports", ...)` đã trả `["reports"]`; `InitialMappings()` giữ nguyên điều kiện chỉ cấp cho `Admin` và `Operator` tương tự `api:BusinessReports.PickingLotDifferences`.
  - Thêm EF Migration idempotent mới (theo mẫu `20261203100000_MapPickingLotPriceOperations`) chèn mapping `('Admin','Operator') × ('api:BusinessReports.ProductionVariance','reports')` vào `SYS_SCREEN_API_MAPPING` và cấp `api:BusinessReports.ProductionVariance` trong `SYS_ROLE_PERMISSION` cho mọi role `Admin` / `Operator` hiện có đang có `api:ProductionPlans.List` (hoặc `api:BusinessReports.Financial`).

#### 3.2.3 Cách tính **Số lượng lập lịch** từ `ProductionPlan` / `ProductionPlanLine`
- Dùng đúng quy tắc chồng lịch hiệu lực của `ProductionPlanService.Calendar`:
  1. Truy vấn các `ProductionPlan` có `Status == "Published"` giao với `[fromDate, toDate]`.
  2. Xếp ưu tiên theo `Period switch { "range" => 2, "month" => 1, _ => 0 }`, rồi `PublishedAt`, rồi `Id`.
  3. Với từng ngày `date` trong `[fromDate..toDate]`, xác định `winningPlanId = calendar[date]`.
- Đọc toàn bộ `ProductionPlanLine` thuộc các `winningPlanId` có `Month` nằm trong tháng của `[fromDate..toDate]`.
- Với mỗi `line` và mỗi ngày `date` mà `calendar[date] == line.PlanId`:
  - `qty = line.DailyCartons[date.Day - 1]`. Nếu `qty == 0` thì bỏ qua (trừ khi dòng thực tế có phát sinh để hiện `Ngoài lịch`).
  - Phân tách theo dây chuyền nếu kế hoạch là `V2` (`AnalysisJson != null`):
    - Deserialize `AnalysisJson -> Schedule.Lines` (`ProductionLineLoad[]` với `Code` và `DailyCartons[]`).
    - Mỗi line `l` đóng góp `l.DailyCartons[date.Day - 1]`.
    - Phần dư `unassigned = qty - sum(l.DailyCartons[date.Day - 1])`: nếu `> 0`, đưa vào mã dây chuyền `"UNASSIGNED"` (`"Chưa xếp line"`).
  - Nếu kế hoạch là `V1` (`AnalysisJson == null`), toàn bộ `qty` đưa vào `"UNASSIGNED"` (`"Chưa phân line (V1)"`).
- Chuẩn hóa thành tập `ScheduledSlice(Date, ProductId, Sku, ProductName, WarehouseId, WarehouseCode, WarehouseName, ProductionLine, Cartons)` — tổng `Cartons` theo mọi chiều luôn khớp 100% với lịch xuất nhà máy (`ActiveSchedule`).

#### 3.2.4 Hợp nhất Lập lịch vs Thực tế & Các góc nhìn trả về
Builder thuần (unit-testable trong `FSCM.Application.Features.Reports`) nhận `(query, scheduledSlices, actualReport, factoryAvailable, factoryUnavailableReason, productCatalog, warehouseCatalog, activeFiscalYears)` và tính:

1. **Summary KPIs (`ProductionVarianceSummary`):**
   - Lọc theo `(fromDate, toDate, productId, productionLine, search)`; **không** lọc theo `warehouseId` hoặc `status` *(Engineering call)* — giữ các thẻ tổng quan ổn định khi người dùng lọc xem riêng các dòng `Thiếu` / `Vượt`.
   - `ScheduledCartons` (long)
   - `ActualScheduledCartons` (long?, `null` nếu `!FactoryAvailable`)
   - `ActualSupplementalCartons` (long?, `null` nếu `!FactoryAvailable`)
   - `ActualTotalCartons` (long?, `null` nếu `!FactoryAvailable`)
   - `VarianceCartons` (`long? = ActualScheduledCartons - ScheduledCartons`)
   - `FulfillmentPercent` (`decimal? = ScheduledCartons == 0 ? null : decimal.Round(ActualScheduledCartons * 100m / ScheduledCartons, 2)`)
   - `DispatchedFromFactoryCartons` (long?, tổng `Dispatched + Received` lọc đúng theo `productionLine` khi có filter line)
   - `ReceivedAtWarehouseCartons` (long?, tổng thực nhận vật lý tại kho lọc đúng theo `productionLine` khi có filter line — khớp 100% với Tab 4 khi không lọc `warehouseId`)
   - `PackedAtFactoryCartons` (long?, hàng sản xuất xong còn đang nằm nhà máy chưa xuất)
   - `ShortSkuCount`, `OnTargetSkuCount`, `OverSkuCount`, `UnscheduledSkuCount` (`int?`)

2. **Bảng 1 — Theo SKU (`BySku`):**
   - Join full-outer theo `ProductId` giữa nguồn lập lịch và nguồn thực tế (áp dụng filter `productId`, `productionLine`, `search`, `status`).
   - Lưu ý khi người dùng lọc theo **`productionLine`**: cả phần `ScheduledCartons`, `Actual*Cartons` lẫn `DispatchedCartons`/`ReceivedCartons` đều lọc đúng line đó để so sánh 1-1 và khớp hoàn toàn với `Summary` / Tab 4 *(Engineering call)*.
   - Các trường mỗi dòng: `ProductId, Sku, ProductName, ScheduledCartons, ActualScheduledCartons, ActualSupplementalCartons, ActualTotalCartons, VarianceCartons, FulfillmentPercent, DispatchedCartons, ReceivedCartons, PackedCartons, Status`.

3. **Bảng 2 — Theo Ngày × SKU (`ByDate`):**
   - Join full-outer theo `(Date, ProductId)` (cùng bộ filter `productId`, `productionLine`, `search`, `status`) — giúp thấy rõ ngày nào nhà máy chạy thiếu/bù sớm/trễ so với lịch từng ngày.

4. **Bảng 3 — Theo Dây chuyền (`ByLine`):**
   - Join full-outer theo `(ProductionLine, ProductId)` (cùng bộ filter) + trả danh sách tổng hợp nhanh theo `ProductionLine` (hoặc frontend aggregate summary card theo từng Line `A..Z` và `UNASSIGNED`).
   - Cho phép nhìn rõ hiệu suất đạt kế hoạch của từng dây chuyền (từ kế hoạch V2) vs thực tế chạy trên dây chuyền đó; các dòng V1 hoặc chưa gán line hiển thị rõ nhãn `"Chưa xếp line / V1"`.

5. **Bảng 4 — Theo Kho nhận (`ByWarehouse`):**
   - Join full-outer theo `(WarehouseId, ProductId)` (áp dụng `productId`, `productionLine`, `warehouseId`, `search`, `status`):
     - `ScheduledForWarehouseCartons`: số lượng hệ thống lập lịch phân bổ cho kho đó.
     - `DispatchedScheduledCartons` / `DispatchedSupplementalCartons` / `DispatchedTotalCartons`: số thùng đã xuất xưởng PXN tới kho đó (`Dispatched + Received`, theo lô có `ProductionDate` trong `[fromDate..toDate]`).
     - `ReceivedScheduledCartons` / `ReceivedSupplementalCartons` / `ReceivedTotalCartons`: số thùng **kho đã thực nhận** (tính từ `ReceiptInspectionJson` + nhận muộn cùng pallet gốc `FactoryReceiptSupplement`).
     - `InTransitCartons`: `DispatchedTotalCartons - ReceivedTotalCartons` (hàng đang trên đường hoặc thất lạc chờ xử lý).
     - `WarehouseVarianceCartons` *(Quyết định của user)*: **`ReceivedScheduledCartons - ScheduledForWarehouseCartons`** — phản ánh đúng việc kho đã **thực nhận đủ hàng theo lịch** hay chưa (hàng đang đi đường hoặc thiếu khi kiểm đếm vẫn tính là thiếu ở kho).
     - `WarehouseFulfillmentPercent`: `ScheduledForWarehouseCartons == 0 ? null : decimal.Round(ReceivedScheduledCartons * 100m / ScheduledForWarehouseCartons, 2)`.
     - `Status`: phân loại theo `WarehouseVarianceCartons` và `(ScheduledForWarehouseCartons, ReceivedTotalCartons)` giống công thức chung.
   - Ghi chú ở `Notes` / đầu Tab 4 rằng số lượng `Packed` còn ở nhà máy chưa gán kho nhận nên không cộng vào tổng kho.

6. **Phân loại trạng thái (`VarianceStatus`):**
   - Nếu `!FactoryAvailable`: trả `"unavailable"` cho mọi dòng (UI hiện `Chưa đối chiếu`).
   - Nếu `ScheduledCartons == 0 && ActualTotalCartons > 0` (với Tab 4 là `ReceivedTotalCartons > 0 || DispatchedTotalCartons > 0`): `"unscheduled"` (*Ngoài lịch*).
   - Nếu `VarianceCartons < 0`: `"short"` (*Thiếu so với lịch*).
   - Nếu `VarianceCartons == 0`: `"on_target"` (*Đạt lịch*).
   - Nếu `VarianceCartons > 0`: `"over"` (*Vượt lịch*).

7. **Xử lý khi `FSCM-Traceability` không sẵn sàng / chưa nâng cấp:**
   - Nếu `factory is null`, mất kết nối (`service_unavailable`), phản hồi lỗi (`bad_gateway`), hoặc endpoint trả `not_found` (`404`): **không làm sập API**; trả `FactoryAvailable = false`, mọi số liệu thực tế/chênh lệch là `null`, và gắn thông báo rõ ràng vào `Notes` (`"Không lấy được dữ liệu thực tế từ dịch vụ nhà máy (Traceability). Đang chỉ hiển thị sản lượng lập lịch của hệ thống."`).

8. **Metadata hỗ trợ filter trên cùng response (hoặc tái sử dụng API sẵn có):**
   - Trả kèm `AvailableLines` (mã + tên line xuất hiện trong dữ liệu thực tế hoặc lịch), `PlanCoverageNotes` (vd: tỷ lệ phần lịch V2 vs V1 hoặc ngày không có kế hoạch `Published` nào), và `Notes`.

---

### 3.3 `FSCM-Frontend` — Giao diện & Xuất Excel

1. **Điều hướng & Phân quyền:**
   - Mở rộng `ReportKind` thêm `'production-variance'`.
   - Thêm mục menu con mới trong `APP_ROUTES` (`reports`): `{ key: 'report-production-variance', label: 'Đối chiếu kế hoạch sản xuất', to: '/reports?kind=production-variance', kind: 'production-variance' }`.
   - Cập nhật `REPORT_TITLES` và `REPORT_OPERATIONS` (`'api:BusinessReports.ProductionVariance'`) trong `src/features/reports/reportLayout.ts`.
   - Trong `OperationsReportsPage.tsx`, thêm `case 'production-variance': return <ProductionVarianceReportView key="production-variance" />;`.

2. **Bộ lọc & Kỳ báo cáo (`ProductionVarianceReportView.tsx`):**
   - Bộ chọn **Kỳ nhanh**: `Theo năm tài chính` (đọc từ `productionPlans.settings()`, chỉ cần chọn năm bất kỳ có cấu hình `fiscalYears` -> tự điền `fromDate`..`toDate`), `Theo tháng` (chọn `YYYY-MM` -> điền đầu tháng..cuối tháng), hoặc `Khoảng ngày tùy chỉnh` (tối đa 366 ngày, mặc định tháng hiện tại theo giờ Việt Nam).
   - Bộ lọc chung: Ô tìm kiếm SKU / tên SP, dropdown **Dây chuyền**, dropdown **Trạng thái chênh lệch** (`Tất cả`, `Thiếu`, `Đạt`, `Vượt`, `Ngoài lịch`).
   - Bộ lọc **Kho nhận** *(Engineering call)*: đặt trực tiếp bên trong **Tab 4 (Tiến độ về Kho)** để người dùng không nhầm lẫn rằng lọc kho ảnh hưởng tới sản lượng sản xuất chung của nhà máy (`Summary` và Tabs 1–3).

3. **Bố cục hiển thị trực quan:**
   - Cảnh báo `Callout` (`tone="warn"`) nổi bật ở trên cùng nếu `!report.factoryAvailable`.
   - Hàng **Stat Cards tổng quan**:
     - `Sản lượng lập lịch` (thùng)
     - `Thực tế theo lịch` (thùng + `% Đạt`)
     - `Chênh lệch so với lịch` (`+` xanh dương/xanh lá, `−` đỏ)
     - `Bổ sung / ngoài lịch` (thùng) & `Tổng thực tế SX` (thùng)
     - `Tiến độ giao nhận` (`Đã xuất` / `Kho thực nhận` / `Còn tại nhà máy (Packed)`)
   - **4 Tab chính:**
     1. **Theo SKU** (mặc định)
     2. **Theo Ngày × SKU**
     3. **Theo Dây chuyền** (hiển thị bảng tổng hợp theo từng Line trước, rồi bảng chi tiết Line × SKU bên dưới)
     4. **Tiến độ về Kho** (có `Callout tone="info"` giải thích hàng `Packed` còn ở nhà máy chưa gán kho nhận, và chênh lệch kho tính theo `Kho thực nhận theo lịch − Lập lịch cho kho`)
   - Mỗi bảng có phân trang client hoặc sort theo độ lệch lớn nhất / ngày mới nhất / mã SKU để dễ đọc khi kỳ dài cả năm.

4. **Xuất Excel (`.xlsx`):**
   - Dùng helper `buildWorkbook` / `downloadExcel` sẵn có trong `@/shared/lib/excel`.
   - Xuất tối đa 5 sheet trong 1 file `doi-chieu-san-xuat-{from}_{to}.xlsx`: `Tổng hợp`, `Theo SKU`, `Theo Ngày`, `Theo Dây chuyền`, `Theo Kho nhận`. Nếu `!factoryAvailable`, vẫn cho phép xuất phần số lập lịch kèm dòng ghi chú trạng thái không lấy được dữ liệu nhà máy.

---

## 4. Phần kỹ thuật để lại cho bước lập plan & triển khai (Builder Notes)

- Thiết kế DTO tên trường C# (`camelCase` khi serialize JSON qua `System.Text.Json`), đảm bảo khớp chặt giữa `FSCM-Traceability` và `FactoryHttpGateway` (`FSCM-Backend`).
- Cách tối ưu query EF Core trên PostgreSQL cho `FSCM-Traceability` (tránh N+1 khi đếm `FactoryCarton` và lọc `FactoryReceiptSupplement` chỉ theo `OriginalPalletId == ReceivedPalletId`).
- Lưu ý cấu trúc phân trang/sorting trong UI `SimpleTable` của `FSCM-Frontend` và tái sử dụng CSS/tokens từ `reports.css`.
- Kiểm thử:
  - **`FSCM-Traceability`**: Integration/service test kiểm tra đủ các case: trong lịch vs ngoài lịch (`ProductionScheduleId == null`), thùng `IsSupplemental == true`, đủ 3 trạng thái pallet (`Packed`, `Dispatched`, `Received`), kiểm đếm `Missing` trên `ReceiptInspectionJson` + nhận muộn cùng pallet `FactoryReceiptSupplement` + không đếm trùng bù khác pallet, tách `productionLine` trên `warehouses`, giới hạn 366 ngày năm nhuận và xác thực `X-Traceability-Key`.
  - **`FSCM-Backend`**:
    - Unit test `ProductionVarianceReportBuilder`: tính đúng `Variance = ActualScheduled - Scheduled`, tách `ActualSupplemental`, tính `WarehouseVariance = ReceivedScheduled - ScheduledForWarehouse`, không chia cho 0 ở `FulfillmentPercent`, ưu tiên đè lịch `range > month > year`, tách `V2 line` vs `V1/Unassigned`, lọc `productionLine` đồng nhất giữa `Summary` & 4 tab, lọc `warehouseId` chỉ tác động Tab 4, và fallback `FactoryAvailable = false`.
    - Integration test (`Postgres`): kiểm tra migration RBAC cho `Admin`/`Operator` vs `403` cho role khác (`WarehouseKeeper`, `SalesManager`, `Retailer`), đọc đúng `ProductionPlanLine.DailyCartons` + `AnalysisJson` cùng fake `IFactoryGateway` handler.
  - **`FSCM-Frontend`**:
    - Unit/render tests kiểm tra chuẩn hóa route/quyền `production-variance`, bộ lọc năm tài chính/tháng/ngày, 4 tab (kể cả filter Kho trong Tab 4), trạng thái degraded khi `factoryAvailable = false`, và export workbook.
- **Lộ trình deploy Dev theo thứ tự an toàn:**
  1. Deploy `FSCM-Traceability` trước (với endpoint mới `/api/integration/production-actuals`) vì không phá vỡ tương thích ngược.
  2. Merge & deploy `FSCM-Backend` (có migration DB RBAC + graceful fallback nếu nhà máy chưa bật).
  3. Merge & deploy `FSCM-Frontend`.
