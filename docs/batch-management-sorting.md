# Sắp xếp danh sách lô hàng

GraphQL `entities.managedBatches` áp dụng phạm vi truy cập và bộ lọc lô hàng trước khi phân trang. Khi có `order`, resolver trả query chưa sắp xếp để middleware `UseSorting` áp dụng đúng thứ tự yêu cầu. Không đặt `OrderBy(Id)` trước sort do client gửi.

Web gửi `order: [{ expirationDate: ASC }, { id: DESC }]` khi chọn HSD tăng dần, và `expirationDate: DESC` khi chọn giảm dần. `id` là khóa phụ cho các lô cùng HSD, giúp phân trang ổn định. Sắp theo mã lô cũng dùng cùng cơ chế. Khi bỏ `order`, truyền null hoặc danh sách rỗng, backend giữ mặc định `id ASC` như trước.

Không đổi tên trường, DTO, quyền truy cập, `issuableOnly` hoặc cách tính trạng thái lô. Không thay đổi dữ liệu hay schema database; không migration/seed. Các resolver khác giữ nguyên hành vi hiện tại.
