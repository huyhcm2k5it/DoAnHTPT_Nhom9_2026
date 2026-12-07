# De6.Client.Sdk

Phụ trách: Văn Khoa.

SDK đăng nhập qua TLS, tìm primary READY, persist pending trước gửi và resolve/retry cùng RequestId/hash/payload khi UNKNOWN. Response cũ không tự đổi routing authority hoặc kết quả. Pending conflict được giữ bền vững qua restart; mỗi process có store riêng và khóa file.

GET_MY_RESERVATIONS trả row có TicketId/ExpiresAtUtc theo owner từ server; LastResult giữ TicketId FINAL, client mới vẫn tra vé từ snapshot thay vì dựa cache resolved. Read-model pair phải cùng dataset/epoch/K; mốc đổi thì tải lại. Countdown60/1/0 theo server deadline, không tự AVAILABLE hoặc tạo hạn mới.

BookingController/GetActions khóa CONFIRM khi hết hạn và giữ phân biệt pending/stale/state. FileClientPendingStore có constructor đồng bộ; WinForms Program mở store ngoài UI SynchronizationContext. Không khởi tạo đồng bộ constructor đó trên UI thread trong helper.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
