# Chạy LAN ba laptop: một phiên, đổi IP không đổi chứng chỉ

Áp dụng cho **Dashboard điều khiển qua Agent**. S3 điều phối màn hình và phiên kiểm thử; quyền Primary của bán vé vẫn do quy trình bootstrap/phục hồi quyết định. S1, S2, S3 mỗi máy giữ một SQL `SQLEXPRESS` local. Quầy thứ tư chỉ cần gói client của ca đang chạy.

## Chuẩn bị một lần

1. Cả ba máy dùng Windows, Git, **.NET SDK 10.0.404** và SQL Server Database Engine `SQLEXPRESS`. S1/S2/S3 có thể cài SDK vào `.tools/dotnet`; script ưu tiên bản đó. SSMS chỉ để xem SQL.
2. Mỗi máy lấy cùng repository và bản đã thống nhất. Sau khi được duyệt và đưa lên `develop`, cả nhóm cập nhật bản đó trước khi S3 tạo phiên. Các thay đổi còn nằm ở nhánh cục bộ chưa thể tự tải sang máy khác. Khi S3 phát phiên, script S1/S2 lấy đúng commit của phiên nếu commit đã có trên nhánh chia sẻ; không sao chép DLL giữa các máy.
3. Cho phép các laptop trao đổi TCP 9200 (Agent), 9001 (quầy) và 9100 (peer) trên mạng dùng để demo. Giữ TLS và firewall; nếu Wi-Fi trường chặn kết nối ngang, đổi sang hotspot/router cho phép các máy nhìn thấy nhau. Không có script nào có thể vượt chặn mạng vật lý.
4. S3 tại repository chạy `./scripts/run-lan-controller.ps1` **không có `-ControllerPath`**. Lần này script build bản sạch từ Git rồi mở Dashboard. Nhập ba IP hiện tại, tạo bộ demo LAN. S3 gửi **mỗi gói S1/S2 nhỏ** cho đúng máy và mật khẩu bàn giao qua kênh riêng. Khóa operator ở S3. Tạo phiên bằng bản này **một lần** để chứng chỉ có tên TLS cố định `de6-lan-s1/s2/s3`; gói cũ chỉ có SAN IP không thể đổi IP an toàn.
5. Ghi lại đường dẫn `controller/profile.json` ở S3 và thư mục gói S1/S2/S3. Đóng Dashboard sau khi tạo gói rồi dùng lệnh hằng ngày bên dưới.

## Mỗi buổi học hoặc sau khi IP thay đổi

Bấm đúp file của máy mình ở thư mục repository. Dùng **Chọn thư mục** để chọn gói đã giải nén. Có thể dán đường dẫn vào ô đầu tiên.

| Máy | File | Thư mục chọn | Kết quả |
| --- | --- | --- | --- |
| S1 | `Run-S1.cmd` | Gói `S1` | Mở Agent S1 |
| S2 | `Run-S2.cmd` | Gói `S2` | Mở Agent S2 |
| S3 | `Run-S3.cmd` | Thư mục phiên chứa cả `controller` và `S3`, hoặc chọn `controller` | Mở Dashboard và Agent S3 |

1. Lần đầu trên S3, nếu chưa có gói, chọn **Tạo phiên LAN mới**. Dashboard sẽ mở để tạo bộ. Gửi từng máy đúng gói của nó và gửi mật khẩu bàn giao riêng. Giữ `controller` tại S3. Đóng Dashboard tạo gói rồi chạy lại `Run-S3.cmd`.
2. Kiểm tra ba ô IPv4, nhập cùng một bảng trên ba máy. Khi chỉ có một IPv4 LAN khả dụng, chương trình gợi ý địa chỉ đó cho máy hiện tại. Nếu có nhiều card mạng, đối chiếu địa chỉ Wi-Fi hoặc Ethernet đang dùng với các bạn.
3. Bấm **Mở Agent** hoặc **Mở Dashboard và Agent**. Giữ cửa sổ terminal đang chạy. Lần sau ứng dụng nhớ đường dẫn gói. Có thể dùng `scripts/run-lan-easy.ps1 -NodeId 1 -Console` để nhập bằng terminal.
4. Gói cũ vẫn trỏ về bản phát hành đã tạo ra nó. Để dùng tính năng mới, cả nhóm phải có cùng commit đã chia sẻ, sau đó S3 tạo phiên mới từ commit đó. Đổi IP trong cùng phiên không cần tạo chứng chỉ lại.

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

Run-S3 mở Dashboard với đúng phiên và tự chờ kết nối ba Agent. Nếu cần kết nối lại, bấm **Kết nối**; phải thấy cả ba Agent READY. Sau đó **Chuẩn bị ca mới** mới bật Host và tạo DB riêng cho ca. Bootstrap/cấp quyền Primary theo đúng bước có xác nhận. Chỉ mở quầy khi Host có SQL khỏe và vai trò phục vụ đúng. IP đổi không tự mở lại ca cũ hoặc tự phục hồi lịch sử ca cũ.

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

## Dashboard và bán vé trên nhánh cải tiến

Run-S3 mở sẵn tab LAN, nạp đúng controller vừa chọn và chờ ba Agent tối đa 45 giây. Kết nối kiểm tra cùng phiên, cùng bản chạy và cùng bảng IP/cổng/pin; chưa tạo SQL hoặc cấp Primary ở bước này. Nếu một máy chưa sẵn sàng, sửa nguyên nhân rồi bấm Kết nối lại.

Mỗi thẻ server phân biệt Agent với Host bán vé. ONLINE nghĩa là vừa nhận phản hồi Host; SQL/vai trò hiển thị riêng. Không liên lạc được không chứng minh tiến trình đã tắt; số liệu trước đó được ghi rõ là số liệu cũ. Agent còn chạy trong khi Host dừng là trạng thái hợp lệ trước khi mở bán.

Để demo nghiệp vụ bằng tay: Kết nối → Bán vé thủ công → Mở bán vé và xác nhận bootstrap → Tài khoản quầy → Mở quầy bán vé. Menu C1/S1, C2/S2, C3/S3 mở cửa sổ trên đúng laptop thông qua Agent. Nhập tài khoản quầy tương ứng A/B/C; dùng mật khẩu của phiên đang chọn. Agent phải chạy dưới tài khoản Windows đang đăng nhập tương tác để cửa sổ quầy hiện ra. Không dùng Windows Service cho Agent trong buổi demo.

Chế độ thủ công không tự báo PASS. Khi thu bằng chứng T01–T05, giữ nguyên cả ba Host. Dùng ca bán vé riêng nếu muốn thử ngắt S3. Xác nhận mua là mô phỏng, không chuyển tiền. Để kiểm thử có bằng chứng, chọn một ca Txx và Chuẩn bị ca; dữ liệu ca trước được giữ lại. Dừng ca đóng Host/quầy do ca sở hữu, giữ Agent và SQL. Không đổi IP khi đang có giao dịch chưa xác định hoặc ca phục hồi dở.
Biên bản mới: [kiểm thử giao diện, Dashboard và bán vé ngày 10/12](../testing/LAN_UI_REVIEW_20261210.md).

## Máy thứ tư chỉ chạy client C4 / D

Phiên LAN mới tạo tài khoản A/B/C/D; cụm vẫn chỉ S1/S2/S3. Khi ca đã mở bán, chọn **Mở quầy bán vé → Xuất gói C4 / D cho máy thứ tư**, gửi cả thư mục và gửi riêng mật khẩu D trong **Tài khoản quầy**. Máy nhận cài .NET Desktop Runtime 10 x64 rồi chạy `Run.cmd`, không cần SQL/Agent/repository. Cả ba server phải cho IP máy đó vào cổng client 9001. Với phiên cũ chưa có D, cập nhật đồng bộ và tạo phiên LAN mới một lần; tạo ca mới trong phiên cũ không bổ sung tài khoản. Xem [các bước S3 và máy An](CLIENT_C4.md).

## Bộ demo chính thức: 10 Dashboard + 5 thao tác tay

- **Dashboard:** T06, T07, T08, T09, T10, T11, T12, T13, T14, T15. Chọn mã, Chuẩn bị ca rồi chạy từng bước; xác nhận riêng khi bootstrap/promotion.
- **Thao tác tay:** T01, T02, T03, T04, T05. Chọn Bán vé thủ công, mở bán rồi thao tác quầy theo [hướng dẫn năm ca](../testing/MANUAL_DEMO_TESTS.md); người chạy/reviewer ghi record.

Danh sách, điều kiện đạt và phân công dùng chung tại [TEST_MATRIX](../testing/TEST_MATRIX.md). Không trộn giao dịch tay vào ca tự động. Unit/SQL/TLS/expiry và tab Hiệu năng là công cụ kiểm chứng bổ trợ, không thêm ca vào bộ 15 ca demo.

## Ngắt S3 và tự phục hồi

Chỉ dùng trong cụm demo do Dashboard tạo, khi cả ba Agent còn kết nối. **Log 3 Host** mở ba cột log của các tiến trình hiện tại, kèm PID và trạng thái do Agent xác nhận. Sau khi đổi PID, xem log cũ tại `cases/<ProfileId>/agent-s<N>/host-*.out.log` và `*.err.log` trong thư mục gói trên từng máy.

- **T10 trên Dashboard** (mã kỹ thuật T16). Chuẩn bị ca, xác nhận bootstrap rồi chạy bước giữ phản hồi FINAL. Khi bước 3 sẵn sàng, bấm **Ngắt S3 và tự phục hồi** trước khi yêu cầu hết thời gian chờ. Dashboard dùng lệnh HOLD của chính kịch bản. Sau khi xác nhận, Dashboard dừng S3, kiểm tra bằng chứng, chờ Bully đề cử S2, đối soát trước khi cấp quyền, tra lại cùng RequestId, cho S3 tham gia lại rồi chạy đối chiếu cuối ca. Vẫn có thể dùng nút chạy từng bước như trước.
- **Bán vé thủ công**. Mở bán trong ca riêng. Bấm **Ngắt Host** trên thẻ S3 hoặc **Ngắt S3 và chuyển quyền**. Chọn **Phục hồi thủ công** để giữ S3 dừng sau khi chuyển quyền. Chờ S2 là Primary và S1 là Backup rồi mua vé ở C1 hoặc C2. Bấm **Phục hồi** trên S3 khi muốn đồng bộ và đưa S3 về Backup. Xem [cách kiểm tra khi S3 dừng](DEMO_CONTROL_LOCAL.md#bán-vé-khi-s3-đang-dừng). Chọn **Tự động phục hồi** để S3 trở lại ngay sau khi chuyển quyền. Thời hạn giữ ghế vẫn tiếp tục. Ca bán vé thủ công không tự chấm T10.

Trong bán vé thủ công, mỗi thẻ có **Xem log**, **Ngắt Host** và **Phục hồi**. Ngắt riêng Host giữ Agent, Dashboard, quầy và SQL chạy. Xem [kịch bản mất một hoặc hai Backup](DEMO_CONTROL_LOCAL.md#ngắt-và-phục-hồi-host-trong-local-và-lan). Chỉ ngắt Primary khi đủ 3/3. Sau khi S2 đã lên Primary và S3 đã trở lại Backup, có thể thử thêm lượt S2 sang S3 với xác nhận mới. Không tự chuyển quyền khi mất mạng, tắt laptop hoặc tự tắt Host ngoài quy trình. Nếu không xác minh được ca, PID, biên nhận dừng, ứng viên hoặc đối soát thì dừng tại bước lỗi. Nếu có thể tiếp tục, dùng **Tiếp tục phục hồi** trên Dashboard đang chạy, giữ nguyên yêu cầu và checkpoint. Không cấp quyền lần nữa bằng tay hoặc sửa log để bỏ qua kiểm tra.
