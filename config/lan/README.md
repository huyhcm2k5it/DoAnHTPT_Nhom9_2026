> **Nhóm chạy Dashboard/Agent:** dùng [quy định S3 điều phối](../../docs/operations/README_LAN_S3.md). Một bundle nguồn/Release do S3 phát hành, ba máy chạy `-NoBuild`; gói node/profile đọc IP riêng, không đọc config/lan để thay phiên đang dùng. Các hướng dẫn Host trực tiếp và IP lịch sử bên dưới phục vụ cụm riêng, không trộn với ca Dashboard.

## Cập nhật IP ngày 10/12/2026

| Node | Máy | IP |
| --- | --- | --- |
| S1 | Huy | 10.251.36.156 |
| S2 | Khoa | 10.251.38.101 |
| S3 | Quân | 10.251.36.165 |

Cả sáu JSON c1/c2/c3/s1/s2/s3 đã đồng bộ membership này; DatasetId và tên SQL database giữ nguyên.
Khi chạy Dashboard/Agent, dùng bộ profile và chứng thư cấp lại cho IP mới, cùng source/binary bundle trên ba máy. Agent đọc IP/TLS từ profile của gói, không đọc config/lan/c1.json. Dừng Agent/Host cũ trước khi đổi gói. Không đổi DatasetId hoặc reset DB để vượt lỗi cấu hình.

Phần Host trực tiếp bên dưới là hướng dẫn cấu hình cũ; các gói TLS mang IP cũ không dùng được với IP mới. Cấu hình secrets-s3.json của Host trực tiếp độc lập với gói Agent. Quy trình hiện hành xem docs/operations/HARDENING_AND_CASE_SWITCH.md.

---

# Chạy và kiểm thử trên ba máy LAN

Mỗi máy chạy một Host, một SQL Server local và có thể mở một quầy WinForms.

| Máy | Host | Database trên SQL local | Quầy | IP hiện tại |
| --- | --- | --- | --- | --- |
| Máy 1 — Huy | S1, NodeId 1 | de6_S1 | C1, tài khoản A | 10.251.30.123 |
| Máy 2 — Khoa | S2, NodeId 2 | de6_S2 | C2, tài khoản B | 10.251.30.127 |
| Máy 3 — Quân | S3, NodeId 3 | De6_Lan_S3 | C3, tài khoản C | 10.251.30.125 |

Cấu hình ngày 03/12/2026: máy Quân chạy S3/C3 tại 10.251.30.125; máy Khoa chạy S2/C2 tại 10.251.30.127; máy Huy chạy S1/C1 tại 10.251.30.123. Cả sáu file JSON dùng cùng membership. Mỗi Host nhận client trên TCP 9001 và peer/admin trên TCP 9100. SQL chỉ kết nối local qua lpc:.\SQLEXPRESS. Các máy dùng chung DatasetId. S3 dùng DB mới De6_Lan_S3 vì de6_S3 cũ thuộc dataset demo khác; giữ nguyên DB cũ, không sửa trực tiếp DatasetId.

## 1. Chuẩn bị trên mỗi máy

Cài .NET 10 SDK, SQL Server Express Database Engine với instance SQLEXPRESS, rồi bật dịch vụ SQL Server. SSMS dùng để xem database. Dùng cùng phiên bản mã nguồn trên cả ba máy. Chạy các lệnh dưới từ thư mục gốc dự án.

Nếu dotnet chỉ có trong .tools/dotnet, thêm nó vào PATH của terminal trước.

```powershell
$env:Path = "$(Resolve-Path .tools/dotnet);$env:Path"
./scripts/build.ps1 -Configuration Release
```

Khởi tạo đúng một database cho Host trên máy đó. Script đọc tên DB, SQL instance và DatasetId từ config.

Máy 1 chạy

```powershell
./scripts/init-huy-sql.ps1 -NodeId 1 -ConfigPath config/lan/s1.json
./scripts/start-server.ps1 -NodeId 1 -ConfigPath config/lan/s1.json -CheckSql -Configuration Release -NoBuild
```

Máy 2 chạy

```powershell
./scripts/init-huy-sql.ps1 -NodeId 2 -ConfigPath config/lan/s2.json
./scripts/start-server.ps1 -NodeId 2 -ConfigPath config/lan/s2.json -CheckSql -Configuration Release -NoBuild
```

Máy 3 chạy

```powershell
./scripts/init-huy-sql.ps1 -NodeId 3 -ConfigPath config/lan/s3.json
./scripts/start-server.ps1 -NodeId 3 -ConfigPath config/lan/s3.json -CheckSql -Configuration Release -NoBuild
```

DB mới có schema và seed 10 ghế, cùng DatasetId nhưng khác NodeId. SQL init kiểm tra trạng thái đã có và sẽ báo lỗi nếu sai node/dataset. Giữ dữ liệu và lịch sử khi đã phát sinh giao dịch. DB từ lần chạy trên một laptop có lịch sử riêng, cần chọn dữ liệu mới cho bài kiểm thử ba máy hoặc lập quy trình chuyển lịch sử.

## 2. TLS và tài khoản

Bộ LAN ngày 03/12/2026 cấp lại chứng thư cho cả ba IP: S1 Huy 10.251.30.123, S2 Khoa 10.251.30.127, S3 Quân 10.251.30.125. Các gói S1.zip/S2.zip/S3.zip nằm trong data/lan-delivery-20261203 trên máy Quân, chứa Install.ps1 và hướng dẫn cài từng máy. S3 đã cài bộ này. Mật khẩu PFX/quầy, khóa admin và dữ liệu SQL giữ nguyên; cả ba máy cài cùng bộ 03/12 để cập nhật chứng thư/pin. Không dùng các gói 02/12 hoặc V2 cho IP cũ. Mỗi gói chỉ có private key của node tương ứng; khóa admin giữ tại data/tls-lan-master-20261203 trên máy người vận hành, không đưa vào Git.

Hai script khởi động tự tìm file secrets cùng thư mục với config được chọn. Cài secrets-sN.json và secrets-client-pins.json từ cùng bộ TLS trước khi khởi động. Ví dụ máy S1 dùng hai lệnh sau trong hai terminal

```powershell
./scripts/start-server.ps1 -NodeId 1 -ConfigPath config/lan/s1.json -Configuration Release -NoBuild
./scripts/start-client.ps1 -ClientId 1 -ConfigPath config/lan/c1.json -Configuration Release -NoBuild
```

Host mở listener ở RECOVERING. Cần hoàn tất recovery của cả cụm để nhận giao dịch.

Để cấu hình máy S2, chuyển riêng s2.pfx, tls-s2.json, client-pins.json từ data/tls-lan sang máy S2. Trên máy S2, sửa certificatePath trong JSON theo vị trí s2.pfx, lưu JSON thành config/lan/secrets-s2.json và pin thành config/lan/secrets-client-pins.json. Cung cấp mật khẩu PFX qua biến môi trường DE6_TLS_CERTIFICATE_PASSWORD trong terminal của S2, hoặc qua file config/lan/secrets-demo-settings.json có trường pfxPassword. Chạy Host với NodeId 2 và config/lan/s2.json. Máy S2 cần database de6_S2 local.

Các file secrets và data/tls-lan được Git bỏ qua. Sử dụng kênh riêng để chuyển chứng thư và mật khẩu cho người vận hành máy S2.

Sau khi điền IP thật, một người vận hành tạo bộ chứng thư dùng chung cho đợt thử. Công cụ hỏi mật khẩu PFX và mật khẩu từng tài khoản A/B/C.

```powershell
dotnet run --file scripts/PrepareDe6Tls.cs -- data/tls-lan-complete config/lan/s1.json
```

Phân phối các file vào data/tls-lan của máy nhận.

- Máy 1 nhận s1.pfx, tls-s1.json và client-pins.json.
- Máy 2 nhận s2.pfx, tls-s2.json và client-pins.json.
- Máy 3 nhận s3.pfx, tls-s3.json và client-pins.json.
- Máy người vận hành giữ thêm admin.pfx và admin-bootstrap.json.

Sửa certificatePath trong tls-sN.json thành đường dẫn tuyệt đối đến PFX trên máy nhận. Sửa adminCertificatePath trong admin-bootstrap.json thành đường dẫn admin.pfx trên máy vận hành. Các file chứa private key, pin và tài khoản phải được phân phối qua kênh riêng. Đổi IP cần cấp lại chứng thư và cập nhật pin đồng bộ.

Trên mỗi máy, chạy Open-Firewall.ps1 của bộ 03/12 bằng PowerShell Administrator. Script mở inbound TCP 9001/9100 trên IP local hiện tại, giới hạn remote address vào hai IP thành viên còn lại và cập nhật rule của đợt trước. SQL vẫn chỉ kết nối local. Kiểm tra cổng từ máy khác sau khi Host đã mở listener:

```powershell
Test-NetConnection 10.251.30.123 -Port 9001
Test-NetConnection 10.251.30.123 -Port 9100
```

Hai lệnh kiểm tra cổng thực hiện sau khi Host đã mở listener.

## 3. Mỗi máy khởi động Host của mình

Mở terminal riêng cho Host. Ví dụ máy 1, máy 2 và máy 3 thay $node bằng 2 và 3 tương ứng.

```powershell
$node = 1
$secret = Read-Host 'Mật khẩu PFX' -AsSecureString
$env:DE6_TLS_CERTIFICATE_PASSWORD = [System.Net.NetworkCredential]::new('', $secret).Password
$env:DE6_HOST_TLS_CONFIG = (Resolve-Path "config/lan/secrets-s$node.json").Path
./scripts/start-server.ps1 -NodeId $node -ConfigPath "config/lan/s$node.json" -Configuration Release -NoBuild
```

Host ban đầu hiển thị RECOVERING và mở listener TLS. Khi cả ba Host đang chạy và dùng chung bộ TLS mới, người vận hành giữ khóa admin trên máy Quân (S3), mở terminal khác trên máy này.

```powershell
$secret = Read-Host 'Mật khẩu PFX admin' -AsSecureString
$env:DE6_ADMIN_CERTIFICATE_PASSWORD = [System.Net.NetworkCredential]::new('', $secret).Password
dotnet src/De6.Server.Host/bin/Release/net10.0/De6.Server.Host.dll --config config/lan/s3.json --recover data/tls-lan-master-20261203/admin-bootstrap.json
```

Recovery Bootstrap audit ba DB seed rồi xác minh manifest, bật S1/S2 thành BackupReady và S3 thành PrimaryReady. Nếu thao tác bị ngắt, chạy lại cùng request, RunId và checkpoint. Dùng workflow recovery trong docs/operations/RECOVERY_V13.md để khôi phục cụm đã có lịch sử sau restart.

## 4. Mỗi máy mở một quầy thật

Máy 1 chạy ClientId 1, máy 2 chạy ClientId 2, máy 3 chạy ClientId 3. Ví dụ máy 1

```powershell
$env:DE6_CLIENT_TLS_PINS = (Resolve-Path data/tls-lan-20261203/client-pins.json).Path
./scripts/start-client.ps1 -ClientId 1 -ConfigPath config/lan/c1.json -Configuration Release -NoBuild
```

Đăng nhập A/B/C bằng mật khẩu đã nhập lúc provision. C1 dùng A, C2 dùng B, C3 dùng C. Quầy sử dụng Host qua TLS. S1/S2/S3 nhân bản dữ liệu qua cổng peer.

## 5. Checklist kiểm thử ba máy

1. Trên từng máy, SSMS mở đúng database de6_S1, de6_S2 hoặc De6_Lan_S3. Kiểm tra dbo.NodeState có NodeId tương ứng và DatasetId chung.
2. Cả ba quầy đăng nhập được và đọc cùng sơ đồ 10 ghế.
3. Ba quầy cùng giữ một ghế. Có một kết quả OK_HELD, hai kết quả SEAT_BUSY.
4. Quầy giữ ghế xác nhận để nhận vé. Cả ba quầy tải lại và thấy ghế SOLD.
5. Giữ ghế khác rồi hủy. Cả ba quầy tải lại và thấy ghế AVAILABLE.
6. Đối chiếu log, LastAppliedIndex, hash và digest ở cùng mốc K để kiểm dữ liệu các bản sao. Chờ replication hoàn tất hoặc catch-up theo runbook nếu có backup chậm.
7. Khi thử mất primary, thực hiện fencing và recovery Promotion trong runbook. Bully chọn ứng viên, sau đó người vận hành xác minh và cấp quyền phục vụ qua recovery.

Các kết quả test trên một laptop trước đây là bằng chứng cho môi trường đó. Ghi lại kết quả mới khi nhóm chạy thật trên đủ ba máy.
