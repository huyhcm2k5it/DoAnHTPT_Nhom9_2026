# De6.Booking.Domain

Phụ trách: Gia Quân, phối hợp Huy và Đức An.

CommandCoordinator tuần tự hóa mutation và đọc Stable. Stamp Generation/Epoch/LeaderId được chụp khi enqueue, kiểm lại tại admission/publish; tác vụ cũ không phá Maintenance sau recovery cùng epoch. Lượt quét expiry cũng lấy cùng mutex để không tranh snapshot lease với lệnh ghi.

ExpiringBookingDecisionEngine quyết định thuần trên state và UTC được SQL cấp sau khóa/đọc. HOLD mới giữ60giây; CONFIRM tại/beyond deadline không phát vé; EXPIRE nội bộ dùng identity đã lưu. Public Submit và public codec chỉ nhận HOLD/CONFIRM/CANCEL. Early/obsolete expiry không tạo event/result. Domain không tự cấp quyền Primary hoặc trừ tiền.

Các regression nằm trong Domain.UnitTests (có fake I/O/clock và Control thật); chúng không thay SQL/TLS/LAN acceptance.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
