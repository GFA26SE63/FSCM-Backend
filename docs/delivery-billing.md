# Kiểm tra quyết toán theo đợt giao hàng

## Phạm vi triển khai

Áp dụng cho kế hoạch giao hàng mới có `DeliveryBillingAgreement`. Đơn cũ tiếp tục theo quy trình đã phát hành. Hai migration không dựng lại số tiền hay hóa đơn cho dữ liệu lịch sử.

1. Cập nhật Traceability để đồng bộ ngày sản xuất của nguồn hàng tương lai. Đối chiếu ngày sản xuất, hạn dùng và lịch giao trước khi duyệt báo giá.
2. Sao lưu dữ liệu môi trường đích. Chạy lần lượt `20261219061955_DeliveryBillingByReceipt` và `20261219070927_PersistCollectionRequest`, sau đó cập nhật API và tiến trình nền cùng phiên bản.
3. Cập nhật web và mobile sau API. Tạo SO mới để kiểm tra. Nếu cần quay lui sau khi đã phát sinh giao dịch, giữ nguyên dữ liệu quyết toán để đối soát trước khi xử lý schema. Migration Down xóa dữ liệu trong các bảng mới.

## Từ báo giá đến nhận hàng

1. Tạo SO có hàng tồn và hàng chờ sản xuất. Chia nhu cầu thành nhiều đợt giao. Kiểm tra SKU, nguồn, số lượng, ngày giao, hạn dùng còn lại và giá trần trên từng phần báo giá.
2. Khi dự tính hạn dùng, hệ thống dùng giờ kết thúc khung giao hiện có. Nếu chỉ có ngày giao, hệ thống dùng mốc cuối ngày tại Việt Nam. Kiểm tra ngưỡng hạn dùng tối thiểu của retailer.
3. Retailer xác nhận báo giá và lịch. Kiểm tra một mã PO dùng chung cho các DO. Khi thay lô, kiểm tra mức trần đã chốt và bảng chiết khấu tại thời điểm xác nhận. Khi đổi lịch cần xác nhận lại, kiểm tra cả phiên bản mới lẫn phần đã giao.
4. Chuẩn bị DO và xuất kho. Kiểm tra chưa có hóa đơn lúc xuất. Nếu DO có nhiều phần giao, kiểm tra kết quả sau khi xử lý phần cuối.
5. Ghi nhận POD theo lô. Đối chiếu số thùng thực nhận đạt yêu cầu, giá thực tế sau giảm theo hạn dùng và giá trần PO. Đơn giá thanh toán bằng giá thấp hơn trong hai giá này. Hóa đơn nội bộ bằng tổng thành tiền từng phần. DO bị từ chối toàn bộ không phát sinh hóa đơn.
6. Kiểm tra công nợ và trạng thái giao hàng riêng. Tiền trả trước qua PayOS được đối chiếu với số phải thu. Khoản dư cần hồ sơ hoàn tiền, bằng chứng chuyển khoản và xác nhận. Với công nợ, thử thu hai lần rồi gửi lại yêu cầu lần đầu với cùng khóa. Tổng đã thu chỉ gồm hai lần.
7. Phần thiếu được giữ để giao bù. Chỉ đóng phần chưa giao sau xác nhận hoặc theo chính sách hết hạn đã thống nhất. Khi hoàn tiền là bước cuối, kiểm tra SO được xét hoàn tất lại và PO vẫn thể hiện phần đóng thiếu.

## Ví dụ đối chiếu trên PostgreSQL

Kịch bản trong `DeliveryInvoiceWriterPostgresTests` dùng một SO 30 thùng và 3 DO cùng PO.

| DO | Thùng đạt | Hóa đơn | Khoản cần xử lý |
| --- | ---: | ---: | --- |
| 1 | 10 | 828.000 đ | Thu 200.000 đ, 100.000 đ rồi 528.000 đ |
| 2 | 7 | 558.000 đ | Nhận 8 thùng, 1 thùng hỏng. Đã trả 828.000 đ nên hoàn 270.000 đ |
| 3 | 0 | Không phát hành | Hoàn toàn bộ 828.000 đ |

Tổng hóa đơn là 1.386.000 đ cho 17 thùng. Khi retailer đồng ý đóng 13 thùng còn lại, PO thể hiện `ShortClosed`. Chỉ khi đã hoàn tất các DO hợp lệ và xác nhận đủ các khoản hoàn, SO mới chuyển sang `Completed`.

Hóa đơn ở đây phục vụ đối soát nội bộ. Việc phát hành hóa đơn điện tử thuế cần tích hợp riêng.

## Giá trị và thanh toán trên danh sách SO

GraphQL `orderBillingStatuses(ids: [UUID!]!)` dùng quyền `DeliveryPlans.BillingStatuses`, giới hạn 100 ID và áp dụng cùng phạm vi người dùng như REST `GET /api/v1/orders/delivery-plan/billing/statuses`. Mỗi dòng trả `id`, `fulfillmentStatus`, `paymentStatus`, `purchaseOrderCode`, `quotedAmount`, `quoteStatus` và `deliveryAmount` (nullable).

Với SO ở `Delivered`/`Completed` có đủ giá trị DO, `deliveryAmount` là tổng `Payment.AdjustedAmount` của các DO còn hiệu lực; DO chưa có ledger dùng `FinalAmount` chỉ khi đã chốt giá. Bỏ DO `Withdrawn`/`QuoteRejected`/`QuoteExpired`. Trạng thái thanh toán được tổng hợp từ số đã xác nhận, hạn thu và khoản đã hoàn: ưu tiên `RefundPending`, `Overdue`, rồi `Paid`/`PartiallyPaid`/`Unpaid`. Không suy luận thanh toán từ `PaymentMethod` rỗng của SO nhu cầu.

Áp dụng cả đơn lịch sử không có billing agreement: `quoteStatus = NotApplicable`, không dựng báo giá hoặc hóa đơn. Danh sách web hiển thị “Tổng giá trị DO”; đơn chưa kết thúc tiếp tục hiển thị báo giá. Nếu thiếu nguồn giá, `deliveryAmount` không được giả định bằng 0. `entities.orderReads` dùng cùng tổng hợp cho `finalAmount`, `finalPricePendingAllocation = false` và `paymentStatus` để client mobile hiện tại đọc được kết quả. Đây chỉ là read model; số tiền SO gốc, DO, ledger và các báo cáo doanh thu không bị ghi lại hoặc cộng hai lần. Chi tiết billing của đơn lịch sử vẫn trả 204 như trước. Không đổi schema database, không seed/backfill.

## Đóng kế hoạch giao và hoàn tất SO

`DeliveryPlan.status = Completed` nghĩa là kế hoạch giao đã đóng: lượng thực nhận cộng phần hủy đã xác nhận phải đủ từng SKU, và mọi DO còn hiệu lực đã giao hoặc hoàn tất. Khi đó nguồn giữ được nhả, cảnh báo xác nhận lại được xóa và các lệnh sửa lịch/giữ nguồn/chuẩn bị bị từ chối. Web và mobile hiển thị “Kế hoạch giao đã đóng”; đây không phải nhãn hoàn tất tài chính của SO.

SO ở `Delivered` trong khi các DO còn chờ thanh toán hoặc giải quyết nghĩa vụ. Chỉ khi mọi DO hợp lệ `Completed`, không còn khiếu nại/hoàn tiền chưa giải quyết, SO mới `Completed`. Không thay đổi lượng thực nhận hoặc khoản phải thu. Đơn cũ dùng chứng từ nhận, đơn có billing agreement dùng hóa đơn POD; không dựng hóa đơn cho đơn cũ. Đồng bộ được chạy trong transaction nhận hàng, khi hoàn tất DO/xử lý hủy phần thiếu và trong sweep để sửa trạng thái cũ; chạy lại không tạo thêm lịch sử hay audit.
