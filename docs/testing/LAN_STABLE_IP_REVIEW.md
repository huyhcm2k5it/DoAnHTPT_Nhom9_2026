# Kiểm chứng cách chạy LAN và IP thay đổi — 10/12/2026

Phạm vi: chuẩn hóa cách dựng bản chạy, khởi động S1/S2/S3 và tách địa chỉ IP khỏi tên TLS. Không thay thuật toán Primary–Backup/Bully, schema SQL hoặc quy trình cấp quyền phục hồi.

## Hành vi mới

- `Run-S1.cmd`, `Run-S2.cmd`, `Run-S3.cmd` mở trình hỏi cấu hình. Nhớ đường dẫn gói/controller trên chính máy; hiển thị IPv4 hiện tại; ba máy dùng cùng bảng IP.
- Bản chạy được dựng từ `git archive` của đúng commit trong manifest S3, SDK 10.0.404, `SourceRevisionId` tường minh và `ContinuousIntegrationBuild=true`. Bản sạch ở `.tools/lan-releases`; lần sau kiểm tra cache rồi dùng lại. Không ghi đè bộ đang chạy.
- Manifest kiểm cả nguồn, marker commit và DLL/EXE/JSON Release trong `src` và `tools`. Gói node mang manifest của S3. Vẫn chặn lệch phiên/binary trước khi Dashboard chuẩn bị SQL.
- TCP dùng IP hiện tại; TLS dùng SAN tên cố định `de6-lan-sN` cùng pin SHA-256 và thời hạn chứng thư. Cập nhật IP của session giữ dataset, pin và khóa. Gói cũ chỉ có SAN IP cần tạo lại một phiên bằng bản mới một lần.
- Script S3 kiểm tra gói/phiên/IP trước khi cập nhật controller. Không cho build lại trong thư mục release đã xác minh nếu thiếu `-NoBuild`.

## Kết quả thật đã thu

| Kiểm tra | Kết quả |
| --- | --- |
| Hai build sạch ở hai đường dẫn, cùng SDK/commit nền `015c002` | 257/257 artifact `src` trùng SHA-256; đây là phép thử tính tái lập, không phải nghiệm thu ba máy |
| Build solution với mã TLS mới | PASS, 0 warning, 0 error |
| Smoke và toàn bộ thư mục `tests/unit` theo danh sách test chính thức | 12 suite PASS; gồm 102 kiểm tra Demo và 31 kiểm tra TCP |
| TLS thật trên loopback, chứng thư chỉ có SAN tên S1 nhưng TCP kết nối bằng IP | PASS; dùng PFX nạp theo Windows UserKeySet |
| Đổi IP controller/node và đọc lại config | PASS; server/client nhận cùng bảng IP, DatasetId và pins giữ nguyên; bảng IP trùng bị từ chối trước ghi |
| T07 qua ba Agent/Host, SQL và TLS thật trên loopback | PASS, 26 assertion; retry đồng thời cùng identity, bootstrap có cấp quyền trong fixture và đối soát cuối ca |
| Guard của T07 | Lệch source bị chặn trước tạo SQL; sai DatasetId và dùng khóa peer làm operator bị từ chối; cleanup ba Host/worker xác minh |
| `prepare-lan-release.ps1` bằng Windows PowerShell 5.1 | PASS sau khi sửa cách xử lý native stderr; bản `e08caa004cfe` có 239 file nguồn và 310 artifact; build 1 phút 51,73 giây trên máy kiểm tra |
| Dùng lại cache bằng PowerShell 5.1 | PASS; trả đúng một đường dẫn, không build lại; lần đo đầu 22,49 giây (không phải cam kết thời gian trên laptop khác) |
| Lệnh S1 hoàn chỉnh | PASS; đổi bảng IP fixture, Agent S1 nghe `127.0.0.1:9200`; dừng và xác minh hết listener |
| Lệnh S3 hoàn chỉnh | PASS; mở cửa sổ `DE6 · Theo dõi cụm & kiểm thử` và Agent S3; đóng cả hai fixture sạch |
| Nhập IP không hợp lệ ở trình Run | Bị chặn trước khởi động |
| IP S3 không thuộc laptop | Bị chặn; hash file controller trước/sau không đổi |

Log chi tiết cục bộ nằm trong `.tools/lan-unit-evidence`, `.tools/lan-loopback-verify/a11654a417cd` và `.tools/launcher-verify/45186e8d27f7` của worktree kiểm tra. Các thư mục chứa cấu hình/khóa fixture được Git bỏ qua. Không đưa PFX, DPAPI, mật khẩu hoặc gói node lên Git.

## Đối chiếu bản mã nguồn cuối

Commit mã nguồn `cc05cb12754e285992f56db7546fb98f2cfbdf71` đã được build sạch hai lần ở hai thư mục độc lập, cùng SDK 10.0.404. Kết quả: **239/239 file nguồn và 310/310 artifact trùng hash**, manifest tổng `7BF12662FD508DEF3F372AFC2178583CF215A394A8840E2A19231B37CEFE1BD5`. Hai build cùng máy; chưa suy rộng thành chứng nhận mọi môi trường Windows.

Build bản cuối: 0 warning, 0 error. Bộ Demo được chạy lại trên bản này: **102 checks PASS**. Hướng dẫn README.txt sinh trong gói node đã chuyển sang Run-S1/S2/S3; bỏ một kiểm tra tên TLS bị lặp. Thay đổi tiếp theo của báo cáo này chỉ ghi lại bằng chứng.

Biên nhận cục bộ: `.tools/lan-repro-final/cc05cb12754e/result.json`; log build độc lập ở cùng thư mục; log kiểm tra Demo ở `.tools/lan-unit-evidence/final-demo-tests.log`.

## Giới hạn cần nghiệm thu tại lớp

Chưa gọi đây là PASS ba laptop vật lý. Nhóm phải thử một lần trên mạng thực tế: ba Agent cùng phiên và manifest, ba Host SQL/TLS sẵn sàng, rồi giao dịch một quầy và xác nhận bản sao. Firewall và Wi-Fi có thể chặn kết nối giữa laptop; đổi IP không xử lý được chặn mạng đó.

Mỗi lần đổi mạng, dừng ca/Agent trước, nhập cùng bảng ba IP rồi chuẩn bị ca mới. Script không tự nối tiếp ca cũ có pending UNKNOWN hoặc recovery đang dở. Chứng chỉ hết hạn vẫn phải cấp lại; không bỏ SAN/pin để ép kết nối. T07 đã chạy trong lượt này; không suy rộng thành toàn bộ 10 ca Dashboard hay 36 ca của ma trận.

## Cơ sở kỹ thuật

`SslClientAuthenticationOptions.TargetHost` là tên dùng để kiểm tra chứng thư, có thể là tên DNS hoặc IP; kết nối TCP có thể vẫn mở tới IP đã cấu hình. [Microsoft: TargetHost](https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslclientauthenticationoptions.targethost?view=net-10.0).

Build tái lập cần cùng đầu vào và compiler; đường dẫn và dữ liệu Git cũng có thể ảnh hưởng binary. Vì vậy script chốt SDK/commit, lấy byte nguồn từ Git archive, dùng PathMap đã có và vẫn kiểm hash thực tế. [Microsoft: deterministic compilation](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-options/code-generation), [Microsoft: SourceRevisionId](https://learn.microsoft.com/en-us/dotnet/core/tools/csproj).
