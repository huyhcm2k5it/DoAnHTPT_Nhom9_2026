# Chạy LAN ba laptop: một phiên, đổi IP không đổi chứng chỉ

Áp dụng cho **Dashboard điều khiển qua Agent**. S3 điều phối màn hình và phiên kiểm thử; quyền Primary của bán vé vẫn do quy trình bootstrap/phục hồi quyết định. S1, S2, S3 mỗi máy giữ một SQL `SQLEXPRESS` local. Quầy thứ tư chỉ cần gói client của ca đang chạy.

## Chuẩn bị một lần

1. Cả ba máy dùng Windows, Git, **.NET SDK 10.0.404** và SQL Server Database Engine `SQLEXPRESS`. S1/S2/S3 có thể cài SDK vào `.tools/dotnet`; script ưu tiên bản đó. SSMS chỉ để xem SQL.
2. Mỗi máy lấy cùng repository và nhánh `develop`. Khi S3 phát phiên, script S1/S2 tự lấy đúng commit S3 nếu Git chưa có. Không sao chép DLL hoặc ZIP chương trình giữa máy.
3. Cho phép các laptop trao đổi TCP 9200 (Agent), 9001 (quầy) và 9100 (peer) trên mạng dùng để demo. Giữ TLS và firewall; nếu Wi-Fi trường chặn kết nối ngang, đổi sang hotspot/router cho phép các máy nhìn thấy nhau. Không có script nào có thể vượt chặn mạng vật lý.
4. S3 tại repository chạy `./scripts/run-lan-controller.ps1` **không có `-ControllerPath`**. Lần này script build bản sạch từ Git rồi mở Dashboard. Nhập ba IP hiện tại, tạo bộ demo LAN. S3 gửi **mỗi gói S1/S2 nhỏ** cho đúng máy và mật khẩu bàn giao qua kênh riêng. Khóa operator ở S3. Tạo phiên bằng bản này **một lần** để chứng chỉ có tên TLS cố định `de6-lan-s1/s2/s3`; gói cũ chỉ có SAN IP không thể đổi IP an toàn.
5. Ghi lại đường dẫn `controller/profile.json` ở S3 và thư mục gói S1/S2/S3. Đóng Dashboard sau khi tạo gói rồi dùng lệnh hằng ngày bên dưới.

## Mỗi buổi học hoặc sau khi IP thay đổi

**Cách dễ nhất:** bấm đúp `Run-S1.cmd`, `Run-S2.cmd` hoặc `Run-S3.cmd` ở thư mục repository, đúng vai của laptop. Lần đầu nhập đường dẫn gói/controller; lần sau nhấn Enter dùng lại. Nhập cùng bảng ba IP trên cả ba máy, nhấn Enter nếu giá trị gợi ý vẫn đúng. Script hiển thị IPv4 hiện tại của máy để đối chiếu. S3 mở Dashboard và Agent, S1/S2 mở Agent.

Các lệnh PowerShell dưới đây là cách tương đương nếu nhóm muốn chạy bằng terminal.

Đầu tiên xem IPv4 Wi-Fi thực tế trên từng máy (`ipconfig`); thống nhất đúng ba giá trị. Ví dụ dưới đây thay cả ba IP và đường dẫn gói bằng giá trị của buổi đó. **Dừng ca qua Dashboard và đóng Agent cũ trước khi đổi IP.** Không xóa SQL, không cấp Primary bằng tay.

**S1/Huy** — một terminal:

```powershell
./scripts/run-lan-node.ps1 -NodeId 1 -PackagePath 'C:\DE6\S1' -S1Ip 'IP_S1' -S2Ip 'IP_S2' -S3Ip 'IP_S3'
```

**S2/Khoa** — một terminal:

```powershell
./scripts/run-lan-node.ps1 -NodeId 2 -PackagePath 'C:\DE6\S2' -S1Ip 'IP_S1' -S2Ip 'IP_S2' -S3Ip 'IP_S3'
```

**S3/Gia Quân** — một terminal; script mở Dashboard và chạy Agent S3:

```powershell
./scripts/run-lan-controller.ps1 -ControllerPath 'C:\DE6\session\controller\profile.json' -S1Ip 'IP_S1' -S2Ip 'IP_S2' -S3Ip 'IP_S3'
```

Lần đầu trên S1/S2 nhập **mật khẩu bàn giao** khi script hỏi để tạo DPAPI theo tài khoản Windows của chính máy đó. Về sau không nhập lại nếu cùng tài khoản. Đây không phải mật khẩu quầy A/B/C.

Script tự build bản sạch từ **đúng commit của S3** nếu chưa có, bằng SDK đã chốt; về sau dùng cache. Nó so hash nguồn và DLL với manifest trong gói node trước khi chạy Agent. Khi đổi IP, nó cập nhật các file cấu hình session trên từng máy, nhưng **giữ nguyên DatasetId phiên, pin, chứng chỉ và database**. Chứng chỉ vẫn được kiểm tra SAN theo tên cố định, pin SHA-256 và hạn dùng; không bỏ xác thực TLS.

Trên Dashboard S3, chọn controller của phiên, bấm **Kết nối**; phải thấy cả ba Agent READY. Sau đó **Chuẩn bị ca mới** mới bật Host và tạo DB riêng cho ca. Bootstrap/cấp quyền Primary theo đúng bước có xác nhận. Chỉ mở quầy khi Host có SQL khỏe và vai trò phục vụ đúng. IP đổi không tự mở lại ca cũ hoặc tự phục hồi lịch sử ca cũ.

## Nếu bị chặn

| Thông báo | Việc cần kiểm tra |
| --- | --- |
| SDK khác 10.0.404 | Cài đúng SDK một lần; script không âm thầm build bằng SDK khác |
| IP của S1/S2/S3 không có trên laptop đó | Đọc lại `ipconfig` và gõ đúng vai |
| Source/DLL khác manifest S3 | Lấy đúng gói node của phiên mới và commit trên Git; script từ chối chạy bản lệch |
| Không tới được cổng 9200/9001/9100 | Kiểm tra ba máy cùng mạng cho phép kết nối ngang, IP, tiến trình và firewall |
| Chứng chỉ gói cũ chỉ có SAN IP | S3 tạo **một phiên mới** bằng bản ổn định IP, gửi lại gói node nhỏ |
| Agent/Host cũ còn mở | Dừng ca đúng phạm vi, đóng Agent rồi chạy lại; dữ liệu SQL giữ nguyên |
| Chứng chỉ hết hạn | S3 cấp phiên mới; không chỉnh pin hoặc vô hiệu TLS |

Đây là cách chạy cho **ca mới của ngày demo**. Nếu đang có ca nghiệp vụ dở hoặc pending `UNKNOWN`/recovery, giữ bằng chứng và xử lý theo [runbook phục hồi](RECOVERY_V13.md) trước; không coi đổi IP là reset ca.

Kết quả đã kiểm và giới hạn: [biên bản kiểm chứng LAN/IP](../testing/LAN_STABLE_IP_REVIEW.md).
