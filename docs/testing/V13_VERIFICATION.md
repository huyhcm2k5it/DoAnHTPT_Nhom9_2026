# Kiểm chứng bản sửa V13 — 07/12/2026

Lượt rà sâu sau mốc bàn giao ban đầu, gồm dashboard chạy thật, tương tranh ba quầy, bán hết10ghế và HOLD qua đổi Primary: [ALL_FLOWS_REVIEW](ALL_FLOWS_REVIEW_2026-12-07.md). Số safeguards Demo sau sửa bổ sung là80; các số bên dưới ghi lượt kiểm chứng ban đầu.

Bản này đối chiếu baseline develop `76df9c6c013f09f966eb1f85edec44b290950d15` với nhánh `codex/de6-v13-booking-fixes`. Thiết kế hiện hành: [V13](../De6_Thiet_Ke_Trien_Khai_V13.md). Cách nâng cấp: [Recovery V13](../operations/RECOVERY_V13.md). Kết quả máy đọc được và ảnh đã loại thông tin cấu hình nằm trong [evidence](evidence/v13/summary.json).

## Thay đổi và kết quả cần quan sát

| Vấn đề | Hành vi sau sửa | Bằng chứng phù hợp |
| --- | --- | --- |
| Completion cũ ghi đè trạng thái sau freeze/recovery | Stamp process-local Generation/Epoch/LeaderId được chụp khi enqueue, kiểm ở admission và publish; completion lỗi cũ không phá Maintenance | Domain dùng Control thật, I/O điều khiển được; bốn ca recovery qua Host/SQL/TLS |
| Startup SQL dễ thất bại vì connect timeout ngắn | SELECT-only probe có budget tối đa 60 giây/ba lượt; không retry mutation hoặc che schema/node/durability sai | Policy tests và Host `--sql` kiểm đúng lý do rejection |
| Đã bán nhưng khó lấy mã vé sau mở quầy mới | Read row có TicketId đúng owner; MainForm hiện full mã, sao chép và tra lại từ server | SQL ownership/read tests, SDK và MainForm thật mở client mới |
| Giữ ghế không có hạn | HOLD mới lưu hạn 60 giây và identity expiry; primary gửi EXPIRE qua cùng coordinator/Apply/replication | Domain boundary tests, SQL lock-wait/replay/race/lost-ACK tests, MainForm chờ thời gian thật |
| Worker đọc expiry tranh SQL lease với mutation | Đọc danh sách đến hạn dùng cùng coordinator mutex, kiểm stamp và StableIndex | Hai regression scan/mutation và bộ SQL expiry chạy lại |
| Nút xác nhận dài làm cắt nút làm mới | Hàng nút bố trí hai dòng, đủ tại kích thước tối thiểu | MainForm thật kiểm bounds tại chiều rộng 1000 và 1136 |

CONFIRM chỉ mô phỏng chốt bán, không chuyển tiền. SOLD không bị CANCEL/EXPIRE thu hồi. CONFIRM tại đúng deadline bị từ chối; thời điểm quyết định lấy sau khóa/đọc SQL. Timer client không tự đổi ghế AVAILABLE. Retry và expiry dùng đúng identity đã lưu; kết quả HOLD lịch sử vẫn giữ nguyên sau khi reservation hết hạn.

## Kết quả đã chạy

| Nhóm | Kết quả | Phạm vi và giới hạn |
| --- | --- | --- |
| Build Release toàn solution | PASS, 0 warning / 0 error | .NET SDK 10.0.404, Windows |
| 12 harness smoke/unit | 12/12 PASS | Domain 211/211; Client K6 44/44; Cluster.Control 28/28; Demo safeguards 74; các harness còn lại exit 0. Có fake clock/I/O/cluster trong unit |
| SQL integration đầy đủ | PASS | SQL Server thật, transaction/oracle/receiver/recovery và ba Host TLS fixture; cùng một máy và SQL instance |
| SQL expiry | PASS sau sửa scan mutex | Boundary 59/60 giây, CONFIRM chờ lock qua deadline, expiry sớm/cũ, SOLD, giờ follower khác, ba replica, race CONFIRM/EXPIRE, mất ACK và retry |
| SQL migration | PASS | Nâng schema1/2 lên3, giữ legacy bytes/identity/result/authority; từ chối checksum/identity/run active sai; database thử riêng |
| Host SQL probes | PASS, 0 failure | Schema/checksum/durability/cursor rejection có kiểm lý do; không đổi authority |
| Bốn ca recovery regression | 4/4 PASS, 20 kiểm tra | Kịch bản dừng/khôi phục trên process và SQL fixture; không phải tắt laptop/mất Wi-Fi thật |
| Agent giao thức LAN trên loopback | 10/10 PASS, 134 kiểm tra | T07/T08/T10/T11/T16/T17/T18/T20/T22/T29; ba Agent/Host/endpoint trên một máy, không chứng nhận ba laptop |
| MainForm thật, SDK/TLS/SQL | PASS 45 kiểm tra | HOLD/CANCEL/CONFIRM, full TicketId, client mới tra vé, chờ đủ 60 giây cho expiry, ba SQL replica có cùng lịch sử; thêm kiểm bố trí nút |
| Mô hình hữu hạn Python | Xem kết quả model riêng | Hai ghế, hai owner, lịch sử giới hạn; không mô hình TTL/schema3 và không chứng minh C#/SQL/TLS |
| Ba laptop LAN vật lý | CHƯA CHẠY trong lượt này | Cần nghiệm thu trên cùng build, schema3 và cấu hình/chứng chỉ hợp lệ |

Không cộng số lần chạy lại thành số test độc lập. Các số assertion unit không phải số ca T01–T58 đã đạt. Bộ 10 Agent là tập con có định danh cố định; T22 không tạo dữ liệu bán vé. Sau pause 65 giây, T29 cho phép đúng một EXPIRE đã được đối chiếu identity/event/result/oracle, không coi mọi ghế AVAILABLE là đạt.

## Liên hệ tiêu chí V13 với bằng chứng

| Tiêu chí thiết kế | Kiểm chứng hiện có | Phần còn cần nghiệm thu |
| --- | --- | --- |
| T37–T41, T43 | Domain HoldExpiryTests và SQL HoldExpirySqlCases, worker/coordinator/ba replica, lost-ACK giữ một identity | Lặp trên ba máy với giờ UTC đồng bộ và lỗi mạng thật |
| T42 | SQL/domain giữ nguyên bytes result HOLD và trạng thái EXPIRED hiện tại; SDK phân biệt pending với read state | Toàn luồng UNKNOWN → expiry → restart qua Wi-Fi thật |
| T44 | Replay dùng DecisionUtc gốc; deadline lưu SQL; worker chỉ chạy khi admitted | Đổi primary giữa một hold đang chạy trên ba laptop; không suy ra từ test đồng hồ follower |
| T45–T46 | TicketReadSqlCases lọc owner; Client K6 codec/controller; MainForm/client mới lấy cùng vé từ server | Đăng nhập và di chuyển quầy trên máy thứ tư nếu dùng topology đó |
| T47–T49 | RecoveryGenerationTests: freeze, admission, publish, health/backup completion cũ và storage fault thật | Fault schedules LAN vật lý |
| T50–T52 | Canonical/identity validation, schema migration, v1 golden bytes, event2/replay/digest, public EXPIRE rejection | Không coi model Python là kiểm schema3 |
| T53 | Bộ TLS/pin/mTLS có sẵn và SQL integration tiếp tục PASS | Chứng thư/IP/SAN của từng máy triển khai thực |
| T54–T56 | CHƯA hoàn thiện theo yêu cầu hardening mở rộng | LOGIN/idle/frame deadlines; plaintext profile/export; bắt buộc binding SQL resource và DLL |
| T57 | Bộ điều phối test độc lập với Host S3; scenario kill/recover primary vẫn thu evidence | Nghiệm thu mất máy S3 thật khi controller còn hoạt động |
| T58 | StartupProbePolicyCases và SqlProbeCases kiểm đúng nhóm lỗi, cancellation và deadline | Đo timeout phù hợp Wi-Fi/SQL của ba máy |

## Ảnh luồng chạy thật

Ảnh lấy bằng DrawToBitmap của MainForm production trong fixture SQL/TLS, không dùng SimulatedCluster. Fixture sinh owner A và dữ liệu riêng; không có thông tin tài khoản LAN trong ảnh. Không tự gõ LoginForm và không có thanh toán thật.

![Vé sau khi mở client mới](evidence/v13/05-ticket-after-client-restart.png)

![Hết hạn do Host công bố, vé đã bán vẫn giữ nguyên](evidence/v13/07-expired-by-server.png)

## Những lỗi trong quá trình sửa được giữ lại

Baseline đã tái hiện hai race phục hồi; Host SQL probe lần đầu timeout rồi lần chạy lại nguyên code đạt. Bản đầu migration003 gặp lỗi SQL207 do biên dịch batch sau ALTER ADD, đã sửa và chạy lại migration. Lượt rà worker phát hiện scan lease tranh mutation, đã đổi sang coordinator mutex và bổ sung hai regression. Các log lỗi trước sửa được giữ cục bộ, không xóa để làm sạch báo cáo.

Một lượt MainForm cuối đã có lệnh CONFIRM ngoài driver trong lúc chờ expiry: trace ghi ghế hai SOLD trước hạn. Lượt đó được giữ là FAIL do không đúng kịch bản, không được đổi nhãn PASS. Lượt xác nhận sau dùng cửa sổ fixture ngoài màn hình để tránh thao tác ngoài driver. Kết quả từng lượt được phân biệt trong summary.json.

Helper kiểm thử cục bộ từng có deadlock khi khởi tạo pending store đồng bộ trên UI thread; helper đã chuyển khởi tạo ngoài UI context theo Program production. Đây là lỗi helper, không được tính thành lỗi đã sửa của product. Helper MainForm nằm trong `.review`, chưa phải bộ UI CI chạy từ clean clone.

## Chạy lại từ repository

Các lệnh dùng fixture thử nghiệm riêng; đọc output và dừng ở lỗi đầu tiên. Không dùng script reset LAN để kiểm chứng bản sửa.

```powershell
./scripts/build.ps1 -Configuration Release
./scripts/test.ps1 -Configuration Release
./scripts/test-huy-sql.ps1 -Configuration Release
```

`test-huy-sql.ps1` chạy SQL integration, `--hold-expiry`, `--schema-migration` và Host `--sql`. Máy chạy cần SQL Server local và quyền tạo/drop database fixture; chỉ dùng instance phát triển. Nếu cần đổi instance, truyền `-SqlServer` rõ ràng. Không chạy fixture trong database `de6_S1`/`de6_S2`/`De6_Lan_S3` đang demo.

Model thiết kế có thể chạy riêng:

```powershell
python docs/validation/primary_backup_model_check.py
```

MainForm kiểm tay: giữ/hủy/giữ lại/xác nhận ghế một, chép mã vé, đóng/mở quầy mới và tra lại; giữ ghế hai, chờ hết 60 giây và chờ snapshot server công bố EXPIRED/AVAILABLE; kiểm vé ghế một vẫn CONFIRMED. So ba replica bằng audit/oracle/K/hash/digest cùng mốc. Không tự sửa clock, RequestId, SQL projection hoặc quyền Primary để làm ca đạt.

## Dữ liệu thật, phiên bản và giới hạn

Trong lượt sửa này chưa migration/reset/cấp quyền lại database LAN thật. S1 được kiểm read-only đối chiếu với baseline; snapshot cuối và trạng thái tiến trình fixture ghi trong summary.json. Không tự khẳng định S2/S3 từ một truy vấn S1. Binary mới yêu cầu schema3: phải backup, dừng Host cũ và nâng đồng bộ trước khi chạy; xem runbook, không chạy lẫn phiên bản.

Event1/result/seed hash cũ phải được giữ. Chuỗi seed có tên phiên bản cũ là dữ liệu hash bất biến, không phải thiết kế V12 còn hiệu lực. Legacy HELD có expiry NULL tiếp tục xử lý thủ công. Completed manifest schema2 đọc được để đối chiếu nhưng không activate schema3; manifest active cũ phải hoàn tất bằng phiên bản phù hợp trước migration.

Tài liệu V13 có đối chiếu bài giảng thầy Bảo ND3/ND7/ND11/ND12/ND14 và nguồn PTIT công khai. Không có rubric chính thức đúng lớp để bảo đảm điểm số. Những hạn chế tại mục15.3 là công việc hardening bổ sung, không được diễn đạt như đã hoàn thành.

Log đầy đủ giữ cục bộ dưới `.review/fix-three-points-20261207`, không commit profile/account.json/PFX/session/password. Git chỉ nhận kết quả đã lọc và ảnh fixture. Lịch sử commit/PR xác định source của bản giao; không dùng source hash để khẳng định mọi DLL/SQL resource trên máy khác giống nhau.
