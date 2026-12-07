# De6.Cluster.Election

Phụ trách: Đức An.

Bully làm việc trên ba member S1/S2/S3 đã cấu hình; node ID lớn hơn trong tập đủ điều kiện là ứng viên. Heartbeat từng peer có vòng độc lập, tối đa một lời gọi đang chờ/peer; epoch/round phân biệt kết quả cũ.

Kết quả bầu không cấp ServingEnabled và không tự promote khi partition/timeout. Recovery cần fencing, prefix/audit và manifest riêng. Node boot/rejoin chưa đủ điều kiện không được dùng như một bản sao khỏe chỉ vì online.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
