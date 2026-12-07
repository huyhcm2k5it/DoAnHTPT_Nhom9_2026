# De6.Contracts

Hợp đồng chung, Gia Quân phối hợp cả nhóm.

StorageSchema.CurrentVersion=3; HoldPolicy.DurationSeconds=60. Public wire envelope/command/result giữ v1, event mới v2 có Origin/DecisionUtc. Nullable expiry metadata bị bỏ khi null để giữ canonical bytes event1/digest legacy. Seed literal có tên phiên bản cũ là dữ liệu hash bất biến, không được đổi khi sửa tên thiết kế.

CommandHash nội bộ lowercase chuẩn; invalid/uppercase bị từ chối trước event. Public BookingCommandCodec chỉ nhận HOLD/CONFIRM/CANCEL và khóa payload/identity pending. InternalExpiryCommand không phải public RPC. ReservationReadRow có ExpiresAtUtc/TicketId, không gửi ExpiryRequestId nội bộ.

Manifest canonical giữ format hiện hành vì SchemaVersion đã nằm trong hash; activation V13 yêu cầu schema3. ServingAuthorityStamp chỉ ở trong process, không serialize thành quyền từ client. Không tự sửa DTO/enum/hash ở một module riêng.

Thiết kế: [V13](../../docs/De6_Thiet_Ke_Trien_Khai_V13.md). Vận hành: [Recovery V13](../../docs/operations/RECOVERY_V13.md). Bằng chứng/giới hạn: [kiểm chứng](../../docs/testing/V13_VERIFICATION.md).
