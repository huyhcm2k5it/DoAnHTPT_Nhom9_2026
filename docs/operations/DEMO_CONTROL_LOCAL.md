# Dashboard điều khiển và kiểm thử local

Dashboard dùng **ba Host thật, TCP/TLS thật, ba database SQL riêng trên một máy**. Đây là kết quả LOCAL, không phải bằng chứng chịu lỗi ba máy LAN hoặc ba SQL instance độc lập.

## Mở giao diện

Từ thư mục repository:

```powershell
.\scripts\start-dashboard.ps1
```

Đã build Release thì thêm `-NoBuild`. Máy cần .NET 10 SDK, Windows và SQL Express local `lpc:.\SQLEXPRESS` với quyền tạo database. Chạy bằng cùng tài khoản Windows đang dùng SQL.

1. Chọn mã ca, bấm **Chuẩn bị ca mới**. Chương trình tạo profile mới và ba DB `De6_DemoCtl_<ProfileId>_S1/S2/S3`; không reset hoặc tái sử dụng DB cũ.
2. Bấm **Xác nhận & cấp quyền** để bootstrap profile seed. S3 ban đầu là Primary, S1/S2 là Backup.
3. Bấm **Chạy bước kế tiếp** để xem từng mốc, đối chiếu ba thẻ server và bằng chứng ở dòng thời gian.
4. T10/T12 dừng tại bước cấp Primary mới để người vận hành xác nhận. T14 phải từ chối khi không có fence.
5. **Xem báo cáo** mở HTML; **Dừng cụm** giữ dữ liệu SQL và dừng các tiến trình của profile. Đóng dashboard cũng thực hiện dọn tiến trình.

Trong T10, sau khi chạy xong bước giữ FINAL, có thể chọn **Ngắt S3 và tự phục hồi** rồi xác nhận cho lần chạy này. Dashboard thực hiện các bước còn lại bằng đúng kịch bản T10, gồm đối soát trước khi chuyển quyền, tra lại kết quả, Rejoin và kiểm tra cuối ca. Chọn **Log 3 Host** để theo dõi PID và log của từng tiến trình. Bấm nút chạy từng bước nếu muốn xác nhận riêng tại bước cấp Primary.

Trên thẻ server, **Mở quầy** mở menu client A/B/C. Lấy thông tin đăng nhập của riêng profile tại **Tài khoản demo**. Không dùng tài khoản/chứng thư LAN cho bộ local.

## Cổng và dữ liệu

| Node | Client | Peer TLS | Agent TLS |
|---|---:|---:|---:|
| S1 | 127.0.0.1:9001 | 127.0.0.1:9101 | 127.0.0.1:9201 |
| S2 | 127.0.0.1:9002 | 127.0.0.1:9102 | 127.0.0.1:9202 |
| S3 | 127.0.0.1:9003 | 127.0.0.1:9103 | 127.0.0.1:9203 |

Cần giải phóng các cổng trên trước khi chuẩn bị ca. Chương trình từ chối nếu cổng bị chiếm, không tự dừng tiến trình khác.

Mặc định profile và bằng chứng nằm trong `%USERPROFILE%\Documents\ChatGPT\Phân tán\LocalDemo\<ProfileId>`. `profile.json` và PFX chứa thông tin bí mật: giữ local, không gửi nguyên profile hay commit vào Git. Báo cáo HTML/JSON và ảnh UI không chứa mật khẩu. Database/profile cũ được giữ nguyên để điều tra; không có reset tự động khi chuyển ca.

## Bộ demo chính thức: 10 Dashboard + 5 thao tác tay

[Ma trận kiểm thử](../testing/TEST_MATRIX.md) liệt kê mã demo và mã kỹ thuật. Script nhận mã kỹ thuật, ví dụ `-Case T10` chạy demo T08. Muốn chạy demo T10 (Primary dừng), chọn T10 trên Dashboard hoặc truyền `-Case T16` cho script.

Tab Local tự động có đúng 10 mã bên dưới, cùng danh sách với tab LAN. Năm ca tay T01/T02/T03/T04/T05 được hướng dẫn riêng trong [MANUAL_DEMO_TESTS](../testing/MANUAL_DEMO_TESTS.md), dùng chế độ Bán vé thủ công của tab LAN và các quầy; không chèn giao dịch tay vào scenario tự động. Danh sách/record hiện hành tại [TEST_MATRIX](../testing/TEST_MATRIX.md).

### Mười ca Dashboard và điều kiện quan trọng

- **T06:** cùng owner, RequestId, hash, payload; hai kết nối; một event/result.
- **T07:** cùng RequestId đổi nội dung hoặc owner đều phải REQUEST_CONFLICT.
- **T08:** preflight đã qua, local commit xong mới chặn APPEND tới cả hai backup; retry cũng bị chặn; không FINAL/Stable và không Apply lệnh sau.
- **T09:** backup S1 đã commit nhưng ACK bị mất, APPEND tới S2 bị chặn để chưa có receipt thay thế; sau gỡ lỗi không Apply trùng.
- **T10:** crash Primary ở hook trước gửi FINAL, sau khi đã có durable receipt; phục hồi rồi GET_RESULT cùng identity.
- **T11:** Worker dùng FileClientPendingStore của SDK, ghi pending trước gửi; crash trước response, mở lại và dùng ClientCommandExecutor để resolve.
- **T12:** S2 còn sống/BackupReady nhưng thiếu event; S1 có event đã FINAL. Chỉ crash S3; promotion phải replay từ S1 vào candidate S2.
- **T13:** crash backup, writer + backup còn lại vẫn FINAL; node quay lại phải qua Rejoin.
- **T14:** mất heartbeat nhưng process primary cũ vẫn sống; kiểm tra đúng lý do thiếu fence, không chỉ một lỗi bất kỳ.
- **T15:** giữ in-flight mutation giữa LocalApplied/Stable; GET_SEATS phải chờ hoặc không trả projection chưa Stable.

GUID của SQL và wire có thể dùng dạng D/N khác nhau. Bộ đối chiếu giải mã BusinessResult thành kiểu dữ liệu và so sánh đầy đủ code/trip/seat/reservation/ticket; không thay đổi bytes SQL hay giao thức.

## Chạy tự động để hồi quy

```powershell
.\scripts\test-demo-local.ps1 -Case ALL -ApprovePrimary
.\scripts\test-demo-local.ps1 -Case T10 -ApprovePrimary -NoBuild
```

`-ApprovePrimary` chỉ cấp phép cho các profile LOCAL mới của lượt kiểm thử, bao gồm bootstrap/promotion trong kịch bản. Lệnh không vận hành cụm LAN. Không chạy đồng thời suite này và một cụm local đang mở trong dashboard.

Kết quả PASS chỉ xuất hiện khi đủ bước và đối chiếu SQL cuối ca; lỗi phụ thuộc/thiếu mốc là BLOCKED, vi phạm oracle là FAIL. UNKNOWN là trạng thái giao dịch. Báo cáo từng ca và suite được giữ local, cả những lượt thất bại.

## Phục hồi và an toàn vận hành

Hook chỉ bật khi Host có `DE6_DEMO_PROFILE` khớp DatasetId. Điều khiển qua đường admin đã pin chứng thư; tài khoản quầy không được arm/release hook. Agent chỉ hỗ trợ lệnh định nghĩa sẵn, không chạy shell hay SQL tùy ý.

Các rule gắn RunId/request/peer, lease tối đa 60 giây. Runner đang hoạt động gia hạn lease; mất điều phối thì rule hết hạn, ca bị đánh dấu gián đoạn thay vì PASS. Khởi động lại Host không tự cấp quyền.

Khi một bước recovery lỗi, giữ nguyên `recovery/<key>.json` cùng `.checkpoint.json` và `.histories.json`. Trong phiên dashboard, dùng **Tiếp tục phục hồi** để thử lại đúng bước và request; không tạo RunId thay thế. Nếu dashboard đã đóng, giữ bằng chứng và tiếp tục bằng Host operator với chính request đó sau khi kiểm tra các participant. Không dùng bootstrap hoặc seed để bỏ qua lịch sử có sẵn.

Thẻ server mất kết nối giữ số liệu cũ với thời điểm nhận cuối, không khẳng định máy đã crash. Hash/digest cuối ca lấy từ SQL oracle; polling trực tiếp chỉ phục vụ quan sát, không thay audit ở mốc K.

## Hồi quy Pause, đọc Stable, Resume và Hủy

```powershell
.\scripts\test-demo-local.ps1 -Regressions -ApprovePrimary -NoBuild
```

Bộ hồi quy dùng profile mới và kiểm tra Pause 65 giây ở T15, timeout sớm ở T08, crash giữa lượt Rejoin thứ hai sau khi lượt đầu hoàn tất, và hủy recovery đang chờ. Thời gian Pause không làm đổi RequestId: timeout được lưu UNKNOWN rồi tra kết quả gốc sau khi Stable.

T15 chụp snapshot được công bố trước khi gửi lệnh, so đủ 10 ghế/owner/reservation/version cùng dataset/epoch/index, và xác nhận correlation của GET_SEATS đã tới Host trước khi chấp nhận timeout. Sau Stable, snapshot phải khớp chính xác kết quả HOLD.

`recovery/completed/` lưu các tiểu bước đã hoàn tất. Nút Tiếp tục phục hồi chạy đúng request trong pending.json trước, rồi bỏ qua các tiểu bước đã xong; không refreeze lượt cũ, không đổi RunId hoặc bytes checkpoint. Request bị sửa hash sẽ bị từ chối.

Nút **Hủy & dừng** vẫn dùng được khi một bước đang chạy. Nó hủy I/O/vòng chờ và tiến trình operator do profile tạo, giữ pending/checkpoint, gỡ hook bằng kênh quản trị riêng rồi dừng các Host/agent/worker có danh tính khớp. Đóng cửa sổ thực hiện cùng quy trình. Ca bị hủy có kết luận BLOCKED, không tự cấp Primary hoặc reset SQL.
