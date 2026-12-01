# Chạy LAN và recovery V12

Ứng dụng dùng ba máy LAN, mỗi máy một Host và một SQL Server local.
S1 dùng de6_S1, S2 dùng de6_S2, S3 dùng de6_S3.
Các script khởi động mặc định chọn config/lan.
Hướng dẫn cài đặt, seed, TLS, firewall, khởi động và bootstrap nằm trong
[config/lan/README.md](../../config/lan/README.md).

Hiện IP S3 đang để trống theo yêu cầu. Điền IP thật trong cả sáu config,
hoàn tất chứng thư/pin và tạo database trên từng máy trước khi kích hoạt cụm.
Công cụ SQL và seed chạy trên chính máy sở hữu database.
Host trao đổi dữ liệu qua peer TLS và đọc/ghi SQL cục bộ.

Sau khi cả ba Host mở listener, người vận hành cấp mật khẩu admin qua
DE6_ADMIN_CERTIFICATE_PASSWORD rồi chạy request Bootstrap của bộ TLS hiện hành.

```powershell
dotnet src/De6.Server.Host/bin/Release/net10.0/De6.Server.Host.dll --config config/lan/s1.json --recover data/tls-lan/admin-bootstrap.json
```

Bootstrap dành cho ba database seed. Nếu bị gián đoạn, tiếp tục cùng request,
RunId và checkpoint. Với lịch sử đã có, dùng các quy trình dưới đây.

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

Nghiệm thu dùng ba Host/SQL trên ba máy LAN và một quầy trên mỗi máy. Ghi T01–T36 bằng trace/oracle/hash ở cùng K. Các test loopback ở một máy và fake cluster không thay cho bằng chứng LAN này.

## Sửa lỗi timeout, pending và dữ liệu lớn (29/11/2026)

Client hủy kết nối cũ và trả kết quả bất định khi timeout/mất response; reconnect nằm ở lần thao tác/resolve tiếp theo. Tìm primary có deadline tổng 10 giây, mỗi endpoint tối đa 3 giây. Lỗi lưu trữ local hiển thị riêng: nếu xác minh chưa lưu và chưa gửi thì cho thử lại; nếu chưa rõ hoặc đã có thể gửi thì khóa ghế và giữ RequestId để kiểm tra lại. Không mở thao tác khi chưa khôi phục được pending lúc khởi động.

Sender không hủy backup chậm sau ACK đầu tiên: hai attempt chạy song song và chờ tối đa deadline 5 giây. Chỉ cần một receipt đúng để FINAL, nên khi backup kia treo có thể chờ tới 5 giây. GAP/ExpectedIndex được ghi trong log replication; không đồng nghĩa được tự bỏ qua event còn thiếu.

Catch-up có kiểm soát dùng chứng thư admin, với source là primary hiện hành:

```powershell
# Điền SourceNodeId đúng primary đang được chấp nhận; ví dụ S3 -> S2.
./scripts/catch-up.ps1 -SourceNodeId 3 -TargetNodeId 2 -RequestPath data/catch-up-s3-s2-run1.json -Configuration Release
```

Script in đường dẫn request trước khi chạy. Nếu bị ngắt, chạy lại đúng lệnh/RequestPath để tiếp tục cùng RunId. Sau khi run hoàn tất và có lịch sử mới, chọn RequestPath mới. Không tạo run mới để bỏ qua manifest dở dang. CatchUp dùng cùng cơ chế Rejoin: freeze, so sánh prefix, replay, audit, stage/readback/complete/activate. Nó không tự promote và không tự archive nhánh phân kỳ. Không cần dừng/cô lập writer cũ khi chỉ catch-up theo authority hiện hành; promotion vẫn cần fence như trên.

ADMIN_FREEZE trả summary; ADMIN_HISTORY_PAGE lấy tối đa 256 checkpoint/trang, cùng RunId/K. Operator chỉ dùng history sau khi ghép đủ, kiểm index/chain/head/digest. GET_MY_RESERVATIONS trả tối đa 128 hàng/trang, nextCursor ràng buộc DatasetId/Epoch/K/OwnerId; SDK tự ghép và hủy toàn bộ kết quả khi mốc thay đổi. UI thử lại cả cặp seats/reservations tối đa hai lần rồi đánh dấu stale. Frame vẫn tối đa 1 MiB; các trang mục tiêu dưới 256 KiB.

Cần dùng Host, operator và client cùng bản build mới vì hợp đồng ADMIN_FREEZE và reservations đã chuyển sang phân trang. Giữ dữ liệu SQL, file pending và chứng thư hiện có; không chạy lại seed/bootstrap để áp dụng bản sửa. Đóng các tiến trình đồ án trước khi build lại DLL đang dùng.

## Kết quả từ chối, conflict và follower lag

Catch-up mặc định dùng bản Release. Script kiểm tra DLL trước khi hỏi mật khẩu hoặc tạo request. Có thể truyền -Configuration Debug khi chủ động dùng bản Debug.

Khi dừng host sau khi Apply có thể đã commit, quầy giữ kết quả UNKNOWN cùng RequestId. Recovery đối soát lịch sử rồi quầy GET_RESULT hoặc retry đúng lệnh. Các lệnh còn trong hàng đợi chưa gọi Apply trả CLUSTER_NOT_READY.

Quầy lưu bền vững hai lỗi kiểm tra đầu vào INVALID_COMMAND_FIELDS và INVALID_RESERVATION_ID vào lịch sử từ chối trước khi bỏ pending. Lỗi hết phiên tạo kết nối mới và đăng nhập lại. REQUEST_CONFLICT được đánh dấu bền vững trong pending để khóa gửi lại cho đến khi điều tra xong. Các lỗi chưa phân loại tiếp tục giữ pending để tra lại. Từ chối được lưu riêng với kết quả nghiệp vụ FINAL.

Các mã RESERVATION_NOT_FOUND, NOT_OWNER, RESERVATION_SEAT_MISMATCH, RESERVATION_CANCELLED và TICKET_NOT_CANCELLABLE có reservationId/ticketId null trong BusinessResult. Chúng là NO_CHANGE được lưu và nhân bản như lệnh thành công; không đóng gate. OK_CANCELLED/ALREADY_CANCELLED giữ reservationId; OK_SOLD/ALREADY_CONFIRMED giữ cả reservationId và ticketId.

Nếu một backup xác thực trả CONFLICT/PrefixConflict hoặc InvariantViolation, primary giữ event local để điều tra, đóng gate và không công bố FINAL kể cả backup còn lại ACK. Quy tắc áp dụng cả lần gửi đầu và reconciliation. GAP hoặc mất kết nối với một backup không tự được coi là xung đột lịch sử; vẫn có thể FINAL với ACK đúng từ backup còn lại.

GET_CLUSTER_STATUS.followerLag là số entry chậm nhất trong hai backup, dựa trên các phản hồi CHECK_BACKUP xác thực cùng authority gần đây (dưới 5 giây). Nếu thiếu một mốc, peer mất kết nối, authority khác hoặc dữ liệu quá hạn, giá trị là null; UI hiển thị `lag ?`. Backup và node không phục vụ primary cũng trả null vì chưa đo vị trí primary. Đây là telemetry của mốc đã quan sát, không thay hash/digest/oracle hay chứng nhận mọi bản sao vẫn sống. SDK chấp nhận null và dùng gate/authority để định tuyến; cần cập nhật Host và client cùng bản build.


## Đối soát nền và tương thích command sau đợt rà kiến trúc

Khi primary đã Apply nhưng chưa có ACK đúng, client nhận UNKNOWN và cụm đóng nghiệp vụ. Một worker tiếp tục gửi đúng event với backoff 1/2/4/8/15 giây, jitter tối đa 250 ms, timeout mỗi lượt replica 5 giây. Không chạy lại DecideAndApply, không bỏ event để nhận mutation khác. Khi có receipt hợp lệ trong cùng authority, gate công bố stable rồi quầy tra lại bằng RequestId/CommandHash ban đầu.

Mạng phục hồi sau hơn ba lượt retry không buộc restart primary. Nếu có PREFIX_CONFLICT/InvariantViolation, lỗi không tạm thời hoặc gate bị freeze, cần theo quy trình phục hồi có kiểm soát ở trên. Phản hồi cũ không được ghi đè trạng thái freeze. Shutdown hủy timer; lần boot sau vẫn RECOVERING và cần đối soát log/manifest.

GET_CLUSTER_STATUS bổ sung blockReason, queueDepth, replicationRetryCount và pendingReplication. Log đối soát có category, dataset/node/epoch/RequestId/EventId/LogIndex/attempt; không chứa mật khẩu hoặc session token. Bộ đếm retry reset khi khởi động lại tiến trình.

SDK kiểm tra nội dung pending khớp identity/hash cả khi ghi mới và khi đọc file v1. File sai được giữ để điều tra. Không xóa pending hoặc sửa RequestId để bỏ qua lỗi. GET_RESULT gửi CommandHash, Host báo conflict khi ID thuộc command khác; SDK giữ pending nếu FINAL không có hash khớp. Nâng Host và SDK cùng bản build, giữ nguyên SQL/pending/chứng thư. Mutation reply cũ vẫn được hỗ trợ nếu không kèm hash, BusinessResult v1 không đổi.

Heartbeat từng peer có vòng gửi riêng, tối đa một lời gọi đang chờ trên mỗi peer. Vòng phát hiện lỗi độc lập; khi một backup mất mạng, kiểm tra heartbeat giữa hai máy khỏe tiếp tục đều. Bully vẫn chỉ chọn ứng viên, không tự promote hoặc thay điều kiện cách ly writer cũ.


## Rà soát đồng thời Freeze và phản hồi replication ngày 02/12/2026

Khi xử lý lỗi vĩnh viễn hoặc conflict của event đang pending, kiểm tra event và kết thúc quyền đối soát là một thao tác nguyên tử trong Control. Nếu quản trị viên đã Freeze, thao tác đối soát cũ không ghi đè Maintenance hoặc xóa context phục hồi. Log replication_stale_reply cho biết phản hồi đã mất quyền thay đổi trạng thái. SQL event và điều kiện hai bản bền vững trước FINAL giữ nguyên. Đây là điều chỉnh đồng bộ tiến trình/luồng và phục hồi trong ND10/ND12, không thay quy trình Bully hoặc điều kiện fence.
