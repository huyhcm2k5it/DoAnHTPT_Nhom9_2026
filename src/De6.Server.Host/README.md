# De6.Server.Host

Composition root của cả nhóm.

Host dùng cấu hình node/dataset và SQL local; khởi động probe schema3/checksum/durability rồi ở RECOVERING. Startup retry SELECT-only bounded, không cấp authority và không tự migration. Runtime TCP/TLS ghép client/peer dispatch, session, coordinator, SQL, Bully, replica và admin recovery.

HoldExpiryWorker chạy cùng vòng đời Host, đọc ứng viên qua coordinator mutex rồi gửi InternalExpiryCommand cùng queue/Apply/replication; worker không UPDATE SQL trực tiếp. Background SQL/backup probes có generation guard để phản hồi cũ không phá recovery.

Chạy qua `scripts/start-server.ps1` đúng NodeId/ConfigPath; provisioning secrets/TLS riêng, không commit password/PFX. `--recover` cần operator mTLS/request/run/checkpoint; không tự promote chỉ vì timeout. --check offline và --check-sql chỉ xác minh, không mở bán.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
