# Dashboard Local và LAN

**[Local · một máy](DEMO_CONTROL_LOCAL.md)** và **LAN · ba máy** dùng chung giao diện điều phối, luồng kiểm thử, đối soát SQL, bán vé thủ công và xem lại ca. Local tự chạy ba Agent trên cùng máy và lưu bằng chứng riêng. LAN có chế độ theo dõi cụm đang có và chế độ điều khiển bộ demo qua Agent.

**Cách chạy nhanh khi IP đổi: [LAN_QUICKSTART.md](LAN_QUICKSTART.md).** Script dựng bản sạch từ đúng commit S3 bằng SDK đã chốt, so manifest rồi chạy; chứng chỉ có tên TLS cố định. [Cách phát ZIP thủ công](README_LAN_S3.md) vẫn được ghi riêng. Cả hai cách đều giữ kiểm tra hash/TLS và không build lại trong thư mục phát hành.

## Mở chương trình

Từ thư mục bộ phát hành chung do S3 tạo:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
.\scripts\start-dashboard.ps1 -NoBuild
```

Build bản phát hành được làm riêng một lần trên S3 bằng script export. Để nâng bản, dừng đúng Host/worker, đóng Dashboard/Agent rồi đổi sang bundle mới; giữ SQL và bằng chứng. Không build vào bộ đang chạy.

## Theo dõi cụm LAN đang chạy

1. Chọn tab **LAN · ba máy**.
2. Chọn **Cụm hiện tại · chỉ theo dõi**, bấm **Kết nối**.
3. Dashboard đọc membership từ `config/lan/s3.json` và pin từ `config/lan/secrets-client-pins.json`. Kiểm tra IP/TLS của cả nhóm còn khớp cấu hình này.
4. Bảng hiển thị địa chỉ, role, SQL, epoch/leader, LocalApplied/Stable/lag; lỗi kết nối được ghi rõ, số liệu cũ không bị coi là trạng thái mới.
5. **Mở quầy** mở client trên máy Dashboard để kết nối cụm LAN. **Tài khoản / Copy** dùng tài khoản LAN được cài tại `data/tls-lan-20261203/account.json` (nếu có).
6. **Ngắt theo dõi** hoặc đóng Dashboard chỉ đóng client do màn hình mở và ngắt theo dõi; không dừng server của các bạn, không thay đổi SQL, không cấp Primary.

Chế độ này không cần agent và không bật hook gây lỗi lên DB LAN đang dùng.

## Chuẩn bị bộ demo LAN có điều khiển

Làm một lần cho mỗi bộ IP/chứng thư. Chỉ một máy giữ vai trò điều phối.

1. Trên tab LAN, điền IP thực tế S1, S2, S3. Bấm **Tạo bộ demo LAN**, chọn thư mục lưu ngoài bundle; nhập và xác nhận mật khẩu bàn giao. Bundle có thể không chứa config/lan để tự điền IP.
2. Chương trình tạo thư mục session với `controller/`, `S1/`, `S2/`, `S3/`. Thao tác này chỉ tạo file, chưa tạo database hay mở Host.
3. Giữ `controller/` trên máy điều phối. Chuyển riêng `S1/` cho Huy, `S2/` cho Khoa, `S3/` cho Quân. Mỗi gói chỉ chứa private key của node đó; khóa operator chỉ có ở controller.
4. Mỗi máy cần .NET 10, SQL Server instance `SQLEXPRESS` đang chạy và nguyên bundle nguồn/Release chung. Dừng đúng Host LAN cũ nếu đang chiếm địa chỉ/cổng client 9001 hoặc peer 9100; không dừng tiến trình khác.
5. Mở firewall trên mỗi máy bằng PowerShell Administrator, giới hạn vào IP ba thành viên. Ví dụ (thay IP đúng bộ đang dùng):

```powershell
$members=@('10.251.36.156','10.251.38.101','10.251.36.165') # vi du; thay IP thuc te cua buoi chay
New-NetFirewallRule -DisplayName 'DE6 LAN Dashboard demo' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 9001,9100,9200 -RemoteAddress $members
```

6. Trên mỗi máy mở một PowerShell từ thư mục bundle chung. Giữ terminal Agent này mở. Lần đầu script import secrets-transfer bằng mật khẩu bàn giao nếu kho DPAPI không đọc được trên máy nhận:

Máy Huy:

```powershell
.\scripts\start-lan-agent.ps1 -NodeId 1 -PackagePath 'C:\De6Lan\S1' -NoBuild
```

Máy Khoa:

```powershell
.\scripts\start-lan-agent.ps1 -NodeId 2 -PackagePath 'C:\De6Lan\S2' -NoBuild
```

Máy Quân:

```powershell
.\scripts\start-lan-agent.ps1 -NodeId 3 -PackagePath 'C:\De6Lan\S3' -NoBuild
```

Thay `PackagePath` bằng nơi thực tế đã copy. Script tự cập nhật đường dẫn file theo máy nhận; không cần giống đường dẫn máy điều phối. Luôn dùng `-NoBuild` với bundle được phát hành, cả lần đầu. Agent chỉ nghe trên IP node được chỉ định, cổng 9200, bắt buộc mTLS và đúng pin operator.

7. Trên Dashboard chọn **Bộ demo LAN · điều khiển qua agent**, chọn file `controller/profile.json`, bấm **Kết nối**. Log phải có READY cho đủ ba agent.

Có thể xuất bộ qua dòng lệnh với IP trong cấu hình LAN:

```powershell
.\scripts\prepare-lan-demo.ps1
```

## Bộ demo chính thức: 15 ca

- **10 ca Dashboard:** T06, T07, T08, T09, T10, T11, T12, T13, T14, T15.
- **5 ca thao tác tay:** T01, T02, T03, T04, T05; theo [hướng dẫn từng ca](../testing/MANUAL_DEMO_TESTS.md).

Điều kiện đạt và phân công tại [TEST_MATRIX](../testing/TEST_MATRIX.md). Các báo cáo kiểm chứng cũ giữ nguyên kết quả; unit/SQL/TLS/expiry là hồi quy kỹ thuật, không làm tăng số ca demo. Tab Hiệu năng là công cụ bổ trợ ngoài danh sách ca.

### Chạy năm ca thao tác tay

Kết nối đủ ba Agent → **Bán vé thủ công** → kiểm tra Host RECOVERING/SQL → **Mở bán vé** và xác nhận bootstrap → chờ đúng vai trò phục vụ → **Tài khoản quầy** → **Mở quầy bán vé**. Chọn C1/C2/C3 để mở trên đúng máy S1/S2/S3; gói C2 cho máy thứ tư được xuất theo ca đang chạy.

Dùng **Xem log**, **Ngắt Host** và **Phục hồi** trên từng thẻ theo [kịch bản ngắt Host trong Local và LAN](DEMO_CONTROL_LOCAL.md#ngắt-và-phục-hồi-host-trong-local-và-lan). Agent thực hiện lệnh trên máy đang sở hữu Host của ca. Các nút thao tác riêng chỉ xuất hiện khi bán vé thủ công. Chế độ theo dõi vẫn chỉ đọc.

Người chạy thực hiện T01/T02/T03/T04, chạy T05 cuối trên ca mới và ghi record. Chế độ thủ công không tự chấm PASS. Dừng ca trước khi đổi sang kịch bản tự động, giữ DB và bằng chứng cũ.

## Chạy ca Dashboard và demo lại

1. Chọn T06/T07/T08/T09/T10/T11/T12/T13/T14/T15, bấm **Chuẩn bị ca mới**.
2. Dashboard kiểm tra cả ba agent cùng session và cùng source hash. Mỗi agent tạo đúng một DB mới trên SQL local của máy mình: `De6_DemoLan_<CaseProfileId>_S1/S2/S3`. Mỗi ca có DatasetId nghiệp vụ mới để tách pending/cache của lượt cũ. Session mTLS của agent giữ ổn định. DB của những lượt trước được giữ nguyên.
3. Ba Host được mở ở RECOVERING. Bấm **Xác nhận & cấp quyền** rồi Yes để bootstrap bộ seed mới. S3 ban đầu là Primary.
4. Bấm **Chạy bước kế tiếp**, quan sát bảng/log. Các bước promotion vẫn yêu cầu operator xác nhận và có bằng chứng đã dừng writer cũ; timeout mạng không được coi là fence.
5. Khi cần kiểm tra cửa sổ quầy, **Mở quầy bán vé** chọn đúng máy S1/S2/S3; tài khoản A/B/C ở **Tài khoản quầy** của phiên đang chọn. Trong ca tự động không gửi thêm giao dịch tay vì oracle cần dữ liệu riêng của ca; dùng chế độ thủ công cho năm ca tay.
6. Xem **Báo cáo** sau khi đủ bước. Worker T11, SQL và bằng chứng dừng tiến trình được lấy từ agent trên máy tương ứng, không đọc đường dẫn từ xa như file local.
7. Bấm **Dừng ca LAN** (hoặc **Hủy và dừng** khi bước đang chạy). Chương trình gỡ hook có thể truy cập, dừng Host/worker của đúng ca, xác minh trạng thái từ ba agent. Agent và DB được giữ lại. Nếu mất liên lạc, báo chưa xác minh dừng sạch; không giả định server đã tắt.
8. Muốn dữ liệu sạch để demo lại: sau khi dừng ca, chọn ca rồi **Chuẩn bị ca mới**. Ba DB mới bắt đầu từ seed, không DELETE/TRUNCATE hoặc xóa DB cũ. Không cần chuyển gói agent lần nữa nếu IP/TLS/code không đổi.

Đóng Dashboard đang điều khiển một ca thực hiện quy trình hủy/dừng ca. Dừng hẳn các agent bằng Ctrl+C tại terminal trên từng máy. Request/RunId/checkpoint và báo cáo ca bị ngắt được giữ lại; dùng **Tiếp tục phục hồi** trong phiên Dashboard khi recovery lỗi và cụm còn hoạt động, không đổi request để bỏ qua checkpoint.

## Kết quả và phạm vi

File controller, gói node và profile chứa khóa/mật khẩu; giữ local, không commit. Báo cáo và log ở thư mục session/controller/cases tương ứng; log Host/SQL/worker trên từng máy nằm trong package/cases của máy đó. Thu thập cả ba khi nghiệm thu.

Report ghi mode LAN; topology vật lý không tự suy ra chỉ từ địa chỉ IP. Bộ kiểm thử `De6.Demo.Lan.Tests` chạy ba agent/thư mục riêng trên ba IP loopback, ghi rõ cùng máy/cùng SQL instance. Kết quả này kiểm tra đường giao thức và SQL, không thay thế kiểm thử ba laptop trên Wi-Fi/LAN thật.

```powershell
dotnet tests/integration/De6.Demo.Lan.Tests/bin/Release/net10.0/De6.Demo.Lan.Tests.dll --approve-primary --repository .
```

Kiểm thử mặc định dùng 127.0.0.21/22/23 với cổng client 19001, peer 19100, agent 19200 để không chiếm cổng của cụm local đang mở. Nó tạo DB mới, giữ DB cũ.
