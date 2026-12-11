# Kiểm thử và bộ demo chính thức

Nhóm dùng **15 ca demo** tại [TEST_MATRIX](../docs/testing/TEST_MATRIX.md):

- **10 ca Dashboard:** T07, T08, T10, T11, T16, T17, T18, T20, T22, T29.
- **5 ca thao tác tay:** T01, T02, T03, T04, T09; xem [hướng dẫn](../docs/testing/MANUAL_DEMO_TESTS.md).

Mã ca giữ nguyên để đối chiếu code và bằng chứng. Danh sách mở rộng trong lịch sử Git hoặc báo cáo cũ không phải danh sách demo hiện hành. Unit, SQL, TLS, expiry và các hồi quy kỹ thuật vẫn được giữ; chúng không làm tăng số ca demo.

## Hồi quy kỹ thuật

Chạy `./scripts/test.ps1 -Configuration Release` từ repository. Script build solution và chạy các executable harness smoke/unit; assertion lỗi trả exit code khác 0. Các harness này không được tự khám phá bằng `dotnet test`.

- `unit/`: canonical bytes/hash, Domain, gate, receipt, framing, SDK và pending identity.
- `integration/`: SQL thật, transaction Apply, stable reads, TLS, SDK, Agent/Host và UI.
- `fixtures/`: fixture dùng chung, expected bytes/hash và cấu hình kiểm thử.
- `evidence/`: dùng [mẫu evidence](evidence/TEMPLATE.md), loại secrets trước khi chia sẻ; lưu runtime artifact lớn ngoài source.

SQL chạy riêng bằng `scripts/test-huy-sql.ps1`; các fixture SQL có chính sách tạo/dọn DB test riêng theo harness. Startup `-Check` chỉ xác minh cấu hình. Build hoặc smoke xanh không đồng nghĩa các ca nghiệp vụ/chịu lỗi đã đạt trên LAN.

## Chạy 10 ca Dashboard

Local: `./scripts/test-demo-local.ps1 -Case ALL -ApprovePrimary`. Lệnh tạo profile thử LOCAL mới, không cấp quyền cho cụm LAN thật. Dashboard cũng cho chọn đúng 10 mã này ở tab Local/LAN.

LAN: theo [LAN_QUICKSTART](../docs/operations/LAN_QUICKSTART.md), sau đó [hướng dẫn Dashboard](../docs/operations/DEMO_CONTROL_LAN.md). Mỗi ca dùng DB riêng; không trộn giao dịch tay với các bước tự động.

Năm ca tay dùng chế độ **Bán vé thủ công** và quầy WinForms. Người chạy/reviewer ghi kết quả theo [mẫu record](../docs/testing/TEST_RECORD_TEMPLATE.md); không tự suy PASS từ màu ghế hoặc trạng thái Agent READY.

## Phân công và bằng chứng

Chủ trì/phối hợp từng ca nằm trong TEST_MATRIX; phần module theo [phân công nhóm](../docs/team/Phan_Cong_Nhom9.md). Huy phụ trách SQL/oracle, Gia Quân phụ trách Domain/coordinator/receipt, Đức An phụ trách authority/recovery, Văn Khoa phụ trách client/transport.

Giữ nguyên kết quả các báo cáo trước đó, kể cả FAIL/BLOCKED và giới hạn local/loopback. Chỉ ghi PASS của một lượt ba laptop khi có log, SQL, topology và record đúng lượt; số assertion không phải số ca demo.
