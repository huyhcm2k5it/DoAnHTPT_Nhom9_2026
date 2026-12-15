# Dashboard điều khiển và kiểm thử local

Dashboard dùng **ba Host thật, TCP/TLS thật, ba database SQL riêng trên một máy**. Đây là kết quả LOCAL, không phải bằng chứng chịu lỗi ba máy LAN hoặc ba SQL instance độc lập.

## Mở giao diện

Từ thư mục repository:

```powershell
.\scripts\start-dashboard.ps1
```

Đã build Release thì thêm `-NoBuild`. Máy cần .NET 10 SDK, Windows và SQL Express local `lpc:.\SQLEXPRESS` với quyền tạo database. Chạy bằng cùng tài khoản Windows đang dùng SQL.

Chọn **Local · một máy**. Dashboard tự chạy ba Agent và ba Host trên 127.0.0.1. Bạn không cần nhập IP, tạo gói LAN hay chạy Run-S1/S2/S3. Mỗi lần chuẩn bị tạo một profile và ba DB mới `De6_DemoCtl_<ProfileId>_S1/S2/S3`. Dữ liệu cũ được giữ lại.

### Chạy một ca trên Dashboard

1. Chọn mã ca rồi bấm **1. Chuẩn bị ca**. Đợi ba thẻ đều báo **SQL OK** và **Recovering**. Bấm **Log 3 Host** để xem PID và log từng tiến trình.
2. Bấm **Xác nhận cấp quyền** và kiểm tra đúng phiên trước khi đồng ý. Khi bootstrap thành công, S3 là Primary, S1 và S2 là Backup.
3. Bấm **2. Chạy bước tiếp** để chạy từng bước. Theo dõi luồng, **Đối soát SQL**, **Bằng chứng** và **Các bước và log**. Di chuột lên dòng SQL để xem Leader, ứng viên, số lần retry, hàng đợi và lệnh chờ nhân bản.
4. Với **T10**, chạy xong bước giữ FINAL trước khi phản hồi cho quầy. Bấm **Ngắt S3 và tự phục hồi** rồi xác nhận để Dashboard dừng Host S3, kiểm tra bằng chứng dừng, đối soát S1/S2, chuyển quyền cho S2, tra lại kết quả và cho S3 gia nhập lại. Nếu chạy từng bước, bạn xác nhận riêng tại bước cấp quyền. T12 cũng cần xác nhận cấp quyền. T14 phải từ chối khi thiếu bằng chứng dừng Primary.
5. **Xem bằng chứng** mở báo cáo của ca. **Xem lại ca** ưu tiên bản ghi Local gần nhất của mã đang chọn. Phát lại chỉ đọc nhật ký, không gửi giao dịch.

### Thử ngắt S3 khi quầy đang đếm ngược

1. Bấm **Bán vé thủ công · T01–T05**. Đây là một phiên riêng. Đợi ba Host sẵn sàng rồi bấm **Mở bán vé** và xác nhận bootstrap.
2. Xem **Tài khoản quầy**, bấm **Mở quầy bán vé**, chọn C2 và đăng nhập bằng tài khoản B của phiên. C1 dùng A, C3 dùng C.
3. Giữ ghế. Khi quầy bắt đầu đếm ngược, bấm **Ngắt Host** trên S3 rồi chọn **Tự động phục hồi**. Thời hạn giữ ghế vẫn tiếp tục. Kiểm tra S2 lên Primary, S1 và S3 là Backup. Thử xác nhận mua nếu ghế còn hạn.
4. Phiên này minh họa mất Primary sau khi quầy đã nhận kết quả giữ ghế. T10 kiểm tra mất Primary trước khi quầy nhận FINAL. Phiên tay không tự chấm PASS cho T10.

**Dừng cụm** đóng quầy, Host và Agent thuộc ca Local, giữ lại DB và bằng chứng. Đóng Dashboard cũng dừng các cụm do Dashboard điều khiển. Tab **Hiệu năng** dùng ca đo riêng và yêu cầu xác nhận trước khi bootstrap.

### Bán vé khi S3 đang dừng

1. Vào **Bán vé thủ công**, mở bán và đăng nhập quầy C1 hoặc C2. Khi đủ 3/3 Host sẵn sàng, bấm **Ngắt Host** trên thẻ Primary S3 hoặc **Ngắt S3 và chuyển quyền**.
2. Chọn **Phục hồi thủ công** để xác nhận việc dừng Host S3 và chuyển quyền cho S2 sau khi kiểm tra. Giữ Agent, SQL và Dashboard chạy. Chọn **Tự động phục hồi** nếu muốn S3 trở lại ngay. Đóng hộp thoại để hủy.
3. Đợi S2 là Primary, S1 là Backup và S3 hiện **OFFLINE · ĐÃ DỪNG**. Ở quầy, giữ một ghế trống rồi xác nhận mua trước khi hết hạn. Ghi lại ghế và mã vé. Mở **Log 3 Host** để kiểm tra S3 vẫn dừng trong lúc giao dịch.
4. Khi muốn đưa S3 vào lại cụm, bấm **Phục hồi** trên thẻ S3 và xác nhận. Dashboard ghi lại StableIndex của S2 lúc yêu cầu phục hồi. Chờ S3 từ RECOVERING thành Backup cùng epoch với S2 và có Log đạt ít nhất mốc đó. Khi ngừng phát sinh giao dịch, đối chiếu chỉ số Log và vé đã bán trên ba bản sao. S2 vẫn là Primary.
5. Nếu gián đoạn lúc chuyển quyền, dùng **Tiếp tục phục hồi** để tiếp tục đúng lựa chọn. Nếu gián đoạn khi đồng bộ S3, bấm lại **Phục hồi** trên S3 để tiếp tục cùng yêu cầu. Giữ nguyên Dashboard và ca hiện tại.

Dùng một ca thủ công riêng cho giao dịch bổ sung. T10 tự kiểm tra đúng một lệnh giữ ghế của kịch bản và cho phép sự kiện hết hạn tương ứng.

### Ngắt và phục hồi Host trong Local và LAN

Chọn **Bán vé thủ công** để thấy ba nút trên từng thẻ. **Xem log** đọc riêng log và PID của Host qua Agent. **Log 3 Host** mở đồng thời ba cột. Sau **Mở bán vé** và xác nhận bootstrap, chờ đủ ba thẻ sẵn sàng rồi thử theo thứ tự sau.

| Thao tác | Điều cần kiểm tra |
|---|---|
| **Ngắt Host** trên S1 | S1 dừng đúng PID. Agent, SQL và quầy vẫn chạy. S3 và S2 có thể xác nhận giao dịch khi đồng bộ. |
| **Ngắt Host** trên S2 khi S1 đang dừng | Đọc và xác nhận cảnh báo mất quorum. Còn 1/3, Primary tạm dừng ghi. Thử giữ một ghế trống và kiểm tra giao dịch mới chưa được xác nhận. |
| **Phục hồi** trên S2 | S2 khởi động ở RECOVERING và Rejoin từ S3. Chờ S2 BackupReady và S3 PrimaryReady rồi thử lại giao dịch. |
| **Phục hồi** trên S1 | S1 đồng bộ từ S3. Đợi đủ 3/3 trước khi diễn tập chuyển quyền. |
| **Ngắt Host** trên Primary S3 | Dashboard kiểm tra biên nhận dừng và đề cử Bully, đối soát S1/S2 rồi cấp quyền S2. Chọn phục hồi thủ công để giữ S3 dừng hoặc tự động để S3 trở lại làm Backup. |
| **Ngắt Host** trên Primary S2 khi đã đủ 3/3 | Xác nhận một lượt riêng. Máy sống là S1 và S3. S3 chỉ được cấp quyền sau khi đúng ứng viên và qua đối soát. S2 trở lại làm Backup ngay hoặc khi bấm **Phục hồi** tùy lựa chọn. |

Khi một Backup đang dừng, Dashboard khóa thao tác ngắt Primary. Để thử ngắt từng Backup độc lập, phục hồi máy thứ nhất trước khi ngắt máy thứ hai. Số Host sẵn sàng là trạng thái quan sát được tại thời điểm kiểm tra. Kết quả của một giao dịch vẫn cần đối chiếu riêng theo RequestId.

Nếu Rejoin của Backup bị gián đoạn, bấm **Phục hồi** trên đúng thẻ để tiếp tục cùng yêu cầu. Nếu chuyển quyền bị gián đoạn và còn biên nhận hợp lệ, dùng **Tiếp tục phục hồi**. Mất liên lạc với Agent không chứng minh Host đã dừng. Không tự cấp quyền khi thiếu bằng chứng. Thư mục của ca lưu kết quả trong `manual-backups` và `manual-handover`. Mỗi lượt có thư mục riêng.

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

Tab Local tự động có đúng 10 mã bên dưới, cùng danh sách với tab LAN. Năm ca tay T01/T02/T03/T04/T05 được hướng dẫn riêng trong [MANUAL_DEMO_TESTS](../testing/MANUAL_DEMO_TESTS.md), dùng chế độ **Bán vé thủ công** trong Local hoặc LAN. Hãy tách giao dịch tay khỏi ca tự động. Danh sách/record hiện hành tại [TEST_MATRIX](../testing/TEST_MATRIX.md).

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

Nút **Hủy và dừng** vẫn dùng được khi một bước đang chạy. Nó hủy I/O/vòng chờ và tiến trình operator do profile tạo, giữ pending/checkpoint, gỡ hook bằng kênh quản trị riêng rồi dừng các Host/agent/worker có danh tính khớp. Đóng cửa sổ thực hiện cùng quy trình. Ca bị hủy có kết luận BLOCKED, không tự cấp Primary hoặc reset SQL.
