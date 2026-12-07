# De6.Cluster.Replication

Phối hợp: Gia Quân (sender), Huy (receiver/SQL), Đức An (gate/peer identity).

Primary gửi cùng event bất biến tới backups. Chỉ FINAL sau local durable apply và receipt của ít nhất một backup đúng NodeId/epoch/index/EventId/hash. Sender chờ các attempt trong deadline hữu hạn để phát hiện fatal conflict ngay cả khi peer kia ACK; GAP/mất mạng một peer không tự thành conflict.

Mất receipt giữ event/identity và đối soát nền 1/2/4/8/15giây+jitter, không chạy Decide lại. Pending transition/reference và generation guard không cho completion cũ phá freeze. Receiver duplicate ACK lại không Apply lần2; replay tách quyền APPEND hiện hành. Backup thiếu prefix dùng catch-up/Rejoin có kiểm soát.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
