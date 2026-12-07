# De6.Booking.Persistence

Phụ trách: Huy, phối hợp Domain và Cluster.Control.

Schema hiện hành3: migration003 thêm expiry nullable/trạng thái EXPIRED, giữ legacy hold NULL và nguyên bytes event/result/hash/authority. InitializeAsync nâng rõ ràng trong transaction sau kiểm checksum/node/dataset; startup chỉ probe, không tự nâng. Active manifest cũ phải hoàn tất đúng binary trước migration.

SqlBookingStore ghi projection/log/result/cursor nguyên tử, ACK sau commit. DecideAndApplyAdmittedAsync nhận serving stamp từ adapter; append/replay có quyền riêng. Đọc cần gate/index khớp; reservations LEFT JOIN TicketId theo đủ identity và owner. Oracle/replay dùng DecisionUtc đã ghi, không dùng giờ follower.

ProbeStartupAsync chỉ retry SELECT-only, tối đa3attempt/60s; mutation không được tự retry transaction bằng identity khác. Chạy `./scripts/test-huy-sql.ps1`: fullSQL +expiry +migration +Host SQL probes trên fixture riêng. Không reset data LAN để áp dụng bản sửa.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
