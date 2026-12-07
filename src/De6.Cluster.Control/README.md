# De6.Cluster.Control

Phụ trách: Đức An, phối hợp Huy/Gia Quân.

ClusterControl là gate chung cho coordinator và SQL. Boot luôn RECOVERING; lease kiểm role/authority/index, activation cần verified manifest/schema3 và đúng prefix. Serving generation là stamp process-local để freeze/activation vô hiệu công việc cũ kể cả epoch không đổi. Storage fault thật dưới lease vẫn đóng quyền.

Host đã ghép Control với SQL, election, TCP/TLS và RecoveryOperator. Promotion có operator mTLS, fencing primary cũ, audit hai survivor, manifest stage/readback/complete; Bully chỉ chọn ứng viên. Rejoin/catch-up giữ authority source đã audit và không tự giành Primary khi S3 trở lại. Completed manifest schema2 được đọc/hash lịch sử nhưng không activate binary schema3.

Control unit và SQL integration kiểm các phần riêng; physical fencing/Wi-Fi ba máy vẫn cần vận hành/record thật.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
