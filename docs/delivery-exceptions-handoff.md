# Ngoại lệ giao hàng và dữ liệu bàn giao

GH-01 áp dụng theo phiếu giao của từng kho. Đơn và phiếu giao gốc tiếp tục là nguồn số lượng xuất và giá theo từng dòng hàng, lô. Mỗi lần giao lưu thời gian, người ghi nhận, lý do, bằng chứng và kết quả theo tem. Các lần giao sau giữ liên kết với phiếu xuất gốc và lịch sử đã ghi.

| Mốc | Dữ liệu và chuyển tiếp |
| --- | --- |
| Trước chuyến | Phiếu `Ready` chưa xuất. Phiếu `Issued` đã trừ tồn. Đổi hoặc bỏ xe ở hai trạng thái này chỉ thay phân công và ghi lịch sử. Hàng đã xuất cần bàn giao nhận về trước khi nhập lại tồn. |
| Trên xe | Khi bắt đầu giao, phiếu ở `Delivering`, tem ở `InTransit`. Khi có sự cố, ghi riêng tem retailer giữ, tem còn trên xe và tem thực sự thiếu. Xe vẫn bận khi chưa bàn giao hết trách nhiệm giữ hàng. |
| Giao lại | Giữ nguyên chứng từ xuất khi hàng còn trên xe. Nếu kho đã nhận lại, chỉ xuất từ tồn đã được ghi nhận và đủ điều kiện xuất. Lần giao mới chỉ chứa lượng chưa giao và có liên kết lần trước. |
| Kho nhận về | Hoàng sở hữu KHO-01 đến KHO-03. Nhân chuyển ID phiếu giao, ID lần giao, kho đích và các tem dự kiến. Kho trả ID phiếu nhận, kết quả theo tem, thời điểm bàn giao và mốc ghi sổ. |
| Chốt phần không giao | Nhân bàn giao cho Hải ID đơn/phiếu/lần giao, ID chứng từ kho nếu có, dòng đơn, lô, lượng chốt ngừng giao, giá gốc phân bổ và lý do. Hải sở hữu điều kiện đối soát TC-01 và các tác vụ tài chính. |

Retailer chỉ ghi nhận cho đơn của mình. Điều phối được cấp quyền có thể ghi sự cố khi retailer vắng mặt và lưu người ghi nhận thực tế. Kho mới xác nhận hàng đã về. Hồ sơ khiếu nại sau nhận thuộc phạm vi của Hải.

Ví dụ kho A xuất 10 thùng. Retailer giữ 6 và trả 4 ngay tại điểm giao. Lần giao ghi 6 tem đã nhận và 4 tem vẫn do xe giữ. Nếu kho khác đã giao xong, số lượng và lịch sử của kho đó giữ nguyên. Sau khi xử lý 4 thùng, phần giao A có thể giao lại hoặc bàn giao đối soát đúng lượng chốt ngừng giao.

Mỗi kết quả giao và bàn giao cần khóa chống gửi lặp theo phiếu và lần giao. Thay đổi cạnh tranh kiểm tra phiên bản. Phiếu đã có biên nhận hoặc ngoại lệ từ trước vẫn được đọc theo lịch sử. Không diễn giải lỗi giao cũ thiếu dữ liệu như đã giao đủ hoặc kho đã nhận.

## Phạm vi tích hợp

Luồng trên xe cho phép lên lịch khi toàn bộ thùng chưa giao vẫn trên xe gốc. Điều phối bắt đầu lần giao mới khi đến lịch. Retailer chỉ quét thùng còn lại. Biên nhận hoàn chỉnh tổng hợp cả thùng đã bàn giao trước đó. Trường hợp đã ghi thất lạc cần xử lý chênh lệch trước.

KHO-01 đến KHO-03 dùng một phiếu hàng về cho chuyến giao lỗi và hậu mãi. Phiếu dùng tem và kho từ chứng từ nguồn. Kho phân loại từng tem và ghi sổ một lần. Hàng cách ly giữ vị trí và lý do ở phiếu nhận, nằm ngoài tồn khả dụng. Quản trị viên ghi nhận tiêu hủy sau khi xác minh xử lý hàng thật. Phiếu thu hồi phân biệt đã lấy hàng với kho đã ghi sổ.

Hạn gửi yêu cầu tính từ biên nhận theo cấu hình hiện hành. Giá trị bằng 0 hoặc chưa cấu hình đóng quyền gửi sau xác nhận biên nhận. Trong hạn, retailer có thể gửi với đơn công nợ đã thu một phần hoặc thu đủ. Hàng hỏng nằm trong lượng đã nhận. Thiếu cả lô có thể đối chiếu từ dòng phiếu nhận và mã phân bổ. Hồ sơ đã duyệt trước khi bổ sung phiếu kho tiếp tục dùng quy trình xác nhận cũ nếu chưa lập phiếu hàng về.

Phương án tài chính giữ giá và ưu đãi của phần đã bàn giao, giảm nghĩa vụ theo lượng đủ điều kiện. Phần chưa thu được cấn trừ. Phần thực thu dư mới được tạo phiếu hoàn tài chính và chỉ ghi đã hoàn sau xác minh. Trạng thái hoàn tiền được theo dõi riêng với trạng thái hoàn tất đơn. Hệ thống định kỳ tiếp tục xử lý hồ sơ khi kho ghi sổ hoặc phần giao cuối đã hoàn tất.

Giao bù và đổi hàng sử dụng phiếu giao liên kết hồ sơ hậu mãi. Kho xuất đúng sản phẩm và chỉ xuất phần chưa giao theo kết quả thực tế. Nếu chuyến thay thế thất bại, dùng quy trình ghi kết quả giao và phiếu hàng về. Sau khi chốt chuyến thất bại, hồ sơ có thể xuất chuyến tiếp theo cho lượng còn thiếu. Giao bù và đổi hàng giữ nguyên nghĩa vụ thanh toán của đơn gốc.

Khi toàn bộ hàng chưa bàn giao thất lạc, điều phối lập biên bản từ các tem đã báo mất và lưu lý do cùng bằng chứng. Quản trị viên xem biên bản và xác nhận xe hết hàng phải bàn giao. Sau xác nhận, điều phối có thể dùng lại xe và tài xế. Tem giữ trạng thái thất lạc và biên bản không ghi tăng tồn kho.

Khi phiếu hàng về đã ghi sổ hoặc biên bản thất lạc đã được xác nhận, kho chọn phần giao gốc trong mục Xuất kho và quét các tem tồn khả dụng. Mỗi lần xuất tạo một phiếu giao riêng, liên kết đơn và phần giao gốc. Có thể xuất từng phần trong giới hạn còn thiếu theo sản phẩm. Điều phối phân xe cho phiếu mới. Nếu chuyến mới thất bại, chốt kết quả chuyến đó trước khi xuất tiếp. Sau khi giao đủ, hệ thống chốt phần giao gốc. Nếu ngừng giao, chỉ phần còn thiếu sau các lần nhận được đối soát theo giá gốc.

Với hồ sơ đổi hàng có phiếu thu hồi ghi sổ 0 thùng, điều phối có thể hẹn thu hồi lại. Quản trị viên có thể đóng hồ sơ với lý do hoặc miễn thu hồi có bằng chứng để kho xuất trong hạn mức được duyệt. Phiếu đã chốt và lịch sử nghiệp vụ lưu số thực tế là 0. Khi mở lại phiếu để thu hồi, hệ thống lưu kết quả lần trước trong nhật ký.

Retailer có thể mở khiếu nại hàng hỏng hoặc trả hàng từ phiếu giao lại đã có biên nhận và chọn đúng tem gặp vấn đề. Hệ thống lưu tem và lô thực tế cùng phần phân bổ giá gốc, kể cả khi kho giao từ lô khác. Hạn mức dùng chung theo phân bổ gốc và được kiểm tra khi gửi và khi duyệt. Phiếu giao lại cũ được đối chiếu từ lịch sử xuất, kết quả giao và biên nhận còn lưu.


Phiếu nhập nhà máy đã báo thiếu cho phép ghi sổ phiếu nhập bổ sung từ các tem thiếu đến muộn hoặc từ pallet thay thế đã xuất đúng kho. Số thùng nhận đạt giảm số thiếu còn mở trên phiếu gốc. Biên bản ban đầu và mỗi phiếu bổ sung được lưu riêng.

Nút tạo yêu cầu trên chi tiết đơn dựa trên các phần giao còn đủ điều kiện khiếu nại. Nếu chỉ một phần đủ điều kiện, app tự chọn phần đó. Nếu nhiều phần đủ điều kiện, retailer chọn phần giao. Việc chốt công nợ và hoàn tiền vẫn chờ sổ thanh toán của đơn sẵn sàng.

Kho có thể kiểm đếm một phần tem gộp trên phiếu đã duyệt thu hồi. Khi ghi nhận, tem được tách theo số thực nhận đạt, cách ly và phần còn ở retailer. Mã tem cho phần còn lại hiện trên app và giữ liên kết với biên nhận, lô và giá phân bổ gốc. Khi hẹn thu hồi lại, phiếu giữ lũy kế thực nhận và chỉ chốt tài chính sau khi hoàn tất.
