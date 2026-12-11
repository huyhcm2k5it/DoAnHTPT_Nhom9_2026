# Máy thứ tư chạy quầy C4 / tài khoản D

C4 là quầy bán vé bổ sung, không phải server S4. Cụm vẫn có S1, S2, S3 và ba bản sao SQL. C4/D có thể chạy đồng thời với C1/A, C2/B, C3/C, cùng xem 10 ghế và có lịch sử đặt/vé riêng theo tài khoản.

## S3 chuẩn bị một lần cho phiên mới

1. Cập nhật cả ba máy server về cùng bản nguồn có hỗ trợ C4; build Release theo luồng launcher hiện có. Khi phát hành thay đổi, commit nguồn trước để launcher lấy đúng bản. Dừng các ca/Agent cũ trước khi đổi bản chạy; không xóa DB cũ.
2. Trên Dashboard S3, tab LAN, nhập IP ba server và **Tạo phiên LAN mới**. Phiên mới tạo A/B/C/D và cài hash mật khẩu D vào cả ba Host. Gửi gói S1, S2 tương ứng và mật khẩu bàn giao riêng như [LAN Quickstart](LAN_QUICKSTART.md).
3. Mỗi server chạy Agent đúng phiên. S3 kết nối đủ ba Agent, chọn **Bán vé thủ công**, rồi **Mở bán vé**; người vận hành xác nhận bootstrap sau khi kiểm tra đúng ba participant. Chờ một PRIMARYREADY, hai BACKUPREADY và SQL khỏe.
4. Chọn **Mở quầy bán vé → Xuất gói C4 / D cho máy thứ tư**. Chọn thư mục lưu. Gửi **toàn bộ thư mục `C4-<mã-ca>`** (có thể nén ZIP) cho An.
5. Mở **Tài khoản quầy**, lấy mật khẩu **D** và gửi riêng. Mật khẩu D khác mật khẩu bàn giao gói LAN. Gói C4 không chứa mật khẩu, SQL connection string, profile controller, Agent hay khóa PFX.
6. Trên cả S1/S2/S3, cho phép IP Wi-Fi hiện tại của An truy cập **TCP cổng client** (mặc định 9001) trong firewall. Không cần thêm IP An vào membership hoặc tạo chứng thư server S4. Các máy phải nhìn thấy nhau trên mạng.

Phiên A/B/C cũ vẫn dùng được nhưng chưa có D. Chỉ **Chuẩn bị ca mới** bên trong phiên cũ không thêm D; cần tạo **phiên LAN mới** một lần sau cập nhật. Không tự sửa hash/mật khẩu trong cấu hình để vượt kiểm tra phiên.

## Máy An cần làm

1. Cài **.NET Desktop Runtime 10 x64** trên Windows nếu chưa có. Không cần SDK, Visual Studio, SQL Server, SSMS hoặc Agent.
2. Giải nén cả gói vào thư mục có quyền ghi, ví dụ `C:\De6Client\C4-<mã-ca>`. Không chạy trực tiếp bên trong ZIP.
3. Mở **`Run.cmd`**. Đăng nhập **D** bằng mật khẩu S3 gửi riêng. Không sửa IP/cổng/hash trong gói nếu S3 đã xuất đúng ca.
4. Tải sơ đồ ghế, giữ một ghế trống rồi xác nhận mua hoặc hủy trước hạn giữ 60 giây. Vé của D nằm trong danh sách của D. A/B/C không được mua/hủy lượt giữ của D.

Máy An có thể gọi là “máy 4”, nhưng trong chương trình quầy là **C4**, `ClientId=4`, `OwnerId=D`. Không chạy `start-lan-agent.ps1 -NodeId 4`.

## Đổi ca, IP hoặc bản chạy

- Dừng giao dịch và xử lý hết kết quả UNKNOWN/PENDING trước khi đổi ca. Đóng C4 cũ, xuất/gửi gói C4 của **ca hiện tại**, mở `Run.cmd` trong gói mới. Gói ghi sẵn DatasetId, ba địa chỉ server và certificate pins; không tái dùng gói ca trước.
- S3 cập nhật IP phiên theo LAN Quickstart rồi xuất lại gói. Nếu IP máy An đổi, cập nhật firewall phía ba server. IP An không thuộc cấu hình cụm S1/S2/S3.
- Mỗi gói có `runtime/data/clients/c4` riêng. Không xóa runtime khi chưa xác định kết quả lệnh, không mở hai process C4 cùng thư mục pending.
- Khi Dashboard dừng ca, client C4 chạy ngoài Agent không bị tắt từ xa. An tự đóng cửa sổ; lần mở tiếp dùng gói mới. Không thấy kết nối không có nghĩa giao dịch đã thất bại.

Nếu không kết nối: trên máy An chạy `Test-NetConnection <IP-S1> -Port 9001`, tương tự S2/S3; kiểm tra Host đã mở bán, IP/firewall, DatasetId và gói hiện tại. Nếu thiếu runtime, cài bản **Desktop**, không chỉ ASP.NET Runtime. Không tắt kiểm tra TLS.

## Kiểm chứng kỹ thuật C4

Sau khi build Release, có thể chạy test độc lập trên một máy có SQL Express:

```powershell
dotnet .\tests\integration\De6.Demo.Lan.Tests\bin\Release\net10.0\De6.Demo.Lan.Tests.dll --repository . --evidence "$env:TEMP\De6-C4-verification" --approve-primary --counter-d
```

Lệnh tạo ba DB kiểm thử mới trên SQL cục bộ, dùng loopback và cổng 19001/19100/19200; không nghiệm thu mạng LAN vật lý. Nó kiểm tra gói di chuyển sang thư mục khác, đăng nhập TLS D trên ba Host, HOLD/CONFIRM/CANCEL, quyền sở hữu, retry cùng RequestId, restart C4, bốn quầy tranh một ghế và hội tụ SQL. Tiến trình test được dừng khi kết thúc, DB/bằng chứng được giữ lại.

C4 là mở rộng số quầy; bộ demo chính vẫn **10 ca Dashboard + 5 ca tay**. Không giao dịch tay C4 vào ca tự động vì có thể làm sai điều kiện của ca.
