# Migration có phiên bản

001_initial.sql tạo bảy bảng nghiệp vụ gốc. 002_recovery_manifest.sql thêm manifest phục hồi, schema2. 003_hold_expiry.sql nâng schema3, thêm expiry nullable và trạng thái EXPIRED. Runner `SqlDatabaseBootstrap` tạo DB mới hoặc nâng schema1/2 lên3 trong transaction sau kiểm version/checksum/node/dataset; không seed lại dữ liệu đã nhận diện, không sửa event/result/hash/authority cũ. Legacy HELD giữ expiry NULL. Manifest cũ đang active bị từ chối nâng; completed manifest vẫn đọc/hash lịch sử được, không activate schema3. Không sửa migration đã công bố hoặc tự chạy raw DDL. Xem [Recovery V13](../../docs/operations/RECOVERY_V13.md) trước khi nâng đồng bộ các Host/DB LAN.

Xem [runbook Huy](../../docs/implementation/HUY_WEEK1_RUNBOOK.md). Không chạy lặp file DDL thô trong SSMS; dùng runner để có kiểm tra version/idempotence.
