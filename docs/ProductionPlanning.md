# Kế hoạch sản xuất

## Vận hành từ FSCM

Vào **Kho vận → Kế hoạch sản xuất** để xem các lần lập kế hoạch. Chọn một phiên bản để xem số thùng theo SKU, kho nhận, ngày, tuần, tháng hoặc năm. Có thể lọc đồng thời theo SKU, kho và tháng. Số liệu của một lần chạy được lưu cố định để đối chiếu về sau.

Trong **Cấu hình hệ thống → Lô hàng & sản xuất**, Admin có thể bật hoặc tắt tự lập kế hoạch và chọn kỳ tháng hoặc năm. Tác vụ đọc cấu hình `jobs.production_planning` mỗi 15 giây. Mặc định hệ thống lập kế hoạch tháng tới. V2 chỉ tự công bố khi không có cảnh báo hoặc ràng buộc chưa đáp ứng. Hệ thống kiểm tra khi khởi động, khi đổi kỳ hoặc bật lại tác vụ và mỗi ngày theo giờ Việt Nam.

### Lập theo khoảng ngày

Trong **Kỳ sản xuất**, chọn **Khoảng ngày tùy chọn**, nhập **Từ ngày** và **Đến ngày**, rồi chọn **Chạy lập kế hoạch**. Mặc định là 7 ngày kể từ ngày mai theo giờ Việt Nam. Chọn được từ 1 đến 366 ngày, tính cả hai đầu, kể cả khi qua tháng hoặc qua năm. Khoảng ngày giới hạn ngày sản xuất. Ngày hàng sẵn sàng tại kho vẫn cộng thời gian vận chuyển và có thể sau ngày kết thúc.

Ví dụ, để lập từ 29/12/2027 đến 04/01/2028, gửi `POST /api/v1/production-plans` với nội dung sau.

```json
{ "period": "range", "startDate": "2027-12-29", "endDate": "2028-01-04" }
```

Hệ thống dùng 3/31 nhu cầu tháng 12 và 4/31 nhu cầu tháng 1. V2 tính tồn, hàng về và tồn an toàn cho từng phần tháng, sau đó làm tròn nhu cầu sản xuất lên số thùng nguyên. V1 áp dụng cùng tỷ lệ cho lượng đặt của từng tháng tham chiếu. Số đơn, số thùng đối chiếu và danh sách đơn gốc vẫn là của cả tháng tham chiếu. Có thể chọn `historyStart` là ngày đầu tháng của chuỗi tháng đối chiếu đã kết thúc. Nếu bỏ trống, ví dụ trên dùng hai tháng trọn vẹn gần nhất.

Mỗi dòng vẫn mang khóa `month` là ngày đầu tháng. Mảng `dailyCartons` giữ vị trí theo ngày dương lịch và bằng 0 ở ngoài khoảng đã chọn. Khi điều chỉnh một dòng, nhập tổng số thùng cho phần tháng thuộc khoảng này. Chỉ sửa được phần tháng chưa bắt đầu. Hai kế hoạch theo khoảng ngày chỉ cùng chuỗi phiên bản khi trùng cả ngày bắt đầu lẫn ngày kết thúc.

Nhà máy ưu tiên kế hoạch theo khoảng ngày đã công bố gần nhất trên từng ngày trùng nhau, kế đến là kế hoạch tháng rồi đến kế hoạch năm. Ngày có sản lượng bằng 0 cũng thay thế lịch trước đó. Các ngày ngoài khoảng giữ nguyên. Chi tiết phiên bản giữ số liệu gốc. Khi có ngày bị thay thế, `overriddenDates` liệt kê các ngày đó và `effectiveCartons` cho biết tổng số thùng theo lịch nhà máy trong kỳ. Muốn sửa một bản theo khoảng ngày đã bị thay thế một phần, hãy lập lại đúng các ngày cần thay đổi.

### Công bố và điều chỉnh

| Thao tác | Kết quả |
| --- | --- |
| Hệ thống tự chạy | Lập kỳ tới nếu chưa có kế hoạch bao phủ đã công bố hoặc đang chờ duyệt. Không tự chạy lại kỳ đã bị từ chối trực tiếp. |
| Operator lập, chạy lại hoặc sửa | Tạo phiên bản chờ duyệt. Nhà máy tiếp tục dùng bản đang hiệu lực. |
| Admin duyệt | Công bố đúng phiên bản chờ duyệt. Bản cũ vẫn tra cứu được. |
| Admin từ chối | Ghi lý do và giữ nguyên lịch nhà máy. |
| Admin lập, chạy lại hoặc điều chỉnh | Công bố sau khi xác nhận nếu không có cảnh báo. Chạy lại sẽ đọc lại đơn hàng, bỏ các điều chỉnh thủ công và thay thế bản chờ cùng kỳ. |

Với kế hoạch tháng hoặc năm, chỉ điều chỉnh số thùng của tháng chưa bắt đầu. Cần ghi lý do khi điều chỉnh. Nếu đã có kế hoạch riêng cho tháng, hãy sửa ở bản tháng. Nếu tháng đã công bố có một số ngày dùng lịch khác, lập kế hoạch cho đúng khoảng ngày cần sửa.

## Đối chiếu thay đổi trước khi duyệt

Trong **Lịch sử lập kế hoạch**, số **Phiên bản** tăng riêng cho từng kỳ. **Ngày chỉnh sửa** là lúc lưu phiên bản điều chỉnh. **Ngày công bố** là lúc quản trị viên duyệt hoặc lúc bản được công bố trực tiếp. Cột **Người duyệt** chỉ ghi tên người đã duyệt. Với bản bị từ chối, xem người từ chối ở cột **Trạng thái**.

Trong chi tiết, chọn **Chỉ xem dòng đã điều chỉnh** để kiểm tra theo SKU, kho và tháng. **Đã công bố (thùng)** là số thùng trong lịch nhà máy khi bắt đầu lập bản đề xuất, kể cả khi số đó bằng 0. Mốc này được giữ lại sau khi duyệt. Nếu chưa có số đã công bố, bảng dùng số trước điều chỉnh để tính mức tăng hoặc giảm. Dấu **—** cho biết không có dữ liệu xác nhận, kể cả với phiên bản cũ thiếu lịch sử.

**Người chỉnh sửa** và **Ngày chỉnh sửa** ghi nhận lần gần nhất làm thay đổi sản lượng của dòng. Nhãn **Tự tính lại** cho biết thay đổi phát sinh khi hệ thống tính lại nhu cầu sau một điều chỉnh. Bảng tổng năm hiển thị lần sửa gần nhất và số tháng thay đổi. Chọn **Xem tháng** để kiểm tra từng tháng, kể cả khi các thay đổi bù trừ nhau. Hộp thoại **Duyệt kế hoạch** liệt kê cả những dòng thay đổi đang bị ẩn bởi bộ lọc.

## Tra cứu từng đơn gốc

Trong chi tiết kế hoạch, bấm số khác 0 ở cột **Số đơn** của một SKU và kho để xem mã SO, ngày giờ đặt theo giờ Việt Nam, mã và tên nhà bán lẻ, khu vực và số thùng đóng góp cho dòng đó. Một SO giao qua nhiều đợt chỉ hiện một lần tại mỗi cặp SKU và kho. Số thùng trong danh sách là phần của SKU đã được phân bổ tại kho đó, có thể nhỏ hơn tổng đơn. Từ mã SO có thể mở chi tiết nếu có quyền xem đơn hàng.

Tên và mã nhà bán lẻ ưu tiên thông tin lưu trên SO. Khu vực lấy từ hồ sơ nhà bán lẻ khi lập kế hoạch vì SO không lưu riêng khu vực tại thời điểm đặt. Các lần lập mới lưu danh sách theo từng dòng. Điều chỉnh kế hoạch giữ nguyên danh sách, chạy lại sẽ lấy dữ liệu mới. Với bản cũ chỉ có tổng, hệ thống tra lại dữ liệu hiện tại theo tháng đối chiếu ban đầu và báo nếu số đơn hoặc số thùng lệch. Việc tra cứu không thay đổi kế hoạch.

API `GET /api/v1/production-plans/{id}/orders?productId=…&warehouseId=…&month=YYYY-MM-01` nhận **tháng sản xuất** hoặc bỏ tháng để xem cả kỳ của cặp đó. API chỉ trả dữ liệu cho dòng thuộc đúng phiên bản, yêu cầu quyền `api:ProductionPlans.Orders` và vai trò Admin hoặc Operator. Dữ liệu chi tiết không xuất hiện trong lịch nhà máy.

## Master Plan V2

Trong **Chi tiết kế hoạch**, bấm SKU và chọn kho, tháng sản xuất. **Xu hướng mua** hiển thị số thùng, số đơn gốc và lượng bình quân mỗi đơn theo tháng. Chọn một nhà bán lẻ hoặc bấm vào cột trên biểu đồ để kiểm tra từng SO, thời điểm và khu vực. Bộ lọc nhà bán lẻ chỉ thu hẹp lịch sử đang xem. Mô hình tính nhu cầu trên tất cả nhà bán lẻ của SKU tại kho. **Cách tính sản lượng** giải thích phương pháp đã chọn, sai số, tồn kho, dự trữ, sản lượng đã chỉnh và phân bổ theo dây chuyền.

API `GET /api/v1/production-plans/{id}/analysis?productId=…` yêu cầu quyền `api:ProductionPlans.Analysis` và vai trò Admin hoặc Operator. Lịch sử mua, nguồn tồn, cấu hình và kết quả tính được lưu theo phiên bản. Bản V1 giữ kết quả cũ và chỉ có chi tiết đơn kỳ tham chiếu. Dữ liệu xu hướng không xuất hiện trên lịch nhà máy.

### Dự báo và tồn kho

1. V2 đọc tối đa 24 tháng đã kết thúc theo giờ Việt Nam. Tháng trống sau đơn đầu tiên tính là 0. Kỳ tham chiếu chỉ dùng để hiển thị số đơn, số thùng và tra cứu đơn gốc. Thay đổi kỳ này không thay đổi dữ liệu huấn luyện hoặc phương pháp dự báo. Luồng xác định SO và lọc phân bổ dùng chung với V1.
2. Mỗi cặp SKU và kho được thử các phương pháp có đủ dữ liệu gồm trung bình 6, 12 hoặc 24 tháng, cùng kỳ, cùng mùa, xu hướng, nhu cầu gián đoạn và tháng đã chốt gần nhất. Khi kiểm định trên quá khứ, mỗi lần thử chỉ dùng tháng đã chốt tại chính mốc thử đó. Phương án cơ sở kết hợp 80% trung bình 6 tháng với 20% cùng kỳ nếu có đủ lịch sử. Xu hướng dùng nửa mức biến động của 3 tháng gần nhất so với 3 tháng trước đó, giới hạn ±10%. Nhóm mùa so sánh tháng 1–2, 4–7 và 8–10 theo dương lịch. Tháng 1–2 chỉ xấp xỉ giai đoạn Tết.
3. Thử dự báo tại các mốc trong quá khứ với cùng khoảng cách đến tháng cần dự báo. Cần ít nhất 6 tháng huấn luyện và 3 tháng kiểm tra, tối đa 12 tháng kiểm tra. WAPE bằng tổng sai lệch tuyệt đối chia tổng lượng mua thực tế. Chỉ đổi khỏi phương án cơ sở khi mức cải thiện vượt một sai số chuẩn của chênh lệch sai số. Chuỗi ngắn, gián đoạn hoặc ngừng mua có quy tắc dự phòng và cờ độ tin cậy thấp. Có thể [đối chiếu ngoại tuyến](../tools/ProductionForecastBenchmark/README.md) trên dữ liệu CSV.
4. Loại tồn đã giữ, bị khóa, thu hồi, không đủ hạn dùng và chuyến quá hạn chưa xác nhận. Tính phần đang về từ luân chuyển kho và pallet đã xuất khỏi nhà máy, tránh trừ hai lần khi WMS đã nhận. Tiêu thụ trước lô hết hạn sớm, áp dụng hạn dùng còn lại tối thiểu theo danh mục hoặc cấu hình chung. Lượng dùng trước kỳ ước tính theo trung bình 6 tháng. Nhu cầu trong tháng trải đều từng ngày. Hàng đến muộn không bù ngược thiếu hụt đầu tháng.
5. Tồn an toàn bằng dự báo nhân số ngày an toàn chia số ngày trong tháng, làm tròn lên. Sản lượng đề xuất bằng dự báo cộng tồn an toàn trừ tồn dùng được, chặn ở 0 rồi làm tròn lên theo từng SKU và kho. Tồn dư chuyển sang tháng sau. Phần sản xuất dư được giả định về kho cuối tháng. Chỉnh sản lượng sẽ tính lại tồn và nhu cầu các tháng tiếp theo. Tháng đã công bố riêng được giữ nguyên khi lập năm. Nếu tháng đó đổi phiên bản trong lúc chờ duyệt năm, FSCM yêu cầu cập nhật lại bản năm.
6. Xếp ngày làm việc theo lịch nghỉ và thời gian vận chuyển. Mỗi dây chuyền chia sẻ công suất ngày giữa các SKU và kho. Khi lịch ban đầu hết chỗ, hệ thống thử hoán đổi sang ngày hoặc dây chuyền hợp lệ khác. Thiếu quy cách đóng gói, không có dây chuyền phù hợp, thiếu công suất đã xác minh hoặc không đủ hạn dùng khi hàng tới kho sẽ chặn công bố. Nếu chưa lấy được dữ liệu nhà máy hoặc chưa khai báo công suất, lịch tạm chờ Admin kiểm tra. Cần chạy lại sau khi đổi cấu hình để áp dụng cho phiên bản mới.

### Đối chiếu kế hoạch tháng với kế hoạch năm

Cùng một tháng đích, mốc chốt, dữ liệu tồn, cam kết sản xuất và cấu hình cho cùng dự báo, tồn dự kiến, đề xuất và lịch ngày. Khi lập riêng một tháng, FSCM tính cả các tháng trước đó trong năm sản xuất, bắt đầu từ tháng tương lai đầu tiên hoặc tháng 1 của năm đích, tùy mốc nào muộn hơn. Các tháng trung gian dùng để chuyển tồn nội bộ. Hệ thống chỉ lưu dòng và gửi lịch của kỳ được chọn.

- Với mỗi tháng trước kỳ đích, ghép sản lượng các ngày đã công bố theo thứ tự ưu tiên khoảng ngày, tháng rồi năm. Ngày đã có lịch riêng thay toàn bộ phần tương ứng của lịch cũ, kể cả SKU không còn phân bổ hoặc bằng 0. Khi chưa có lịch cho tháng trung gian trong năm, hệ thống dự báo từ cùng lịch sử. Khi kỳ bắt đầu giữa tháng, các chuyến đã lên lịch trước ngày bắt đầu trong tháng đó được tính theo ngày dự kiến đến kho.
- Với phần thời gian trước năm đích, hệ thống tính lượng tiêu thụ dự kiến và chỉ cộng sản lượng đã có lịch công bố. Không tự tạo lịch sản xuất cho năm trước. Bản chờ duyệt không tạo nguồn cung.
- Thay đổi mốc chốt, đơn phát sinh, tồn, cấu hình hay sản lượng đã duyệt có thể làm kết quả chạy lại thay đổi. Phần **Cách tính sản lượng** so sánh với phiên bản gần nhất cùng kỳ đang chờ duyệt hoặc đã công bố. Nếu chưa có, hệ thống so với bản tháng hoặc năm trùng thời gian. Kết quả so sánh được lưu tại lần chạy. Trước khi duyệt, hệ thống kiểm tra phiên bản các lịch đã sử dụng và yêu cầu lập lại nếu lịch nguồn thay đổi.
- Kiểm tra tính nhất quán bằng cách tạo một bản năm và 12 bản tháng từ cùng dữ liệu, giữ tất cả ở trạng thái chờ duyệt. So sánh đề xuất từng SKU, kho, tháng và lịch ngày. Duyệt tháng 1 rồi lập lại năm để kiểm tra tháng 1 chỉ xuất hiện một lần trên lịch nhà máy.

### Cấu hình API FSCM

Trong `ProductionPlanning` của [cấu hình mẫu](../src/FSCM.API/appsettings.example.json), `Enabled` mặc định bật V2. Đặt thành `false` để các lần lập mới dùng V1. Tác vụ tự động được bật tắt độc lập qua `jobs.production_planning`.

| Khóa | Ý nghĩa |
| --- | --- |
| `SafetyDays` | 0–365 ngày. Mặc định 0 cho tới khi có chính sách tồn an toàn. |
| `TransitDays`, `WarehouseTransitDays` | Từ 1 đến 27 ngày lịch. Mặc định 1. Có thể đặt riêng theo mã kho. |
| `DailyLineCapacity` | Số thùng mỗi ngày theo mã A, B, C, D. 0 là ngừng dây chuyền. Thiếu khóa là chưa biết công suất. |
| `DaysOff`, `Holidays` | Thứ nghỉ theo tên tiếng Anh và ngày nghỉ dạng YYYY-MM-DD. Mặc định để trống. |

## Cách tính V1 và quy tắc lấy đơn chung

1. Chọn khoảng ngày, tháng hoặc năm sản xuất trong tương lai. Kỳ đối chiếu mặc định gồm các tháng hoặc năm trọn vẹn gần nhất đã kết thúc theo giờ Việt Nam. Có thể chọn một kỳ cũ hơn. Ví dụ, khi chạy vào ngày 14/12/2026, mặc định tháng 01/2027 dùng đơn của tháng 11/2026 và năm 2027 dùng các tháng tương ứng của năm 2025.
2. Dùng ngày tiếp nhận đơn gốc (`AcceptedAt`) theo giờ Việt Nam. Với một SO giao nhiều đợt, mỗi DO đóng góp số thùng được phân bổ nhưng chỉ đếm SO gốc một lần cho mỗi cặp SKU và kho. Bỏ qua SO đã rút. Chỉ lấy đơn thực hiện ở các trạng thái `ConvertedToPo`, `Picking`, `Issued`, `Delivering`, `Delivered`, `Completed`. Chỉ lấy SKU đang phát hành và kho đang hoạt động.
3. Tính theo từng tháng, từng SKU và từng kho. Cộng số thùng phân bổ đã giữ hoặc xuất, bỏ phần đã giải phóng hay hết hạn. Dữ liệu phân bổ theo đợt cũ chỉ được dùng khi dòng đơn chưa có phân bổ hiện hành hợp lệ. Đếm số mã đơn phân biệt trong từng nhóm.
4. Làm tròn lên tổng số thùng của nhóm để ra đề xuất. Năm được tính riêng từng tháng. Trong kế hoạch năm, tháng không phát sinh đơn cho cặp SKU và kho đó có đề xuất bằng 0. Nếu cả kỳ không có dữ liệu hợp lệ, hệ thống giữ lịch cũ và không công bố lịch trống.
5. Chia tổng số thùng cho các ngày thuộc kỳ đã chọn, trừ ngày nghỉ lễ đã cấu hình. Lượng từng ngày làm việc của một cặp SKU và kho lệch tối đa một thùng. Ngưỡng kiểm tra là 9.999 thùng/ngày cho từng cặp. Tổng theo tuần tính từ thứ Hai đến Chủ nhật. Trong một lần chạy chỉ tính các ngày thuộc kỳ đó.

Ví dụ, một đơn mua 10 thùng SKU A, trong đó kho Bắc cấp hai lô 2 và 4 thùng, kho Nam cấp 4 thùng. Một đơn khác lấy thêm 8 thùng từ kho Bắc. Kho Bắc có 2 đơn với 14 thùng, kho Nam có 1 đơn với 4 thùng. Tổng sản lượng đề xuất là 18 thùng. Có 2 đơn gốc vì đơn đầu có mặt ở cả hai kho.

V1 dự báo nhu cầu dựa trên lượng đã phân bổ. Phần chưa phân bổ cho kho không có trong số liệu. Thuật toán chưa trừ tồn hiện có, chưa tối ưu hạn dùng, ngày nghỉ hoặc công suất dây chuyền. Ngày dự kiến xuất là ngày sản xuất, ngày sẵn sàng tại kho là ngày kế tiếp. Việc công bố lịch không tự tạo lô, xuất kho hay phát hành mã QR.

## Triển khai

Để bật **Khoảng ngày tùy chọn**, cập nhật Traceability để nhận `partialMonths` trước, áp dụng migration FSCM `20261223013347_ProductionPlanDateRange` theo [quy trình phát hành](DatabaseRelease.md), rồi triển khai API và giao diện FSCM. Migration mở rộng kỳ hợp lệ và phân biệt phiên bản theo cả hai đầu khoảng. Bản tin lịch đầy đủ và bản tin thay đổi đều dùng `partialMonths` để liệt kê ngày có lịch FSCM trong những tháng chưa được phủ kín, gồm cả ngày 0 thùng. Những tháng có trong `months` mà vắng trong `partialMonths` được phủ cả tháng. Lịch nhập tay gộp theo tuần, tháng hoặc năm bị ngừng cấp nguồn cho toàn kỳ cũ khi có ít nhất một ngày giao nhau vì không thể tách chính xác tổng cũ theo ngày.

Để nâng cấp từ V1, triển khai Traceability có `GET /api/integration/planning-standards` trước. API này sử dụng khóa tích hợp hiện tại. Áp dụng migration FSCM `20261215030825_MasterPlanV2` sau hai migration gốc, rồi triển khai API và giao diện FSCM. Migration bổ sung quyền phân tích cho Admin và Operator hệ thống có quyền đọc đơn. Xác minh công suất, lịch nghỉ, tồn an toàn, đường truyền và một bản chờ duyệt trước khi công bố. Không có migration mới cho cơ sở dữ liệu nhà máy.

### Cài đặt ban đầu

1. Áp dụng các migration `20261214063801_AddProductionPlans` và `20261214084557_CaptureProductionPlanOrders` trên cơ sở dữ liệu **FSCM** theo [quy trình phát hành](DatabaseRelease.md). Migration thứ hai thêm cột JSONB cho chi tiết SO và cấp quyền tra cứu cho Admin và Operator đã có quyền đọc kế hoạch. Migration đầu tiên tạo bảng kế hoạch và chi tiết, quyền cho vai trò hệ thống Admin và Operator, cùng cấu hình mặc định `{"enabled":true,"period":"month"}`. Vai trò tùy chỉnh cần được cấp quyền màn hình phù hợp.
2. Triển khai API FSCM trước giao diện FSCM. Áp dụng migration `20261214063732_LinkFscmMasterPlans` trong cơ sở dữ liệu riêng của Traceability trước khi chạy dịch vụ nhà máy mới. Kiểm tra khóa tích hợp hiện có ở hai dịch vụ tương ứng `Traceability:ApiKey` và `Integration:ApiKey`. Tác vụ tự động bắt đầu khi API chạy. Có thể chuyển sang `year` hoặc tắt trong cấu hình tác vụ nền.
3. Kiểm tra lịch nhập tay đang thực hiện trước khi chuyển sang kỳ đầu tiên của FSCM. Hệ thống giữ liên kết lô và phiếu nhận của các lịch ngày trùng SKU, ngày sản xuất. Kế hoạch cũ theo tuần, tháng hoặc năm có phần giao với tháng đã công bố sẽ ngừng cấp nguồn cho toàn kỳ cũ để tránh hứa cấp hàng hai lần. Cần đối chiếu các cam kết giao hàng còn mở. Các lịch cũ không tự nhập vào lịch sử FSCM.
4. Ở **Nhà máy → Sản xuất → Lịch sản xuất**, kiểm tra tổng và kho đích. Nhà máy dùng khóa dịch vụ để đọc `GET /api/v1/factory-traceability/production-schedules/active`. Phản hồi chứa các tháng đang áp dụng và sản lượng đã công bố theo ngày, SKU, kho. Mã nguồn phân phối giữ nguyên theo ngày, SKU và kho khi đổi phiên bản. Nguồn cung dự kiến cho lịch giao hàng được đối soát với số thùng đã nhận. Có thể kiểm tra riêng tối đa 366 ngày qua `GET /api/v1/factory-traceability/production-schedules?from=YYYY-MM-DD&to=YYYY-MM-DD`. Khi mất kết nối, màn hình lịch báo lỗi để tránh dùng nhầm lịch cũ.
