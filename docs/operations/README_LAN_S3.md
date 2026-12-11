# Quy định chạy LAN chung — S3 điều phối

> **Cách chạy nhanh khi IP Wi-Fi thay đổi:** xem [LAN_QUICKSTART.md](LAN_QUICKSTART.md). Đây là lối dùng bản sạch từ cùng commit/SDK, chỉ đổi ba IP mỗi buổi, không chuyển DLL thủ công. Quy trình ZIP bên dưới là phương án bàn giao thủ công cho phiên cũ.

Tài liệu này viết theo vai trò **S3/Gia Quân là người điều phối phiên chạy**. S1/Huy và S2/Văn Khoa nhận bộ chương trình và gói node từ S3. Quy trình áp dụng cho tab **LAN · Bộ demo LAN · điều khiển qua agent**.

**Quy trình ZIP thủ công trong tài liệu này:** một bộ nguồn và Release do S3 phát hành, một phiên LAN chung, mỗi máy đúng một Agent/Host; cả ba chạy bằng `-NoBuild`. Với cách chạy nhanh được khuyến nghị ở trên, script tạo bản sạch từ cùng commit/SDK rồi tự so hash trước khi bật Agent.

## 1. Phân vai và điều kiện chung

| Máy | Việc phải làm | Gói riêng | Quầy |
| --- | --- | --- | --- |
| S1 — Huy | Chạy Agent NodeId 1; Host S1 do Dashboard bật | S1 | C1 / A |
| S2 — Văn Khoa | Chạy Agent NodeId 2; Host S2 do Dashboard bật | S2 | C2 / B |
| S3 — Gia Quân | Phát hành bản chạy; giữ controller; mở Dashboard và Agent NodeId 3 | S3 và controller | C3 / C |

S3 điều phối kiểm thử không đồng nghĩa S3 luôn là Primary nghiệp vụ. Bootstrap của các ca hiện tại chọn S3; sau ca phục hồi, Primary có thể là S2. Dashboard vẫn chạy trên S3 nếu chỉ Host S3 bị dừng. Tắt cả laptop S3 thì Dashboard trên đó cũng dừng.

Trên mỗi máy chạy server: Windows, .NET 10 phù hợp để chạy script/WinForms, SQL Server Database Engine với instance `SQLEXPRESS` đang hoạt động và quyền Windows đủ tạo database demo. Nhóm thống nhất dùng .NET SDK 10 trên cả ba máy cho đơn giản; chỉ S3 thực hiện build bản phát hành. SSMS dùng để quan sát SQL. Đồng bộ giờ Windows và kiểm tra ba máy liên lạc được qua LAN.

IP được nhập theo Wi-Fi/LAN **của buổi chạy**, không lấy IP cũ trong README làm mặc định. S3 ghi bảng IP và xác nhận với S1/S2 trước khi cấp gói.

| Kết nối | Cổng | Kiểm tra khi nào |
| --- | --- | --- |
| Dashboard → Agent | TCP/TLS 9200 | Sau khi từng Agent đã chạy |
| Quầy → Host | TCP/TLS 9001 | Sau khi Dashboard đã bật Host |
| Host ↔ Host / operator | TCP/TLS 9100 | Sau khi Host đã chạy |
| Host → SQL | SQL local trên chính máy Host | Khi chuẩn bị và khởi động Host |

Firewall phải cho phép đúng chương trình/cổng và các máy tham gia. Không tắt toàn bộ firewall để xử lý lỗi. Cổng chưa mở khi tiến trình chưa chạy không tự chứng minh firewall sai.

## 2. Những thứ phải giống và những thứ riêng từng máy

| Thành phần | Quy định |
| --- | --- |
| Nguồn và binary | Cùng một ZIP phát hành; giữ nguyên tất cả DLL/EXE/JSON runtime và cấu trúc thư mục |
| Xuống dòng | Theo `.gitattributes`; nguồn quy định LF. Không để editor/Git tự đổi file trong bộ đang chạy |
| Phiên LAN | Ba gói có cùng LanSessionId, membership, bộ pin và danh tính phiên quản lý |
| Gói node | LocalNodeId 1/2/3 tương ứng; chỉ giữ private key của node đó |
| Controller | S3 giữ `controller/operator.pfx`; không gửi khóa này cho S1/S2 |
| SQL | Mỗi Host dùng SQL local; không trỏ cả ba Host vào một SQL từ xa |
| Ca kiểm thử | Dashboard sinh ca mới và DatasetId nghiệp vụ mới; ba node của cùng ca phải có cùng DatasetId |
| Bí mật | Mật khẩu bàn giao gửi riêng; DPAPI tạo trên tài khoản Windows của máy nhận |

Ba máy có thể giải nén bộ chương trình ở đường dẫn khác nhau. Agent cài lại đường dẫn gói node khi chạy; dữ liệu nhận diện node/phiên và pin phải giữ nguyên. Chỉ sao chép gói đúng vai, không đổi NodeId bằng cách sửa tay.

## 3. S3 phát hành một bộ chương trình duy nhất

Thực hiện khi nâng hoặc chuẩn bị bản phát hành mới. Với phiên đang chạy, hoàn tất hoặc xử lý recovery còn dở trước; thu thập bằng chứng và dừng đúng Host/worker qua Dashboard, sau đó đóng Dashboard và các Agent. Giữ database, RequestId, RunId và checkpoint. Không ghi đè binary đang chạy.

Trong repository phát triển của S3, kiểm tra thay đổi chưa commit trước khi cập nhật. Không bỏ thay đổi của thành viên. Lệnh cập nhật nhánh đã được nhóm chọn là `git pull --ff-only origin develop`; nếu thất bại thì xử lý nhánh/thay đổi trước khi phát hành. Ghi lại commit bằng `git rev-parse HEAD`.

Tạo bộ mới ở thư mục **chưa tồn tại, ngoài repository**. Script sau build Release rồi chép nguồn và runtime vào bộ đó:

```powershell
$releasePath = 'C:\DE6\releases\DE6_R01'
./scripts/export-demo-bundle.ps1 -Destination $releasePath
if ($LASTEXITCODE -ne 0) { throw 'Export/build failed; do not distribute this folder.' }
Copy-Item -LiteralPath ./docs/operations/README_LAN_S3.md -Destination (Join-Path $releasePath 'README_LAN_S3.md')
$releaseZip = 'C:\DE6\releases\DE6_R01.zip'
Compress-Archive -Path (Join-Path $releasePath '*') -DestinationPath $releaseZip
Get-FileHash -LiteralPath $releaseZip -Algorithm SHA256
```

S3 giữ nguyên thư mục `DE6_R01` vừa xuất để chạy. Gửi **cùng ZIP đó** cho S1/S2 và gửi SHA256 để đối chiếu. Người nhận dùng `Get-FileHash` kiểm tra ZIP trước khi giải nén vào thư mục mới. Không chép đè lên repository hoặc thư mục chạy cũ vì DLL thừa cũng có thể làm khác manifest.

Sau khi xuất: S1/S2 không tự build; S3 cũng không build lại bộ phát hành. Không `git pull`, chỉnh source, chạy script build/test có build, hoặc trộn DLL từ máy khác trong bộ đang dùng. Code mới được làm trong repository phát triển rồi phát hành thành `R02` theo cùng quy trình.

ZIP chương trình không chứa gói private key/tài khoản. Script xuất giới hạn nguồn và runtime; S3 vẫn kiểm tra nội dung trước khi chia sẻ. Giữ các gói phiên LAN ở ngoài thư mục phát hành. Giữ README này cùng bộ chương trình vì script export không tự đóng gói toàn bộ tài liệu dự án.

## 4. S3 tạo và bàn giao phiên LAN

Từ **chính thư mục phát hành vừa xuất**, mở Dashboard bằng `-NoBuild`:

```powershell
Set-Location 'C:\DE6\releases\DE6_R01'
./scripts/start-dashboard.ps1 -NoBuild
```

Nếu chỉ có dotnet cục bộ, đặt `DOTNET_ROOT` và PATH theo README gốc trước khi chạy. Bộ export không chép SDK trong `.tools`; máy nhận phải có môi trường .NET phù hợp.

Trong Dashboard:

1. Chọn tab **LAN · ba máy**; điền đúng IP S1/S2/S3 đã xác nhận. Bundle có thể không chứa `config/lan`, nên không dựa vào IP tự điền.
2. Chọn **Tạo bộ demo LAN**; chọn thư mục phiên ngoài bundle, ví dụ `C:\DE6\sessions`. Nhập mật khẩu bàn giao ít nhất 12 ký tự và xác nhận lại.
3. Dashboard tạo một thư mục session gồm `controller`, `S1`, `S2`, `S3`. Mới tạo gói chưa có nghĩa SQL/Host đã chạy.
4. S3 giữ `controller` và gói S3. Gửi riêng S1 cho Huy, S2 cho Khoa; gửi mật khẩu bàn giao bằng kênh riêng.
5. Ghi tên bản phát hành, SHA256 ZIP, commit, SessionId và IP vào ghi chú phiên. Không ghi mật khẩu vào Git, README hoặc log báo cáo.

Gói node có `secrets-transfer.json` mã hóa. File `profile.json.secrets.dpapi` từ máy phát hành có thể không đọc được trên máy nhận; đây là tình huống dự kiến. Script khởi động hỏi mật khẩu để import trên máy nhận khi cần. Chạy bằng cùng tài khoản Windows đã import cho những lần sau.

Mật khẩu bàn giao, mật khẩu PFX và mật khẩu quầy A/B/C có mục đích khác nhau. S1/S2 không lấy mật khẩu bàn giao để đăng nhập bán vé. S3 cung cấp tài khoản quầy từ **Tài khoản / Copy** của đúng ca.

Nếu giữ phiên cũ nhưng chuyển Dashboard S3 sang bundle mới: chỉ thực hiện khi đã dừng ca và xử lý recovery dở; kiểm tra `repository` trong `controller/profile.json` trỏ đúng thư mục bundle S3 đang dùng. Giữ nguyên identity, root đúng thư mục controller thực tế, secret store, pin và tài khoản. Không tái sử dụng manifest cũ để tuyên bố một binary mới là cùng phiên bản.

## 5. Cả ba máy bật Agent từ cùng bộ phát hành

Mỗi máy mở PowerShell tại thư mục `DE6_R01` của mình, chạy một lệnh tương ứng. Đường dẫn gói dưới đây là ví dụ; thay bằng thư mục node đã nhận, có `profile.json` trực tiếp bên trong.

```powershell
# S1 / Huy
./scripts/start-lan-agent.ps1 -NodeId 1 -PackagePath 'C:\DE6\sessions\PHIEN_CHUNG\S1' -NoBuild
```

```powershell
# S2 / Khoa
./scripts/start-lan-agent.ps1 -NodeId 2 -PackagePath 'C:\DE6\sessions\PHIEN_CHUNG\S2' -NoBuild
```

```powershell
# S3 / Gia Quan — terminal khac voi Dashboard
./scripts/start-lan-agent.ps1 -NodeId 3 -PackagePath 'C:\DE6\sessions\PHIEN_CHUNG\S3' -NoBuild
```

Nhập mật khẩu bàn giao khi được hỏi, không đưa mật khẩu vào dòng lệnh. Giữ terminal Agent mở. Agent kiểm tra PFX/pin và mở cổng 9200; chưa bật Host, chưa cấp Primary và chưa tạo dữ liệu bán vé.

Trong chế độ này **không chạy thêm `start-server.ps1` bằng `config/lan/sN.json`**. Dashboard sẽ bật đúng Host và cấu hình ca qua Agent. Host mở tay từ bộ khác có thể chiếm cổng hoặc dùng DatasetId khác.

## 6. S3 bật cụm rồi nhóm mới bán vé

1. Trên Dashboard chọn **Bộ demo LAN · điều khiển qua agent**.
2. Chọn đúng `controller/profile.json` của phiên vừa bàn giao; không chọn gói S1/S2/S3 hoặc profile trong `cases`.
3. Bấm **Kết nối**. Phải thấy READY của cả ba Agent đúng phiên. Đây mới là READY của Agent.
4. Chọn ca cần dùng rồi bấm **Chuẩn bị ca mới**. Dashboard kiểm tra session và manifest, yêu cầu từng máy chuẩn bị DB và bật Host. Sai nguồn/DLL phải dừng ở BLOCKED, không bỏ qua kiểm tra.
5. Host ban đầu ở **RECOVERING**. Bước đầu của các ca hiện có là **Bootstrap ba DB seed**; S3 đọc điều kiện rồi xác nhận cấp quyền cho ca mới. Không dùng Bootstrap như cách khôi phục dữ liệu đang có lịch sử.
6. Chỉ bán vé khi thấy S3 `PRIMARYREADY`, S1/S2 `BACKUPREADY`, SQL khỏe và cùng DatasetId nghiệp vụ.
7. S3 mở quầy từ **Mở quầy**, hoặc gửi cho từng máy `cN.json` và `client-pins.json` của **ca đang chạy** cùng tài khoản tương ứng. Cấu hình gốc của session không thay cho cấu hình ca.

Nếu quầy chạy trên S1/S2, đặt đường dẫn tới bộ client đúng ca; ví dụ C1:

```powershell
$clientCase = 'C:\DE6\client-cases\CA_DANG_CHAY'
$env:DE6_CLIENT_TLS_PINS = Join-Path $clientCase 'client-pins.json'
$env:DE6_CLIENT_RUNTIME_ROOT = Join-Path $clientCase 'runtime'
./scripts/start-client.ps1 -ClientId 1 -ConfigPath (Join-Path $clientCase 'c1.json') -Configuration Release -NoBuild
```

Không đổi `dataDirectory` trong cN.json tùy ý; dùng biến runtime root để đặt nơi lưu pending. C2 dùng ClientId 2/B, C3 dùng ClientId 3/C. Máy thứ tư chỉ chạy C2 nhận gói **Xuất gói client C2 cho máy thứ tư** và chạy `Run.cmd`; không cần SQL/Agent. Tránh dùng lẫn quầy/ca và tài khoản cũ.

**Chọn một mục đích cho mỗi ca:** nếu demo bán vé bằng tay, Bootstrap xong thì thao tác các quầy và không chạy tiếp các bước fault tự động trong ca đó. Nếu chạy T07/T08/... tự động, không phát sinh thêm giao dịch tay. Oracle của các ca tự động yêu cầu lịch sử cụ thể; giao dịch ngoài kịch bản có thể làm ca FAIL.

## 7. Bảng mốc để cả nhóm xác nhận

| Mốc | Điều kiện cần thấy | S3 được làm tiếp |
| --- | --- | --- |
| Bản phát hành | Cả ba nhận cùng ZIP/SHA256, không tự build | Bàn giao phiên |
| Agent READY | Ba Agent liên lạc được, cùng session | Chuẩn bị ca |
| Host RECOVERING | Ba Host bật đúng ca, SQL/TLS qua kiểm tra | Xác nhận Bootstrap của ca seed mới |
| Nghiệp vụ READY | Một PrimaryReady, hai BackupReady, SQL khỏe | Mở quầy hoặc chạy đúng kịch bản |
| Kết thúc | Có report/log/SQL theo ca; xác minh cleanup | Dừng hoặc chuẩn bị ca khác |

Không báo "đã chạy ba máy" chỉ dựa trên ba Agent READY. Không báo "đã bán vé được" chỉ vì thấy cửa sổ đăng nhập.

## 8. Xử lý lệch phiên bản và các lỗi thường gặp

| Thông báo / biểu hiện | Kiểm tra và xử lý |
| --- | --- |
| Khác session | Chọn đúng controller và bộ node cùng phiên; không sửa SessionId/DatasetId để ép khớp |
| Khác `.cs`, `.ps1`, `.sln`, SQL | Có thể khác nội dung, BOM hoặc LF/CRLF. Phân phối lại bộ nguồn nguyên byte của S3; cùng commit chưa đủ |
| Khác DLL/EXE/deps/runtimeconfig | Nhận lại toàn bộ bundle đã build từ S3; không chỉ thay một DLL và không build riêng ở S1/S2 |
| File/binary đổi sau Agent startup | Dừng ca đúng phạm vi, dừng Agent, cài đúng bundle rồi bật lại bằng `-NoBuild` |
| Port 9200 không liên lạc | Kiểm tra Agent có chạy/bind đúng IP, mạng và firewall. Đối chiếu session sau khi TCP qua |
| Port 9001/9100 chưa mở | Kiểm tra Host đã được Dashboard bật chưa; Agent chạy một mình không mở hai cổng này |
| TLS/PFX lỗi | Kiểm tra pin, SAN/IP, giờ Windows, mật khẩu PFX và quyền đọc khóa. Không bỏ xác thực TLS |
| DPAPI không đọc được | Dùng encrypted transfer và mật khẩu bàn giao trên đúng tài khoản Windows; không chép DPAPI từ máy khác để thay import |
| Đăng nhập sai / sai DatasetId | Lấy tài khoản và client config của đúng ca, đúng quầy. Mật khẩu bàn giao không phải mật khẩu quầy |
| SQL lỗi | Kiểm tra dịch vụ SQLEXPRESS, quyền Windows và log SQL của node. Không xóa DB hoặc sửa NodeState để ép READY |

Khi S1 lệch S3, S3 lấy hai file từ `controller/cases/<CaseId>/`: **`source-manifest.json`** là bản yêu cầu; **`source-manifest-s1.json`** là bản S1 trả về khi phát hiện sai khác, nếu có. Với S2 dùng tên tương ứng. Gửi manifest để tìm đường dẫn khác; manifest tự nó không thay được DLL.

Khắc phục bằng thư mục bundle mới nguyên vẹn, giữ gói node và dữ liệu cũ ở nơi riêng. Không chỉnh `sourceSha256`, không tắt kiểm tra build/TLS và không tạo Primary bằng cách sửa SQL. Sau thay bản, bật lại Agent và để Dashboard đối chiếu ca mới. Chỉ kết luận đã khớp khi phép đối chiếu thực tế qua được.

## 9. Đổi IP, đổi ca và dừng

**Đổi IP:** với phiên mới tạo bằng bản stable-IP, dùng ba lệnh trong [LAN quickstart](LAN_QUICKSTART.md) sau khi dừng Agent/Host. Chứng thư có SAN tên node cố định, endpoint IP thay đổi đồng bộ, pin và dataset giữ nguyên. Phiên cũ có chứng thư chỉ chứa SAN IP phải tạo gói mới một lần; không sửa một `host` đơn lẻ. Với ca có lịch sử cần tiếp tục dùng, đối chiếu recovery/pending trước khi đổi mạng.

**Đổi ca:** S3 chuẩn bị ca mới, nhóm nhận đúng config/pin/tài khoản ca đó. Dùng **Đổi ca** trên client khi thích hợp, giữ pending UNKNOWN của dataset cũ. Muốn tra yêu cầu cũ, cụm phải thực sự phục vụ lại dataset cũ; chọn lại file client không tự phục hồi dữ liệu server.

**Dừng ca điều khiển:** S3 dùng **Dừng ca LAN**, đợi xác minh dừng đúng Host/worker; Agent và DB được giữ. Nếu bị ngắt giữa Prepare, đối chiếu log/tiến trình thực tế: bản Dashboard hiện tại có thể ghi thông báo "ngắt theo dõi" thiếu chính xác khi scenario chưa được tạo. Không dựa riêng vào câu thông báo đó để khẳng định Host không bị dừng. Sau khi cleanup xác minh, từng máy mới đóng Agent.

**Chỉ theo dõi:** chế độ **Cụm hiện tại · chỉ theo dõi** đọc cấu hình cụm trực tiếp trong `config/lan`; đó là cách vận hành khác, không tự tiếp quản ca do Agent tạo. Ngắt theo dõi không dừng Host. Bundle export có thể không có config/lan; muốn dùng chế độ này phải provision bộ theo dõi đúng cụm hiện tại riêng.

## 10. Bằng chứng S3 phải thu

Ghi bản phát hành/ZIP SHA256/commit, session/case/DatasetId, IP, thời gian và vai trò từng máy. Thu report của controller, manifest hai bên, `lan-observations.jsonl` và log Host/Agent/SQL của cả ba node trong gói/cases tương ứng. Giữ RequestId/RunId/checkpoint khi lỗi; lọc bí mật trước khi chia sẻ báo cáo.

Bộ demo chính thức gồm 10 ca Dashboard T07/T08/T10/T11/T16/T17/T18/T20/T22/T29 và 5 ca tay T01/T02/T03/T04/T09 tại [TEST_MATRIX](../testing/TEST_MATRIX.md). Năm ca tay theo [hướng dẫn](../testing/MANUAL_DEMO_TESTS.md), không tự báo PASS. Unit/SQL/TLS/expiry vẫn là hồi quy kỹ thuật; loopback không thay record ba laptop. Sau FINAL, ca chờ các replica hội tụ để đối chiếu; T11 có bước bắt kịp S2 tường minh, audit cuối chỉ đọc. FINAL vẫn chỉ cần Primary và ít nhất một Backup lưu bền.

Tài liệu này quy định cách chạy để giảm lỗi triển khai, không tuyên bố mọi ca LAN đã nghiệm thu. Xem thêm [hardening và đổi ca](HARDENING_AND_CASE_SWITCH.md), [phục hồi V13](RECOVERY_V13.md), [ma trận kiểm thử](../testing/TEST_MATRIX.md).
