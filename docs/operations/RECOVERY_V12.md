# Chạy local và recovery V12

Dùng .NET 10 và SQL Server local cho mỗi Host. Giao diện thật và `--demo` cùng dùng MainForm/K6; chỉ chế độ thật chứng minh đường đi qua Host/SQL. Script test mặc định chạy toàn bộ unit/contract/framing/TLS/K6. Thêm `-Sql` để chạy integration trên các DB tạm do test tự tạo.

## Chuẩn bị local

Từ thư mục repository:

```powershell
dotnet build
# Chỉ tạo vào thư mục mới; công cụ hỏi password PFX và ba tài khoản A/B/C.
dotnet run --file scripts/PrepareDe6Tls.cs -- data/tls
```

Công cụ tạo chứng thư ba node, chứng thư admin riêng, account PBKDF2, `client-pins.json`, `admin-bootstrap.json`. Thư mục này chứa private key; cấp mỗi máy server chỉ PFX của chính node và JSON tương ứng, máy client chỉ file pin. PFX admin giữ trên máy người vận hành. Khi chuyển máy phải sửa `certificatePath` và `adminCertificatePath` thành đường dẫn trên máy nhận. Không cần nhập password SQL: kết nối SQL dùng Windows Authentication trên từng máy Host.

Đọc `sql.database` của `config/local/s1.json`, s2, s3 và khởi tạo từng DB theo đúng NodeId. Script init chỉ khởi tạo schema được nhận dạng, không xóa dữ liệu cũ:

```powershell
foreach ($node in 1..3) {
    $cfg = Get-Content -Raw "config/local/s$node.json" | ConvertFrom-Json
    ./scripts/init-huy-sql.ps1 -NodeId $node -Database $cfg.sql.database -SqlServer $cfg.sql.server
    if ($LASTEXITCODE -ne 0) { throw "SQL init S$node failed" }
}
```

Đặt password PFX trong biến môi trường của terminal đang chạy (không lưu vào file config): `DE6_TLS_CERTIFICATE_PASSWORD`, và trên máy vận hành `DE6_ADMIN_CERTIFICATE_PASSWORD`. Cả hai dùng password PFX đã nhập khi provision.

```powershell
./scripts/local-cluster.ps1 -Action Start
# Ba Host mở listener trong RECOVERING, chưa nhận đặt vé.
dotnet run --project src/De6.Server.Host --no-build -- --config config/local/s1.json --recover data/tls/admin-bootstrap.json
$env:DE6_CLIENT_TLS_PINS = (Resolve-Path data/tls/client-pins.json).Path
./scripts/start-client.ps1 -ClientId 1
```

Bootstrap chỉ dành cho ba DB seed chưa có authority. Khi đã có lịch sử, dùng recovery bên dưới; không dùng bootstrap để khôi phục dữ liệu đặt vé.

```powershell
./scripts/local-cluster.ps1 -Action Status
./scripts/local-cluster.ps1 -Action Stop
```

Stop chỉ dừng PID do script ghi lại khi PID, thời điểm khởi động và command line đúng Host của repo. Log từng node nằm trong `data/local-run`. Script không dừng SQL Server hay tiến trình khác.

## Promotion, rejoin và restart

Mỗi lần recovery cần file request riêng, RunId UUID không rỗng và đủ pin ba server. Ví dụ promotion từ S3 sang S2:

```json
{
  "runId": "11111111-1111-4111-8111-111111111111",
  "kind": "Promotion",
  "participants": [1, 2],
  "candidateNodeId": 2,
  "adminCertificatePath": "C:\\de6-runtime\\admin.pfx",
  "operatorId": "group-operator",
  "serverPins": {"1": "SHA256_S1", "2": "SHA256_S2", "3": "SHA256_S3"},
  "fenceEvidenceReference": "run-log-20261129-stopped-isolated-S3"
}
```

Người giữ chứng thư admin phải thực sự dừng/cô lập primary cũ trước khi ký xác nhận `fenceEvidenceReference`. Code xác thực chứng thư người vận hành và buộc danh tính khớp manifest; chuỗi evidence là xác nhận của người vận hành tin cậy, không phải phép đo tự động tình trạng mạng/vật lý. Timeout/Bully không được chuyển thành bằng chứng fence. Không có evidence thì promotion bị từ chối.

Chạy cùng lệnh `--recover <request.json>`. Hai survivor được đóng và audit, so sánh từng prefix, replay từ log dài hơn nếu tương thích; sau đó stage, đọc lại, complete, đọc lại và activate backups trước primary. Node chưa xong giữ đóng. Không có thao tác ghi trực tiếp vào DB của máy khác.

Rejoin dùng `kind: "Rejoin"`, `participants: [2,3]`, `sourceNodeId: 2`, `returningNodeId: 3`, bỏ candidate và fence. Source phải là primary theo accepted authority và được freeze ở K. Sau khi restart cả hai máy, cùng workflow rejoin có thể xác minh lại authority và prefix đang lưu; process mới không tự mở gate từ SQL.

Decision được ghi bền vào `<request.json>.checkpoint.json` trước replay/staging. Nếu ngắt giữa chừng, chạy lại **cùng request, RunId và checkpoint**; không tạo run mới để vượt qua một manifest chưa hoàn tất. Sau khi recovery đã xong và có lệnh mới, bắt đầu run mới. Lỗi không bảo đảm rằng mọi node đã được freeze nếu máy chưa kết nối được; luôn xem log trạng thái từng participant.

## Nhánh phân kỳ và RepairPlan

Rejoin từ chối lịch sử dài hơn/phân kỳ. Chỉ khi người vận hành chọn rõ lịch sử source làm chuẩn mới thêm `repairPlan` vào request, với `runId`, `datasetId`, `nodeId` của returning node, `observedIndex`, `observedHeadHash`, `observedBusinessDigest`, `operatorId` và `reason`. Hai hash là base64 của 32 bytes; giá trị phải đúng bằng báo cáo frozen đang audit. Dùng API `ADMIN_FREEZE` với chứng thư admin để lấy history trước khi lập plan; không đoán hash từ chỉ số log.

Host archive toàn bộ tám bảng cùng RepairPlan, flush xuống đĩa rồi đọc lại và kiểm hash/số dòng, trước khi reset log/projection về seed. Archive nằm trong `<DataDirectory>/archives/sN-<RunId>.archive.json`; giữ nguyên DatasetId/NodeId/schema/authority. Sau đó replay lại source, audit và manifest như rejoin thường. Archive không bị tự xóa. Nếu archive hoặc readback lỗi, transaction reset không commit và gate vẫn đóng. Không có repair tự động theo timeout. Công cụ dừng nếu lịch sử không audit được; trường hợp hỏng immutable log cần điều tra riêng, không reset âm thầm.

## Chuyển sang LAN

Mỗi server máy riêng chạy SQL local với NodeId tương ứng; sửa `nodes.host` thành địa chỉ LAN thật trong mọi config server/client và giữ nguyên membership/DatasetId. Sinh TLS với membership đó:

```powershell
dotnet run --file scripts/PrepareDe6Tls.cs -- data/tls-lan config/lan/s1.json
./scripts/start-server.ps1 -NodeId 1 -ConfigPath config/lan/s1.json
./scripts/start-client.ps1 -ClientId 1 -ConfigPath config/lan/c1.json
```

Cấu hình `DE6_HOST_TLS_CONFIG` trên từng máy server và pin client trên từng máy quầy. Chứng thư sinh chứa SAN của các host trong membership; đổi IP/hostname thì provision và cập nhật pin đồng bộ. Mở các cổng client/peer tương ứng trên LAN theo chính sách máy nhóm. Chạy recovery từ một máy admin có thể kết nối peer port của các participant.

Nghiệm thu cần ba Host/SQL trên ba máy và ba quầy trên hai máy còn lại. Ghi T01–T36 bằng trace/oracle/hash ở cùng K. Các test loopback ở một máy và fake cluster không thay cho bằng chứng LAN này.

## Sửa lỗi timeout, pending và dữ liệu lớn (29/11/2026)

Client hủy kết nối cũ và trả kết quả bất định khi timeout/mất response; reconnect nằm ở lần thao tác/resolve tiếp theo. Tìm primary có deadline tổng 10 giây, mỗi endpoint tối đa 3 giây. Lỗi lưu trữ local hiển thị riêng: nếu xác minh chưa lưu và chưa gửi thì cho thử lại; nếu chưa rõ hoặc đã có thể gửi thì khóa ghế và giữ RequestId để kiểm tra lại. Không mở thao tác khi chưa khôi phục được pending lúc khởi động.

Sender không hủy backup chậm sau ACK đầu tiên: hai attempt chạy song song và chờ tối đa deadline 5 giây. Chỉ cần một receipt đúng để FINAL, nên khi backup kia treo có thể chờ tới 5 giây. GAP/ExpectedIndex được ghi trong log replication; không đồng nghĩa được tự bỏ qua event còn thiếu.

Catch-up có kiểm soát dùng chứng thư admin, với source là primary hiện hành:

```powershell
# Điền SourceNodeId đúng primary đang được chấp nhận; ví dụ S3 -> S2.
./scripts/catch-up.ps1 -SourceNodeId 3 -TargetNodeId 2 -RequestPath data/catch-up-s3-s2-run1.json
```

Script in đường dẫn request trước khi chạy. Nếu bị ngắt, chạy lại đúng lệnh/RequestPath để tiếp tục cùng RunId. Sau khi run hoàn tất và có lịch sử mới, chọn RequestPath mới. Không tạo run mới để bỏ qua manifest dở dang. CatchUp dùng cùng cơ chế Rejoin: freeze, so sánh prefix, replay, audit, stage/readback/complete/activate. Nó không tự promote và không tự archive nhánh phân kỳ. Không cần dừng/cô lập writer cũ khi chỉ catch-up theo authority hiện hành; promotion vẫn cần fence như trên.

ADMIN_FREEZE trả summary; ADMIN_HISTORY_PAGE lấy tối đa 256 checkpoint/trang, cùng RunId/K. Operator chỉ dùng history sau khi ghép đủ, kiểm index/chain/head/digest. GET_MY_RESERVATIONS trả tối đa 128 hàng/trang, nextCursor ràng buộc DatasetId/Epoch/K/OwnerId; SDK tự ghép và hủy toàn bộ kết quả khi mốc thay đổi. UI thử lại cả cặp seats/reservations tối đa hai lần rồi đánh dấu stale. Frame vẫn tối đa 1 MiB; các trang mục tiêu dưới 256 KiB.

Cần dùng Host, operator và client cùng bản build mới vì hợp đồng ADMIN_FREEZE và reservations đã chuyển sang phân trang. Giữ dữ liệu SQL, file pending và chứng thư hiện có; không chạy lại seed/bootstrap để áp dụng bản sửa. Đóng các tiến trình đồ án trước khi build lại DLL đang dùng.

## Kết quả từ chối, conflict và follower lag

Các mã RESERVATION_NOT_FOUND, NOT_OWNER, RESERVATION_SEAT_MISMATCH, RESERVATION_CANCELLED và TICKET_NOT_CANCELLABLE có reservationId/ticketId null trong BusinessResult. Chúng là NO_CHANGE được lưu và nhân bản như lệnh thành công; không đóng gate. OK_CANCELLED/ALREADY_CANCELLED giữ reservationId; OK_SOLD/ALREADY_CONFIRMED giữ cả reservationId và ticketId.

Nếu một backup xác thực trả CONFLICT/PrefixConflict hoặc InvariantViolation, primary giữ event local để điều tra, đóng gate và không công bố FINAL kể cả backup còn lại ACK. Quy tắc áp dụng cả lần gửi đầu và reconciliation. GAP hoặc mất kết nối với một backup không tự được coi là xung đột lịch sử; vẫn có thể FINAL với ACK đúng từ backup còn lại.

GET_CLUSTER_STATUS.followerLag là số entry chậm nhất trong hai backup, dựa trên các phản hồi CHECK_BACKUP xác thực cùng authority gần đây (dưới 5 giây). Nếu thiếu một mốc, peer mất kết nối, authority khác hoặc dữ liệu quá hạn, giá trị là null; UI hiển thị `lag ?`. Backup và node không phục vụ primary cũng trả null vì chưa đo vị trí primary. Đây là telemetry của mốc đã quan sát, không thay hash/digest/oracle hay chứng nhận mọi bản sao vẫn sống. SDK chấp nhận null và dùng gate/authority để định tuyến; cần cập nhật Host và client cùng bản build.
