# Kiểm định dự báo sản xuất theo tháng

Từ thư mục gốc backend, dùng .NET 10 để chạy công cụ với đường dẫn CSV và hai tháng cần kiểm tra theo định dạng `yyyy-MM`. Cả tháng đầu và tháng cuối đều được tính.

```sh
dotnet run --project tools/ProductionForecastBenchmark -- "demand.csv" 2026-01 2026-11
```

CSV dùng UTF-8 và dấu phẩy để tách cột. Các tên cột bắt buộc gồm `Ngày đặt (giờ Việt Nam)`, `SKU`, `Mã kho`, `Số thùng`. Các cột khác được bỏ qua. Ngày nhận định dạng `dd/MM/yyyy`, có thể thêm `HH:mm` hoặc `HH:mm:ss`. Số lượng là số thùng không âm, không có dấu phân cách hàng nghìn. Số thập phân dùng dấu chấm hoặc dấu phẩy có đặt trong ngoặc kép.

Mỗi dòng đóng góp phần số thùng đã phân bổ hợp lệ cho một SKU tại một kho. Trước khi xuất CSV cần loại trừ đơn đã rút, lượng đã nhả giữ và dòng trùng. Nếu một đơn do hai kho cấp, mỗi kho chỉ nhận phần của mình. Chỉ đánh giá những tháng có dữ liệu đầy đủ. Công cụ không đọc cơ sở dữ liệu và chỉ in các tổng hợp ra màn hình.

## Cách đọc kết quả

- Với tháng sản xuất T, hệ thống giả lập lập kế hoạch trong T−1 và chốt đầu vào đến hết T−2. Ví dụ, lập cho 01/2026 sử dụng dữ liệu đến hết 11/2025. Nên cung cấp tối đa 24 tháng lịch sử trước mốc chốt đầu tiên.
- V1 lấy số thùng của T−2. V2 gọi trực tiếp `DemandForecastV2.Predict` với tối đa 24 tháng đã chốt. Phương án `lastClosed` dùng tháng gần nhất đã chốt tại từng mốc dự báo. Kỳ đối chiếu chọn trên giao diện chỉ dùng để xem lịch sử. Cả hai cùng dự báo nhu cầu trước khi làm tròn, tính tồn, mức an toàn hoặc xếp lịch.
- Đơn hàng phát sinh lần đầu trong tháng cần kiểm tra vẫn được tính vào sai số. Tháng thiếu giao dịch của một cặp đã phát sinh trước đó được tính là 0. Hãy đảm bảo CSV đầy đủ để tránh nhầm thiếu số liệu với không có đơn.
- WAPE bằng tổng độ lệch tuyệt đối chia tổng số thùng thực mua. Ba cấp đo lần lượt là toàn tháng, tháng × SKU và tháng × SKU × kho. Dòng `Total` cộng độ lệch của từng kỳ rồi mới chia tổng, không lấy trung bình các tỷ lệ phần trăm. Khi mẫu số bằng 0, công cụ in `n/a`.
- Kết quả là kiểm thử hồi cứu trên dữ liệu được cung cấp. Nếu dùng bản chụp cuối kỳ, trạng thái phân bổ có thể đã thay đổi sau mốc chốt ban đầu. Kiểm định này không đo độ chính xác của kế hoạch cả năm hoặc lịch sản xuất sau khi trừ tồn.
