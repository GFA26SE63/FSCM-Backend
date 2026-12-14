# Kế hoạch sản xuất

## Vận hành từ FSCM

Vào **Kho vận → Kế hoạch sản xuất** để xem các lần lập kế hoạch. Chọn một phiên bản để xem số thùng theo SKU, kho nhận, ngày, tuần, tháng hoặc năm. Có thể lọc đồng thời theo SKU, kho và tháng. Số liệu của một lần chạy được lưu cố định để đối chiếu về sau.

Trong **Cấu hình hệ thống → Lô hàng & sản xuất**, Admin có thể bật hoặc tắt tự lập kế hoạch và chọn kỳ tháng hoặc năm. Tác vụ đọc cấu hình `jobs.production_planning` mỗi 15 giây. Mặc định hệ thống tự công bố kế hoạch tháng tới. Hệ thống kiểm tra khi khởi động, khi đổi kỳ hoặc bật lại tác vụ và mỗi ngày theo giờ Việt Nam.

| Thao tác | Kết quả |
| --- | --- |
| Hệ thống tự chạy | Lập kỳ tới nếu chưa có kế hoạch bao phủ đã công bố hoặc đang chờ duyệt. Không tự chạy lại kỳ đã bị từ chối trực tiếp. |
| Operator lập, chạy lại hoặc sửa | Tạo phiên bản chờ duyệt. Nhà máy tiếp tục dùng bản đang hiệu lực. |
| Admin duyệt | Công bố đúng phiên bản chờ duyệt. Bản cũ vẫn tra cứu được. |
| Admin từ chối | Ghi lý do và giữ nguyên lịch nhà máy. |
| Admin lập, chạy lại hoặc điều chỉnh | Công bố sau khi xác nhận. Chạy lại sẽ đọc lại đơn hàng, bỏ các điều chỉnh thủ công và thay thế bản chờ cùng kỳ. |

Chỉ điều chỉnh số thùng của tháng chưa bắt đầu. Cần ghi lý do khi điều chỉnh. Nếu đã có kế hoạch riêng cho tháng, hãy sửa ở bản tháng. Một bản năm vẫn giữ số liệu của toàn năm trong lịch sử, nhưng nhà máy chỉ lấy phần chưa bị kế hoạch tháng thay thế. Nguyên tắc này áp dụng cả khi kế hoạch tháng đặt sản lượng bằng 0.

## Tra cứu từng đơn gốc

Trong chi tiết kế hoạch, bấm số khác 0 ở cột **Số đơn** của một SKU và kho để xem mã SO, ngày giờ đặt theo giờ Việt Nam, mã và tên nhà bán lẻ, khu vực và số thùng đóng góp cho dòng đó. Một SO giao qua nhiều đợt chỉ hiện một lần tại mỗi cặp SKU và kho. Số thùng trong danh sách là phần của SKU đã được phân bổ tại kho đó, có thể nhỏ hơn tổng đơn. Từ mã SO có thể mở chi tiết nếu có quyền xem đơn hàng.

Tên và mã nhà bán lẻ ưu tiên thông tin lưu trên SO. Khu vực lấy từ hồ sơ nhà bán lẻ khi lập kế hoạch vì SO không lưu riêng khu vực tại thời điểm đặt. Các lần lập mới lưu danh sách theo từng dòng. Điều chỉnh kế hoạch giữ nguyên danh sách, chạy lại sẽ lấy dữ liệu mới. Với bản cũ chỉ có tổng, hệ thống tra lại dữ liệu hiện tại theo tháng đối chiếu ban đầu và báo nếu số đơn hoặc số thùng lệch. Việc tra cứu không thay đổi kế hoạch.

API `GET /api/v1/production-plans/{id}/orders?productId=…&warehouseId=…&month=YYYY-MM-01` nhận **tháng sản xuất** hoặc bỏ tháng để xem cả kỳ của cặp đó. API chỉ trả dữ liệu cho dòng thuộc đúng phiên bản, yêu cầu quyền `api:ProductionPlans.Orders` và vai trò Admin hoặc Operator. Dữ liệu chi tiết không xuất hiện trong lịch nhà máy.

## Cách tính

1. Chọn tháng hoặc năm sản xuất trong tương lai. Kỳ đối chiếu mặc định là tháng hoặc năm trọn vẹn gần nhất đã kết thúc theo giờ Việt Nam. Có thể chọn một kỳ cũ hơn. Ví dụ, khi chạy vào ngày 14/12/2026, mặc định tháng 01/2027 dùng đơn của tháng 11/2026 và năm 2027 dùng các tháng tương ứng của năm 2025.
2. Dùng ngày tiếp nhận đơn gốc (`AcceptedAt`) theo giờ Việt Nam. Với một SO giao nhiều đợt, mỗi DO đóng góp số thùng được phân bổ nhưng chỉ đếm SO gốc một lần cho mỗi cặp SKU và kho. Bỏ qua SO đã rút. Chỉ lấy đơn thực hiện ở các trạng thái `ConvertedToPo`, `Picking`, `Issued`, `Delivering`, `Delivered`, `Completed`. Chỉ lấy SKU đang phát hành và kho đang hoạt động.
3. Tính theo từng tháng, từng SKU và từng kho. Cộng số thùng phân bổ đã giữ hoặc xuất, bỏ phần đã giải phóng hay hết hạn. Dữ liệu phân bổ theo đợt cũ chỉ được dùng khi dòng đơn chưa có phân bổ hiện hành hợp lệ. Đếm số mã đơn phân biệt trong từng nhóm.
4. Làm tròn lên tổng số thùng của nhóm để ra đề xuất. Năm được tính riêng từng tháng. Trong kế hoạch năm, tháng không phát sinh đơn cho cặp SKU và kho đó có đề xuất bằng 0. Nếu cả kỳ không có dữ liệu hợp lệ, hệ thống giữ lịch cũ và không công bố lịch trống.
5. Chia tổng số thùng cho các ngày dương lịch, kể cả cuối tuần. Lượng từng ngày của một cặp SKU và kho lệch tối đa một thùng. Ngưỡng kiểm tra là 9.999 thùng/ngày cho từng cặp. Tổng theo tuần tính từ thứ Hai đến Chủ nhật. Trong một lần chạy chỉ tính các ngày thuộc kỳ đó.

Ví dụ, một đơn mua 10 thùng SKU A, trong đó kho Bắc cấp hai lô 2 và 4 thùng, kho Nam cấp 4 thùng. Một đơn khác lấy thêm 8 thùng từ kho Bắc. Kho Bắc có 2 đơn với 14 thùng, kho Nam có 1 đơn với 4 thùng. Tổng sản lượng đề xuất là 18 thùng. Có 2 đơn gốc vì đơn đầu có mặt ở cả hai kho.

Đây là dự báo nhu cầu dựa trên lượng đã phân bổ. Phần chưa phân bổ cho kho không có trong số liệu. Thuật toán chưa trừ tồn hiện có, chưa tối ưu hạn dùng, ngày nghỉ hoặc công suất dây chuyền. Ngày dự kiến xuất là ngày sản xuất, ngày sẵn sàng tại kho là ngày kế tiếp. Việc công bố lịch không tự tạo lô, xuất kho hay phát hành mã QR.

## Triển khai

1. Áp dụng các migration `20261214063801_AddProductionPlans` và `20261214084557_CaptureProductionPlanOrders` trên cơ sở dữ liệu **FSCM** theo [quy trình phát hành](DatabaseRelease.md). Migration thứ hai thêm cột JSONB cho chi tiết SO và cấp quyền tra cứu cho Admin và Operator đã có quyền đọc kế hoạch. Migration đầu tiên tạo bảng kế hoạch và chi tiết, quyền cho vai trò hệ thống Admin và Operator, cùng cấu hình mặc định `{"enabled":true,"period":"month"}`. Vai trò tùy chỉnh cần được cấp quyền màn hình phù hợp.
2. Triển khai API FSCM trước giao diện FSCM và dịch vụ nhà máy. Áp dụng migration `20261214063732_LinkFscmMasterPlans` trong cơ sở dữ liệu riêng của Traceability trước khi chạy dịch vụ nhà máy mới. Kiểm tra khóa tích hợp hiện có ở hai dịch vụ tương ứng `Traceability:ApiKey` và `Integration:ApiKey`. Tác vụ tự động bắt đầu khi API chạy. Có thể chuyển sang `year` hoặc tắt trong cấu hình tác vụ nền.
3. Kiểm tra lịch nhập tay đang thực hiện trước khi chuyển sang kỳ đầu tiên của FSCM. Hệ thống giữ liên kết lô và phiếu nhận của các lịch ngày trùng SKU, ngày sản xuất. Kế hoạch cũ theo tuần, tháng hoặc năm có phần giao với tháng đã công bố sẽ ngừng cấp nguồn cho toàn kỳ cũ để tránh hứa cấp hàng hai lần. Cần đối chiếu các cam kết giao hàng còn mở. Các lịch cũ không tự nhập vào lịch sử FSCM.
4. Ở **Nhà máy → Sản xuất → Lịch sản xuất**, kiểm tra tổng và kho đích. Nhà máy dùng khóa dịch vụ để đọc `GET /api/v1/factory-traceability/production-schedules/active`. Phản hồi chứa các tháng đang áp dụng và sản lượng đã công bố theo ngày, SKU, kho. Mã nguồn phân phối giữ nguyên theo ngày, SKU và kho khi đổi phiên bản. Nguồn cung dự kiến cho lịch giao hàng được đối soát với số thùng đã nhận. Có thể kiểm tra riêng tối đa 366 ngày qua `GET /api/v1/factory-traceability/production-schedules?from=YYYY-MM-DD&to=YYYY-MM-DD`. Khi mất kết nối, màn hình lịch báo lỗi để tránh dùng nhầm lịch cũ.
