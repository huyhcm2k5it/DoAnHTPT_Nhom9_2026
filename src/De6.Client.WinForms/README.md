# De6.Client.WinForms

Phụ trách: Văn Khoa. MainForm chính sau LoginForm, dùng SDK thật nếu không truyền --demo.

Sơ đồ10ghế có nhãn AVAILABLE/HELD/SOLD và pending/UNKNOWN riêng. Hold mới hiện countdown60giây; về0 chờ server giải phóng. Nút Xác nhận mua ghi mô phỏng, không chuyển tiền. Danh sách reservation/vé hiện full TicketId, ô readonly và copy; mở client mới tra lại từ server.

Hàng nút được bố trí để đủ thấy tại cửa sổ tối thiểu; stale khóa thao tác. Trace/số liệu nằm trong runtime data của quầy. --demo là cụm giả lập riêng, không dùng chứng nhận SQL/TLS/LAN hoặc expiry production.

`./scripts/start-client.ps1 -ClientId 1 -Configuration Release -NoBuild` dùng config/lan; cần pin/credential provision riêng. Client có thể ở máy thứ4 trong khi S2 chỉ chạy Host, không cần SQL trên máy quầy riêng.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
