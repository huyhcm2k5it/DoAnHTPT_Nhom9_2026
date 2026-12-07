# De6.Transport.Tcp

Phụ trách: Văn Khoa, phối hợp Đức An về identity/TLS.

TCP length-prefix và JSON envelope có version; frame tối đa1MiB, hỗ trợ frame chia/gộp, EOF và hủy I/O. Production Host/client/peer/operator dùng TLS; quầy không truy cập SQL trực tiếp.

Client kiểm pin/tên SAN/thời hạn; peer pin gắn NodeId; operator mTLS/pin riêng. Timeout/mất phản hồi không chứng minh chưa Apply; SDK phải giữ identity/pending và tra lại. Không đưa callback bỏ xác thực vào bản demo thật.

Deadline LOGIN/idle sau handshake và admission riêng cho kết nối chưa đăng nhập là phần hardening còn lại tại thiết kế15.3, chưa được nhận là hoàn tất.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
