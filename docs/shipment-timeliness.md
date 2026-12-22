# Tỷ lệ giao đúng hạn dùng chung

Dashboard `onTimeRate`, SLA `summary.onTimeRatePercent`, cột `isOnTime` và tỷ lệ theo tài xế dùng chung `ShipmentTimeliness`.

- Mẫu số: phần giao gốc có `ReplacementCaseId = null`, `RetryOfShipmentId = null`, có `ReceivedAt` trong kỳ và có ETA. Kỳ là khoảng nửa mở từ đầu ngày đầu tới đầu ngày sau ngày cuối theo giờ Việt Nam. Không lấy `CreatedAt` để đưa một lần nhận ngoài kỳ vào chỉ số.
- ETA là `Max(EstimatedArrivalAt)` của các dòng đơn như trước. Tử số: `ReceivedAt <= ETA`; thiếu ETA không được suy thành trễ. Chưa có mẫu trả 0 và kèm ghi chú. Tỷ lệ làm tròn một chữ số thập phân, `AwayFromZero`, hiển thị tối đa một chữ số thập phân ở cả hai màn hình.
- Admin/Operator theo kho thực hiện chuyến giao và khu vực của kho; dashboard có thêm bộ lọc nhóm Sales khi được chọn. SalesManager theo các nhóm đang được phép quản lý và khu vực của nhóm; SLA không cho SalesManager lọc kho. WarehouseKeeper chỉ xem SLA trong phạm vi kho đã phân công. Chỉ so sánh khi các bộ lọc/phạm vi tương đương.

SLA giữ nguyên danh sách vận hành và các thống kê chuyến/thùng: có thể bao gồm giao bù/giao lại hoặc chuyến tạo trong kỳ nhưng nhận ngoài kỳ. Các dòng ngoài mẫu đúng hạn trả `isOnTime = null`, hiển thị —, và không vào tử/mẫu số, kể cả bảng tài xế. Ghi chú báo cáo và file xuất giải thích mẫu tính. Tìm kiếm/trạng thái/phân trang của bảng không thay đổi mẫu KPI.

Không đổi cấu trúc REST/GraphQL hoặc dữ liệu nghiệp vụ. Không schema migration, backfill hay seed.
