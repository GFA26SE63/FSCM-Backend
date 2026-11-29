# Kiểm kê và đối soát kho

Màn hình trên portal: **Kho vận → Kiểm kê & đối soát kho** (`/stocktakes`). Thủ kho chỉ thao tác trong kho được phân công; Admin xem toàn hệ thống. Quyền gửi kết quả và quyền phê duyệt là các API capability riêng.

1. Lập phiếu: chọn kho và 1–100 lô, hệ thống ghi lại mốc tồn vật lý, hàng đã giữ/khóa và các mã QR liên quan.
2. Kiểm đếm: lô chưa từng dùng QR nhập số thùng nguyên; lô đã quản lý QR xác nhận từng mã bằng quét, nhập mã hoặc chọn danh sách. Để trống là chưa đếm; 0 là xác nhận không có hàng. Lô chênh lệch bắt buộc có lý do.
3. Lưu và gửi duyệt. Giai đoạn này chưa thay đổi tồn kho.
4. Admin phê duyệt hoặc từ chối có lý do. Khi duyệt, hệ thống cập nhật tồn lô/sổ tồn, trạng thái QR và lịch sử trong cùng giao dịch. Gửi lại yêu cầu duyệt sau mất phản hồi không cộng/trừ tồn lần nữa.

Phiếu có các trạng thái `Draft → Submitted → Approved/Rejected`, hoặc `Cancelled`. Phiếu bị từ chối cần chốt lại tồn và đếm lại. Chốt lại tồn xóa tất cả số đếm/lý do cũ và rút phiếu đang chờ duyệt.

## Khi có thay đổi trong lúc đếm

Không đóng băng toàn kho. Nếu tồn, giữ chỗ, khóa hàng hoặc QR đã thay đổi sau mốc chốt, hệ thống chặn gửi/duyệt và yêu cầu kiểm đếm lại. Nếu phần thiếu ảnh hưởng đến hàng đang giữ cho đơn hoặc hàng đang khóa, cần xử lý phân bổ/khóa trước rồi chốt lại tồn.

Thùng đang soạn nhưng chưa xuất vẫn thuộc tồn vật lý. Thùng đã xác nhận xuất được loại khỏi số kiểm kê dù QR còn trạng thái Picked trong lúc chờ điều xe. Thùng đã ghi thiếu qua kiểm kê có thể được tìm lại bằng đúng mã QR; hệ thống không tạo mã thùng giả cho phần dư chưa xác định nguồn gốc. Lô đang có QR nhưng tổng QR không khớp sổ tồn phải xử lý dữ liệu/hoàn tất gắn tem trước khi lập phiếu.

## Chuẩn bị chạy môi trường

Chạy các migration EF Core thông thường trước khi dùng tính năng:

- `20261129130000_GrantStocktakePermissions`: cấp bổ sung quyền cho vai trò hệ thống Admin/WarehouseKeeper và ánh xạ màn hình. Không tự cấp thêm quyền cho vai trò tùy chỉnh.
- `20261129154103_AddWarehouseStocktakes`: tạo bảng phiếu, dòng và ảnh chụp QR. Không sửa dữ liệu tồn hiện có.

Thay đổi này chưa tự chạy migration trên database dùng chung hoặc deploy Azure. Có thể cần đăng nhập lại để tải quyền mới. Vai trò tùy chỉnh được cấp màn hình `stocktakes` qua trang phân quyền; quyền duyệt là `api:Stocktakes.Approve`/`Reject`, mặc định chỉ Admin có.

Giao dịch điều chỉnh có `SourceType = Stocktake`, tham chiếu mã phiếu `KK-…`. Điều chỉnh kiểm kê không được tính nhầm là luân chuyển kho trong báo cáo kho vận. Lịch sử QR lưu ghi chú tối đa 500 ký tự; lý do đầy đủ nằm trong phiếu và lịch sử điều chỉnh.

## Kiểm thử cục bộ

`dotnet test tests/FSCM.UnitTests` chạy toàn bộ unit test. Đặt `FSCM_STOCKTAKE_TEST_POSTGRES` trỏ tới cluster PostgreSQL disposable trên localhost rồi chạy `dotnet test tests/FSCM.IntegrationTests --filter FullyQualifiedName~Stocktake`. Mỗi test tạo database riêng và xóa khi kết thúc; không dùng database nghiệp vụ.
