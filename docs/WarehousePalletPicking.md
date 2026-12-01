# Quét và quản lý pallet tại kho

Áp dụng cho Portal và Mobile. Giao nhận retailer vẫn theo shipment/carton.

## Cập nhật hệ thống

Triển khai Backend cùng migration `20261201153948_AddWarehousePalletPicking`, sau đó cập nhật Portal và Mobile. Migration tạo pallet kho cho các carton nhà máy hiện còn khả dụng, giữ nguyên mapping nguồn nhà máy, và cấp API mới theo các màn hình kho đang được cấp, kể cả vai trò tùy chỉnh được ủy quyền. Vai trò mặc định Admin/Thủ kho có quyền pallet theo cấu hình ban đầu. Không chạy bản giao diện mới với Backend/schema cũ.

## Gộp/tách pallet

- Portal: mở **Truy xuất kho**, chọn kho và phần quản lý pallet. Mobile: mở **Nhập · Xuất kho**, chọn quản lý pallet.
- Quét pallet nguồn và pallet đích. Tách một phần bằng cách quét từng carton cần chuyển; gộp bằng cách chuyển toàn bộ pallet nguồn sang đích.
- Có thể tạo pallet kho rỗng làm đích. In nhãn QR trên Portal và dán lên pallet trước khi dùng mã đó để thao tác thực tế.
- Hàng chưa gắn pallet (ví dụ carton vừa nhận luân chuyển/nhận trả) có thể được quét lên pallet đích bằng chế độ carton chưa có pallet.
- Mỗi thao tác chuyển tối đa 1.000 carton khả dụng trong cùng kho. Không đổi SKU, batch, HSD hay số tồn.

## Soạn bán hàng và xuất luân chuyển

Mở phiếu xuất đang thực hiện, chọn soạn theo pallet và quét mã pallet thực tế. Kiểm tra danh sách carton rồi chọn:

1. **Lấy nguyên pallet:** lấy toàn bộ các carton đang trên pallet; tất cả phải đáp ứng các batch và lượng còn cần của phiếu.
2. **Negative picking:** nhập số carton cần lấy, tách riêng và quét đủ các carton giữ lại. Ví dụ pallet 50, lấy 40: quét đúng 10 carton giữ lại; hệ thống ghi nhận 40 mã còn lại vào phiếu.

Xác nhận sau khi đã đối chiếu hàng thực tế. Mỗi pallet trong thao tác soạn tối đa 1.000 carton. Các carton đã soạn được tách khỏi pallet lưu kho và ghi nhớ pallet nguồn trên chứng từ. Bỏ carton khỏi phiếu trước khi xuất sẽ trả carton về pallet nguồn; nếu đã chuyển thùng vật lý sang nơi khác, cần đặt lại đúng pallet hoặc cập nhật gộp/tách.

Quét soạn không giảm tồn vật lý. Hoàn tất xuất/ghi sổ PXK mới giảm tồn theo quy trình hiện tại. Nhận luân chuyển tại kho đích vẫn quét carton như trước.

## Khi có thay đổi hoặc mất phản hồi

- Nếu pallet hoặc phiếu đã thay đổi, hệ thống từ chối và yêu cầu quét lại pallet/các thùng giữ lại. Không dùng lại danh sách cũ để suy ra hàng xuất.
- Nếu mất phản hồi, dùng nút thử lại cùng yêu cầu; không tạo thao tác mới khi chưa biết kết quả cũ.
- Nhật ký lưu người thao tác, danh sách chuyển/lấy/giữ lại; từng carton trên chứng từ phân biệt quét trực tiếp, lấy nguyên pallet và suy ra qua negative picking.

Pallet nguồn nhà máy là lịch sử cố định. Pallet đang chứa carton tại kho là thông tin riêng và có thể thay đổi khi gộp/tách.

## Kiểm chứng ngày 01/12/2026

- Backend: 634 unit test và 25 kiểm thử tích hợp PostgreSQL đạt, gồm pallet 50 lấy 40/giữ 10, cả hai luồng xuất, giao dịch đồng thời, rollback, gửi lại, bỏ/đổi carton và chuyển dữ liệu cũ.
- Portal: 788 unit test, 13 kiểm thử Chrome với API giả lập và production build đạt.
- Mobile: 879 test đạt (26 test về pallet), analyzer không có lỗi, định dạng và diff sạch.
- Rà soát độc lập đã xử lý thiếu mapping cho vai trò tùy chỉnh; không còn phát hiện quan trọng.
- Chưa kiểm tra camera trên thiết bị thật và in/dán nhãn vật lý. Chưa cập nhật production.
