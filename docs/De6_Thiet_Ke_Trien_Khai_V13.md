# Thiết kế V13: bán vé tàu phân tán 10 ghế

Ngày cập nhật: 07/12/2026. Đề 6, học phần Các hệ thống phân tán PTIT, cơ sở TP.HCM. Nhóm đối chiếu nội dung học với bài giảng của ThS. Lê Ngọc Bảo và bản đề HTPT 26-27 đã chọn.

**Trạng thái: thiết kế triển khai V13 và hồ sơ kiểm chứng bản sửa.** Bản sửa bổ sung giữ ghế 60 giây, tra mã vé theo quầy, sửa tranh chấp trạng thái phục hồi và timeout SQL. Trạng thái kiểm chứng sau sửa được chốt riêng ở mục 20.4 và 25; không dùng kết quả baseline để thay cho kết quả bản sửa. Không tự reset database LAN hoặc thay chứng chỉ đang dùng.

Baseline trước sửa là develop, commit 76df9c6c013f09f966eb1f85edec44b290950d15; bản sửa nằm trên codex/de6-v13-booking-fixes. Mục 20.3 giữ kết quả baseline, mục 20.4 và hồ sơ kiểm chứng ghi bản sửa. Các yêu cầu chứa từ “phải” là tiêu chí nghiệm thu; chỉ bằng chứng có phạm vi rõ mới được dùng để kết luận đã đạt.

**Kiến trúc giữ nguyên:** điều phối tập trung các cập nhật; Bully chọn ứng viên; primary-backup đồng bộ với transaction Apply cục bộ. Chỉ trả FINAL khi primary cùng ít nhất một backup đã lưu bền vững cùng event/result. Promotion cần fencing writer cũ, đối chiếu hai survivor và manifest hợp lệ. Không tự cấp quyền ghi chỉ vì timeout.

**Nghiệp vụ thực tế rút gọn:** một chuyến trọn hành trình, 10 ghế, ba quầy A/B/C. Giữ ghế có thời hạn; xác nhận mua mô phỏng tại quầy; lưu vé và tra lại được sau restart. Không tích hợp chuyển tiền, hoàn tiền, giỏ vé nhóm, nhiều chuyến hoặc soát vé. Đây là lựa chọn phạm vi môn học, không phải khẳng định các nghiệp vụ đó không cần trong sản phẩm thương mại.

## 1 Yêu cầu và phạm vi

Đề 26-27 yêu cầu mô phỏng bán vé tàu cao tốc 10 ghế và có bản sao/cụm dữ liệu. Mục tiêu là chứng minh tương tranh, giao tác, truyền thông tin cậy, nhất quán, nhân bản và phục hồi trong mô hình lỗi được công bố.

| Nội dung | Quyết định V13 |
| --- | --- |
| Tài nguyên | TripId=1; SeatNo=1..10; một chuyến trọn hành trình, không bán riêng từng chặng |
| Người thao tác | C1/A, C2/B, C3/C là quầy; OwnerId không đại diện một hành khách |
| Lệnh quầy | HOLD, CONFIRM, CANCEL; mỗi lệnh cho một ghế |
| Thời hạn giữ | Cố định 60 giây trong phiên bản demo cho lượt giữ mới; primary lưu hạn, retry/restart không gia hạn |
| Hết hạn | EXPIRE nội bộ qua cùng coordinator, Apply và replication; client không có quyền tạo |
| Thanh toán | CONFIRM mô phỏng kết thúc mua tại quầy; không chuyển/trừ tiền thật |
| Vé | TicketId được lưu bền vững, hiện sau FINAL và tra lại theo đúng quầy |
| Hủy | CANCEL chỉ hủy giữ chưa mua; vé SOLD không được hoàn/hủy trong phạm vi này |
| Cụm | Ba server cố định, mỗi máy một SQL cục bộ; quầy có thể đặt trên máy riêng |
| Công cụ kiểm thử | Dashboard/Agent/Worker hỗ trợ quan sát và kiểm chứng, không thay thuật toán hoặc điều kiện FINAL |
| Chưa làm | Nhiều chuyến/suất, bán theo chặng, đơn nhiều ghế nguyên tử, giá/khuyến mại, giấy tờ hành khách, gateway tiền thật, refund, QR/check-in |

Nhiều lần mua một ghế bằng nhiều RequestId không phải đơn nhóm nguyên tử. Tổng vé SOLD tối đa 10 chỉ áp dụng chuyến cố định này, không phải quy luật tổng quát cho cả mạng đường sắt. Hết 60 giây không reset database, xóa vé hoặc tạo chuyến mới.

V13 tiếp tục dùng C# .NET 10, WinForms, SQL Server và TCP/TLS. Đợt baseline chạy trên SQL Server Express hiện có; không suy ra đã kiểm riêng mọi phiên bản SQL được hỗ trợ. Không bổ sung Redis/Kafka, microservice hoặc thuật toán đồng thuận mới chỉ để tăng số công nghệ.

## 2 Căn cứ bài giảng và kết quả cần chứng minh

| Nội dung học | Vị trí trong slide thầy | Minh chứng của đồ án |
| --- | --- | --- |
| HTPT và kiến trúc khách/chủ | ND1 slide 3, 23-24 | Các máy độc lập trao đổi mạng nhưng cung cấp một dịch vụ bán vé |
| Tiến trình, luồng, dispatcher/worker | ND10 slide 2, 7-8 | I/O và heartbeat độc lập với worker vùng găng |
| Truyền thông và định danh | ND2 slide 11-12, 16-17, 23-25 | RequestId không đổi khi retry; NodeId khác địa chỉ IP/cổng |
| Giờ vật lý và TTL | ND3 slide 2, 7-8; đối chiếu slide 12-15 | UTC/NTP và hạn 60 giây; không dùng Lamport để đo thời gian |
| Loại trừ tập trung | ND7 slide 2-3 | Coordinator cấp lượt duy nhất cho worker xử lý yêu cầu từ xa |
| Bầu chọn Bully | ND7 slide 9-10 | Trace ELECTION, ANSWER, COORDINATOR và các nhánh timeout |
| Giao tác và tương tranh | ND11 slide 2-4, 6-8 | Log, ghế, reservation, vé và kết quả cùng transaction |
| Primary-backup và nhất quán | ND14 slide 5-7, 13, 15 | Một thứ tự cập nhật, đủ bản sao trước FINAL, không đọc backup |
| Chịu lỗi và phục hồi | ND12 slide 2-3, 6, 8-9, 11-14 | Crash ở các mốc, replay, phát hiện thiếu dữ liệu và cách ly writer |
| Xác thực và quyền | ND13 slide 4-5, 8 | Chủ reservation từ phiên; peer chỉ từ thành viên xác thực |

Ma trận trên đối chiếu nội dung bài giảng và minh chứng trong đồ án. Mã CLO và tỷ trọng đánh giá cần lấy từ đề cương đúng lớp thầy Bảo. Trong khi chờ tài liệu đó, nhóm dùng đề cương INT1405 công khai để tham chiếu phạm vi, đồng thời ghi đúng mục bài giảng của thầy cho từng minh chứng.

Phạm vi hoàn thiện tập trung vào mô phỏng bán vé 10 ghế, một coordinator, Bully chọn ứng viên, nhân bản primary-backup, giao tác cục bộ và phục hồi. TLS, RequestId, log và hash hỗ trợ truyền thông tin cậy, xác thực và kiểm chứng dữ liệu. Mỗi thay đổi triển khai cần giải thích được bằng các nội dung học trong bảng và một tình huống cụ thể của bài bán vé.

Giữ ghế có hạn là quy tắc nghiệp vụ minh họa giao tác và tương tranh (ND11), worker (ND10), cùng nhân bản/phục hồi quyết định (ND12/ND14). Tra lại vé thể hiện đọc có thẩm quyền, định danh và độ bền kết quả. Bộ giám sát chỉ hỗ trợ minh chứng; không được tính như thuật toán thứ tư hay thay rubric chính thức.

## 3 Lựa chọn và giả thiết kiến trúc

Ba hướng được cân nhắc: giữ giao thức hai dấu PREPARED/COMMITTED của V11; primary-backup đồng bộ có log và phục hồi có kiểm soát; hoặc tự chuyển quyền bằng một cơ chế đồng thuận đầy đủ. Người soạn chọn hướng thứ hai để giảm số pha phải tự chứng minh và bám primary-based trong ND14. Hướng thứ ba làm tăng đáng kể phạm vi. Giữ hai dấu ở hướng thứ nhất không tự tạo tính đúng nếu thiếu quy tắc phục hồi.

Các giả thiết bắt buộc:

1. Thành viên cố định S1=1, S2=2, S3=3, không thêm/bớt thành viên khi chạy.
2. Một đợt lỗi bắt đầu từ ba bản sao cùng lịch sử và đã đồng bộ. Mức cam kết là tối đa một node không sẵn sàng trong đợt đó. Node mới bật nhưng chưa đồng bộ vẫn tính là không sẵn sàng. Cam kết chịu lỗi được khôi phục sau khi đủ ba node đã đồng bộ lại.
3. Có thể mất kết nối, trễ, lặp bản tin và mất phản hồi. Timeout chỉ tạo nghi ngờ. Không có tự promote trong phân vùng.
4. Không xét Byzantine, người quản trị độc hại, sửa DB trực tiếp, phần cứng báo ghi bền vững sai hoặc mất đồng thời hai bản dữ liệu cần thiết.
5. SQL commit dùng fully durable transaction. Không bật delayed durability. Không có tác động ngoài hệ thống như trừ tiền hoặc in vé vật lý trong Apply.
6. Chỉ một người vận hành tin cậy có quyền quản trị chuyển quyền. Primary cũ phải bị dừng/cách ly vật lý trước khi mở primary mới. Mọi lần boot đều đóng quyền phục vụ.
7. Nếu giả thiết không kiểm chứng được, dừng phục vụ nghiệp vụ và giữ chứng cứ. An toàn khi dừng không được báo là dịch vụ vẫn bán bình thường.

Không cam kết chịu lỗi thứ hai khi node thứ nhất chưa được phục hồi đồng bộ; không quảng cáo chịu N-1 lỗi, zero downtime hoặc tự failover an toàn trong mọi phân vùng.

Với TTL, các server phải được kiểm tra đồng bộ giờ hệ điều hành. Mốc quyết định UTC được ghi vào event; follower/replay không dùng giờ của mình để quyết định lại. Sai lệch giờ có thể làm hạn giữ sớm/muộn so với thời gian người dùng; điều kiện an toàn bán một ghế vẫn dựa vào thứ tự transaction và authority. Không cam kết giải phóng đúng giây khi cụm đang đóng quyền hoặc mất đủ bản sao.

## 4 Triển khai vật lý và topology

| Máy | Tiến trình | Lưu trữ |
| --- | --- | --- |
| M1 | Server.Host S1 và Client.WinForms C1 | de6_S1 chỉ S1 ghi, pending riêng của quầy A |
| M2 | Server.Host S2 và Client.WinForms C2 | de6_S2 chỉ S2 ghi, pending riêng của quầy B |
| M3 | Server.Host S3 và Client.WinForms C3 | De6_Lan_S3 chỉ S3 ghi, pending riêng của quầy C |

Các server có kết nối peer trực tiếp từng cặp S1-S2, S1-S3, S2-S3. Client SDK chứa danh sách ba endpoint và chọn primary hiện hành. Quầy cùng máy với backup vẫn gửi nghiệp vụ qua LAN tới primary. Khi một máy tắt, cả server, SQL và quầy trên máy đó cùng mất. Hai quầy còn lại có thể tiếp tục sau khi cụm đáp ứng điều kiện phục vụ.

Port client 9001 và peer 9100 trên từng IP. Cùng số port trên các máy khác nhau hợp lệ. SQL chỉ nhận kết nối cục bộ của Server.Host; client không có connection string SQL. Không đặt cả ba SQL trên cùng một máy rồi gọi đó là demo chịu lỗi ba máy.

Server phân tầng Contracts, Transport, Domain, Persistence, Replication, Election, ClusterControl và Host. Mọi thay đổi nghiệp vụ đi qua coordinator. Peer ACK và heartbeat được tiếp nhận bởi I/O riêng, không xếp sau worker đang chờ chính ACK đó.

Máy thứ tư có thể chỉ chạy quầy C2/B thay cho quầy trên máy S2. Khi đó S2 vẫn chỉ lưu database S2; máy client không cài SQL, không giữ PFX peer/admin và không trở thành node S4. Danh sách client chứa cùng ba endpoint/dataset và server pins. Địa chỉ IP riêng của client không phải trùng với IP server; IP server phải khớp cấu hình, SAN chứng chỉ và pin được phân phối.

Máy S3 có thể giữ bộ điều phối kiểm thử, độc lập vòng đời tiến trình Server.Host S3. Dừng Host S3 để thử lỗi không được làm mất bộ thu bằng chứng. Vai trò điều phối test không tự cấp quyền Primary nghiệp vụ; primary thực có thể thay đổi sau phục hồi.

## 5 Thuật ngữ và trạng thái chính xác

| Thuật ngữ | Nghĩa bắt buộc |
| --- | --- |
| LocalApplied | Một SQL transaction đã lưu event, kết quả và projection trên một node |
| StableIndex | Mốc primary đã kiểm chứng cùng tiền tố được lưu bền vững tại primary và ít nhất một backup |
| FINAL | Phản hồi nghiệp vụ có thẩm quyền cho một RequestId, chỉ khi event của nó không vượt StableIndex |
| UNKNOWN | Client chưa xác định được kết quả; không có nghĩa lệnh thất bại hoặc chưa xảy ra |
| LastAppliedIndex | Mốc projection/log cục bộ, lưu bền vững; có thể vượt StableIndex tối đa một entry trên primary |
| Epoch | Số phiên quyền ghi do quy trình quản trị cấp; không phải đồng hồ Lamport, không tự fence node khác |
| EventId | GUID duy nhất của sự kiện; khác RequestId và LogIndex |
| LogIndex | Vị trí trong lịch sử hiện hành, liên tục từ 1; không phải định danh sự kiện xuyên nhánh |

StableIndex và ServingEnabled là trạng thái vận hành trong RAM, khởi động lại không được tin giá trị cũ để tự mở bán. NodeState lưu LastAppliedIndex, HeadHash và quyền đã chấp nhận; trạng thái boot vẫn RECOVERING.

ServingRole triển khai gồm RECOVERING, BACKUP_READY, PRIMARY_READY, MAINTENANCE, BLOCKED_UNCERTAIN, STORAGE_FAULT và trạng thái hiển thị BACKUP_UNAVAILABLE. Ứng viên/vòng Bully là metadata riêng; FENCED là điều kiện vận hành có chứng cứ cách ly writer, không phải một giá trị ServingRole tự suy từ timeout. PRIMARY_READY chỉ là quyền có thể phục vụ; mỗi thao tác vẫn phải kiểm tra gate. BACKUP_READY có nghĩa đã xác minh cùng lịch sử tại mốc đồng bộ, không có quyền trả dữ liệu nghiệp vụ cho client.

| Thuật ngữ bổ sung | Nghĩa |
| --- | --- |
| ExpiresAtUtc | Hạn bền vững do primary tạo cho một reservation mới; không tính lại khi retry/restart |
| DecisionUtc | Thời điểm UTC sau khi lấy khóa/đọc state trong transaction, dùng duy nhất cho quyết định và ghi vào event mới |
| EXPIRED | Trạng thái lịch sử của lượt giữ; ghế chỉ về AVAILABLE sau Apply/nhân bản được công bố |
| ServingGeneration | Dấu lượt phục vụ trong RAM, tách với Epoch; vô hiệu hóa completion cũ sau freeze/activation |
| Mốc code baseline | Phiên bản được kiểm trước khi thiết kế; không phải bản đã cài đặt toàn bộ V13 |

## 6 Bất biến và ngữ nghĩa dịch vụ

| ID | Bất biến |
| --- | --- |
| I01 | TripId=1, đúng 10 ghế và SeatNo trong 1..10 |
| I02 | Mỗi ghế tối đa một reservation HELD và tối đa một ticket |
| I03 | SOLD có đúng ticket và reservation CONFIRMED khớp ghế/chủ |
| I04 | AVAILABLE không có current reservation/owner; HELD có đúng reservation HELD |
| I05 | Một RequestId trong cùng DatasetId chỉ có một CommandHash và một ResultPayload trong lịch sử hiện hành |
| I06 | Event, projection, RequestResults và LastAppliedIndex cùng commit cục bộ; không tồn tại nửa Apply |
| I07 | FINAL chỉ sau primary và ít nhất một backup lưu cùng event/hash và cùng kết quả bền vững |
| I08 | Một primary xử lý tối đa một mutation chưa Stable; không thực hiện mutation kế trên trạng thái chưa Stable |
| I09 | Mỗi backup chỉ nhận entry kế tiếp đúng prefix, hoặc ACK lại entry giống hệt đã có |
| I10 | Chỉ một writer được mở sau quy trình chuyển quyền; thiếu fencing hoặc đối soát thì không mở |
| I11 | Không trả đọc có thẩm quyền từ trạng thái LocalApplied chưa Stable |
| I12 | Nút cũ không tự giành quyền, không đưa nhánh bị loại vào lịch sử mới |

Mọi mutation và đọc nghiệp vụ có thẩm quyền được coordinator tuần tự hóa. GET_SEATS, GET_RESULT và GET_MY_RESERVATIONS trả dữ liệu tại một tiền tố Stable và AppliedIndex tương ứng. Mỗi lời gọi lấy dữ liệu/mốc nhất quán trong transaction riêng; hai lời gọi liên tiếp có thể khác K và SDK phải tải lại nếu ghép màn hình. Trong lúc mutation chưa Stable, đọc nghiệp vụ được đợi tối đa thời gian yêu cầu rồi trả CLUSTER_NOT_READY; không đọc projection đang chờ nhân bản. GET_CLUSTER_STATUS chỉ là thông tin quản trị, có nhãn LocalApplied/Stable khác nhau.

Mục tiêu quan sát là một lịch sử tuần tự ở primary; sau phản hồi FINAL, đọc có thẩm quyền sau đó phải thấy kết quả đó hoặc trạng thái phát triển hợp lệ của nó. Nếu báo cáo dùng thuật ngữ tuyến tính hóa, phải gắn nó với gate đọc, thứ tự coordinator và quy tắc phục hồi, không suy từ UNIQUE hoặc hash bằng nhau. Chỉ nghiệm thu mô hình nhất quán sau khi kiểm thử cả đọc và chuyển quyền.

| ID | Bất biến bổ sung |
| --- | --- |
| I13 | Lượt giữ mới có hạn đúng chính sách, không được kéo dài bởi retry, reconnect hoặc đổi Primary |
| I14 | Chuyển HELD thành SOLD chỉ hợp lệ khi DecisionUtc < ExpiresAtUtc; bằng hạn là quá hạn |
| I15 | CANCEL/EXPIRE tác động đúng reservation đang giữ ghế; không giải phóng lượt giữ mới hoặc ghế SOLD |
| I16 | GET_RESULT là kết quả lịch sử bất biến; trạng thái hiện tại có thể đã phát triển từ HELD sang EXPIRED/AVAILABLE |
| I17 | Mọi quyết định v2 được kiểm tra lại từ mốc thời gian và dữ liệu đã ghi, không từ đồng hồ replay |
| I18 | Công việc hết lượt phục vụ không thay đổi Maintenance, recovery context hay quyền mới |
| I19 | Tra vé chỉ trả vé thuộc owner phiên và cùng một snapshot Stable |
| I20 | Bằng chứng kiểm thử ghi topology và build thực; local/loopback không được ghi thành ba laptop LAN |

## 7 Nghiệp vụ, thời hạn giữ ghế và kết quả cố định

V13 hiện thực thời hạn giữ 60 giây, expiry nội bộ và tra mã vé. Bằng chứng sau sửa được ghi riêng ở mục 20.4; kết quả baseline chỉ phản ánh mốc trước sửa. Nghiệm thu mạng ba máy vật lý vẫn là một bước riêng.

Phạm vi nghiệp vụ giữ một chuyến TripId=1, SeatNo=1..10, ba quầy A/B/C; mỗi lệnh tác động một ghế. OwnerId lấy từ phiên đăng nhập và đại diện quầy, không đại diện hành khách. Không thêm nhiều chuyến, đơn nhiều ghế, thông tin cá nhân, giao dịch tiền thật hay hoàn vé đã SOLD. Mỗi ghế tối đa một reservation HELD và một ticket; toàn chuyến tối đa 10 ticket.

### 7.1 Thanh toán mô phỏng tại quầy

Nút “Xác nhận mua (mô phỏng)” biểu thị người vận hành đã chốt mua tại quầy rồi gửi CONFIRM. Nếu chưa chốt mua thì không bấm xác nhận; có thể hủy giữ hoặc để hết hạn. Không có hộp thoại gateway hay trạng thái thu tiền thật. Reservation vẫn HELD cho tới CANCEL hoặc EXPIRE. Không lưu trạng thái PAYMENT_SUCCESS độc lập, không tạo bảng payment và không coi lần bấm nút là bằng chứng đã bán. CONFIRM chưa FINAL phải được tra bằng cùng RequestId; không thử lại bằng ID mới để “thu tiền lại”. Chỉ OK_SOLD hoặc ALREADY_CONFIRMED đã FINAL cùng ticket mới cho phép hiển thị vé đã bán. CONFIRM bị từ chối do hết hạn không có vé và không phát sinh khoản tiền cần hoàn trong mô hình này.

### 7.2 State machine và thứ tự kiểm tra

Trạng thái ghế vẫn là AVAILABLE, HELD, SOLD. Reservation có HELD, CONFIRMED, CANCELLED và EXPIRED. Reservation CANCELLED/EXPIRED là lịch sử cuối cùng; giữ lại hàng, không xóa để làm trống ghế. SOLD là trạng thái kết thúc trong phạm vi này.

CONFIRM/CANCEL kiểm tra theo thứ tự: reservation tồn tại; đúng OwnerId từ phiên; TripId/SeatNo khớp lệnh; trạng thái cuối của reservation; sau đó mới xét tiền điều kiện chuyển HELD. Sai chủ hoặc sai ghế không được tiết lộ thêm ID/timestamp của chủ khác. Reservation HELD cần khớp CurrentReservationId/CurrentOwnerId của ghế; vi phạm quan hệ này là lỗi invariant phải đóng gate, không sửa thành lỗi hết hạn để tiếp tục.

| Trạng thái/điều kiện | Lệnh | Quyết định và kết quả |
| --- | --- | --- |
| Ghế AVAILABLE | HOLD mới | Tạo ReservationId và ExpiryRequestId; HELD; CreatedUtc=DecisionUtc; ExpiresAtUtc=CreatedUtc+60 giây; OK_HELD |
| Ghế HELD, kể cả đồng hồ đã qua hạn nhưng EXPIRE chưa Stable | HOLD mới | SEAT_BUSY; không gia hạn hoặc tự đổi reservation |
| Ghế SOLD | HOLD mới | ALREADY_SOLD; không bán lại |
| Reservation HELD đúng chủ/ghế; ExpiresAtUtc null hoặc DecisionUtc < ExpiresAtUtc | CONFIRM | CONFIRMED, SOLD, tạo đúng một TicketId; OK_SOLD |
| Reservation HELD đúng chủ/ghế; DecisionUtc >= ExpiresAtUtc | CONFIRM | RESERVATION_EXPIRED; NO_CHANGE, không tạo vé; worker EXPIRE giải phóng ghế bằng event riêng |
| Reservation CONFIRMED đúng chủ/ghế | CONFIRM mới | ALREADY_CONFIRMED với TicketId cũ, không xét lại hạn đã qua |
| Reservation CANCELLED đúng chủ/ghế | CONFIRM | RESERVATION_CANCELLED |
| Reservation EXPIRED đúng chủ/ghế | CONFIRM hoặc CANCEL | RESERVATION_EXPIRED; không tác động lượt giữ mới |
| Reservation HELD đúng chủ/ghế, kể cả đã quá hạn nhưng chưa EXPIRED | CANCEL | CANCELLED, ghế AVAILABLE; OK_CANCELLED; không tạo vé |
| Reservation CANCELLED đúng chủ/ghế | CANCEL mới | ALREADY_CANCELLED |
| Reservation CONFIRMED đúng chủ/ghế | CANCEL | TICKET_NOT_CANCELLABLE |
| Reservation không tồn tại hoặc sai chủ | CONFIRM/CANCEL | RESERVATION_NOT_FOUND hoặc NOT_OWNER |
| Reservation đúng chủ nhưng TripId/SeatNo khác lệnh | CONFIRM/CANCEL | RESERVATION_SEAT_MISMATCH |
| Cùng DatasetId/RequestId/OwnerId/CommandHash | Retry | Nguyên ResultPayload cũ nếu Stable; không quyết định lại theo thời gian hiện tại |
| Cùng RequestId nhưng khác chủ/nội dung | Bất kỳ | REQUEST_CONFLICT; không ghi đè kết quả gốc |

CONFIRM tới đúng thời điểm bằng ExpiresAtUtc đã hết hạn. DecisionUtc lấy đúng một lần trên primary sau khi đã khóa và đọc state trong transaction; không lấy giờ client, giờ vào hàng đợi hoặc giờ trước khi đợi khóa. Ranh giới hợp lệ dựa vào DecisionUtc đã ghi trong event, không dựa vào thời điểm SQL COMMIT, nhận ACK hay UI nhận phản hồi. Vì vậy một CONFIRM được quyết định trước hạn có thể hoàn tất FINAL sau hạn.

### 7.3 EXPIRE nội bộ và tương tranh

Mỗi HOLD mới có một ExpiryRequestId do primary sinh và lưu cùng reservation/event. Chỉ worker bên trong Host của primary được gửi InternalExpiryCommand qua đường admission riêng; không cho client, tài khoản quầy, peer tùy ý hoặc admin JSON giả Origin gọi EXPIRE. Worker dùng RequestId=ExpiryRequestId đã lưu, giữ nguyên owner/ghế/reservation/hạn mong đợi. Không sinh GUID khác qua từng tick, reconnect hoặc failover.

Worker thức mỗi 1 giây và khi primary vừa kích hoạt hợp lệ; đọc ứng viên HELD quá hạn từ snapshot Stable qua mutex của coordinator, rồi nộp qua cùng hàng đợi coordinator. Quét đọc và admission ghi không tranh storage lease ngoài luồng tuần tự hóa. Worker gửi tuần tự từng ứng viên; đầy queue hoặc hết thời gian chờ thì quét lại bằng cùng identity. Một lượt retry có thể gặp yêu cầu cũ đang chờ; dedup/queue không cho tạo thêm tác động. Không cần Redis, cron SQL hoặc một coordinator thứ hai.

Sau kiểm tra dedup và authority, transaction EXPIRE đọc lại trạng thái. Chỉ khi reservation vẫn HELD, đúng ghế/chủ/hạn/ExpiryRequestId, ghế vẫn trỏ chính reservation đó và DecisionUtc >= ExpiresAtUtc mới tạo HOLD_EXPIRED: reservation EXPIRED, ghế AVAILABLE, hai current field null, không tạo ticket; kết quả nội bộ được lưu là OK_EXPIRED kèm ReservationId. Trường hợp chưa tới hạn trả nội bộ NOT_DUE; trường hợp đã CONFIRMED/CANCELLED/EXPIRED hoặc ghế không còn giữ reservation đó trả nội bộ OBSOLETE nếu các invariant của state hiện tại vẫn đúng. Hai trường hợp này không tạo event/result, không tăng LogIndex và không tiêu thụ ExpiryRequestId. Sai dữ liệu nhận dạng/hạn so với reservation bền vững phải bị từ chối, không được âm thầm sửa command. Nếu RequestId đã có event thì trả đúng event/result đã lưu trước khi xét thời gian hiện tại.

Đặc biệt, NOT_DUE không được ghi thành một kết quả NO_CHANGE bất biến với ExpiryRequestId: đồng hồ có thể lùi sau lượt quét và ID đó còn phải được dùng khi thực sự tới hạn. OBSOLETE chỉ bỏ ứng viên hiện tại, không mở lại reservation. Đây là kết quả điều phối nội bộ, khác các lỗi nghiệp vụ của lệnh quầy đã được chấp nhận.

CONFIRM, CANCEL và EXPIRE cùng một thứ tự coordinator. CONFIRM hợp lệ thắng thì ghế SOLD và expiry cũ không được giải phóng; CANCEL thắng thì giữ lịch sử CANCELLED; EXPIRE thắng thì CONFIRM/CANCEL của reservation cũ trả RESERVATION_EXPIRED. Sau đó HOLD mới tạo reservation mới; event expiry cũ không thể đụng giữ mới dù cùng SeatNo.

### 7.4 Quyền phục vụ, thời gian và lỗi

EXPIRE là mutation có đầy đủ SQL Apply, nhân bản cùng event, ACK bền vững và công bố Stable như lệnh quầy. Không dùng timer client, DELETE/UPDATE SQL trực tiếp hoặc đồng hồ follower để giải phóng ghế. Khi LocalApplied chưa Stable hoặc mất ACK, worker không quyết định lệnh kế tiếp. Khi gate đóng, freeze, RECOVERING, thiếu backup hoặc authority đổi, worker không được ghi bằng quyền cũ. Expiry đang LocalApplied chưa Stable giữ nguyên identity/event và theo quy tắc UNKNOWN/phục hồi; không tạo event thay thế.

Sau restart/chuyển quyền, primary chỉ quét hạn từ dữ liệu của lịch sử đã đối soát sau activation. Không chạy expiry trong khi replay; follower/rebuild chỉ kiểm tra DecisionUtc đã ghi và áp after-image. Nếu một expiry chưa FINAL thuộc nhánh bị loại trong phục hồi, lịch sử được giữ có thể vẫn HELD; lần quét sau dùng ExpiryRequestId của reservation trong lịch sử đó. Không bỏ kết quả từng FINAL.

Các máy dùng UTC, đồng bộ giờ trước demo và ghi nhận tình trạng đồng hồ. Thời hạn 60 giây được tính từ UTC primary khi HOLD, kiểm tra theo UTC primary đang có thẩm quyền khi quyết định. Không tuyên bố bảo đảm chính xác từng giây dưới sai lệch/điều chỉnh đồng hồ hoặc khi cụm ngừng phục vụ. TimeProvider/clock là dependency để kiểm thử biên; heartbeat/backoff vẫn dùng đồng hồ đơn điệu. Quét mỗi 1 giây là lịch mong đợi khi cụm phục vụ bình thường, không phải cam kết giải phóng tức thì khi hệ thống thiếu authority/backup.

### 7.5 Kết quả bất biến và dữ liệu cũ

BusinessResult v1 giữ đúng thứ tự code, tripId, seatNo, reservationId, ticketId; field không dùng luôn null. OK_HELD trả reservation; OK_SOLD/ALREADY_CONFIRMED trả cùng ticket tương ứng; OK_CANCELLED/ALREADY_CANCELLED trả reservation yêu cầu. Kết quả nội bộ OK_EXPIRED trả reservation đã hết hạn, ticketId null. RESERVATION_NOT_FOUND, NOT_OWNER, RESERVATION_SEAT_MISMATCH, RESERVATION_CANCELLED, RESERVATION_EXPIRED và TICKET_NOT_CANCELLABLE đều có hai ID null. Domain, validator, fixture và UI dùng chung quy tắc.

Lỗi nghiệp vụ của lệnh quầy hợp lệ, kể cả CONFIRM quá hạn, vẫn ghi event NO_CHANGE và nhân bản kết quả. Lỗi khung, phiên, dataset hoặc đầu vào bị từ chối trước event. GET_RESULT của HOLD từng OK_HELD vẫn trả nguyên OK_HELD sau CANCEL/EXPIRE/CONFIRM; không sửa thành “hết hạn” và không gia hạn. Trạng thái hiện tại lấy từ snapshot, không suy từ kết quả lịch sử.

Reservation thuộc lịch sử event v1 có ExpiresAtUtc và ExpiryRequestId null. Những giữ cũ này không tự hết hạn; quầy đúng chủ tiếp tục CONFIRM/CANCEL theo quy tắc cũ. Không gán lại hạn từ giờ migration và không reset DB để giải phóng. HOLD mới sau nâng cấp bắt buộc có hạn 60 giây và ExpiryRequestId.

## 8 Định danh, phiên bản và hash dùng chung

Contracts là nơi duy nhất định nghĩa định danh, DTO, enum, canonical encoding, version dispatch và fixture. SchemaVersion=3 và event ProtocolVersion=2 là đích nâng cấp; BusinessResult v1, public CommandHash v1 và wire envelope ProtocolVersion=1 được giữ để không đổi nghĩa retry. Version envelope, event, schema, digest và manifest là các chiều khác nhau; không suy một version từ một số khác.

### 8.1 Identity và canonical command

DatasetId, RequestId, ReservationId, TicketId, EventId và ExpiryRequestId là GUID. DatasetId không đổi khi restart, failover hoặc nâng cấp; chỉ đổi khi chủ động tạo dataset khác có kiểm soát. Epoch là Int64 dương; mỗi epoch chỉ một writer được công nhận. ExpiryRequestId được sinh một lần trong HOLD và lưu nguyên qua replica/replay.

Public CommandHash tiếp tục là SHA-256 của UTF-8 chuỗi theo đúng thứ tự:

```text
v1|DatasetIdN|OwnerId|Action|1|SeatNoDecimal|ReservationIdN-or--
```

GUID dùng lowercase N; Action chỉ HOLD/CONFIRM/CANCEL; SeatNo dùng chữ số thập phân invariant culture. OwnerId dài 1..32 ký tự ASCII chữ/số/gạch dưới/gạch nối; kiểm tra toàn bộ chuỗi, không chấp nhận newline hoặc ký tự phân cách. Với HOLD, field cuối là đúng một dấu “-”; với CONFIRM/CANCEL, là GUID N của reservation. RequestId, epoch, IP, connection, DecisionUtc và hạn do server tạo không nằm trong public CommandHash. Retry không được thay hash vì đã hết hạn hoặc đổi primary.

CommandHash nội bộ có đúng 64 ký tự hex lowercase. Host tính từ public command đã xác thực; Domain/SQL từ chối hash viết hoa hoặc sai trước event/Apply. Không chấp nhận ở Domain rồi để lỗi SQL đóng gate. Điều này khác certificate pin, vốn có quy tắc chuẩn hóa riêng. Không chuẩn hóa bằng cách sửa bytes pending hoặc event đã lưu; dữ liệu lịch sử đi qua bộ giải mã đúng phiên bản và giữ nguyên bytes.

### 8.2 Identity của expiry nội bộ

InternalExpiryCommand có DatasetId, RequestId, OwnerId, TripId, SeatNo, ReservationId và ExpectedExpiresAtUtc; RequestId bắt buộc bằng ExpiryRequestId bền vững của reservation. OwnerId vẫn là chủ reservation; Origin=SYSTEM biểu thị nguồn nội bộ, không thay owner bằng một tài khoản quầy/system để vượt kiểm tra quyền.

CommandHash nội bộ dùng namespace riêng và timestamp canonical:

```text
v2|DatasetIdN|SYSTEM|OwnerId|EXPIRE|1|SeatNoDecimal|ReservationIdN|ExpectedExpiresAtUtc
```

ExpectedExpiresAtUtc dùng yyyy-MM-ddTHH:mm:ss.fffffffZ. Đây là UTF-8 SHA-256 lowercase. Không đưa RequestId/Epoch vào hash. Public codec tiếp tục whitelist ba action cũ; event decoder v2 hiểu EXPIRE nhưng quyền ghi mới chỉ đến từ InternalExpiryCommand của worker được Host tạo trong process. Các field SYSTEM/EXPIRE từ JSON client bị từ chối trước event. Không thêm một đường network có thể giả quyền expiry.

### 8.3 Event v2 và tính xác định

Event v2 giữ các field của event v1 và thêm Origin (CLIENT hoặc SYSTEM) và DecisionUtc. Thứ tự canonical ở cấp ngoài chốt là protocolVersion, datasetId, logIndex, epoch, writerId, eventId, previousHash, requestId, ownerId, commandHash, origin, decisionUtc, commandData, beforeSeatVersion, decision, result. CommandData v2 có thứ tự action, tripId, seatNo, reservationId, expectedExpiresAtUtc; field cuối bị bỏ khi null cho CLIENT và bắt buộc có giá trị cho SYSTEM/EXPIRE. Public command/pending v1 không bị bổ sung field này.

DecisionKind v2 gồm HELD_CREATED, SOLD_CONFIRMED, HOLD_CANCELLED, HOLD_EXPIRED và NO_CHANGE. Decision có thứ tự kind, seatAfter, reservationAfter, ticketCreated. ReservationAfter v2 có thứ tự reservationId, tripId, seatNo, ownerId, status, createdUtc, expiresAtUtc, expiryRequestId, updatedIndex; hai field mới bị bỏ khi null để giữ nguyên bytes lịch sử v1. SeatAfter/TicketCreated và BusinessResult giữ quy tắc/field của phiên bản trước. Với HELD_CREATED mới, CreatedUtc=DecisionUtc, ExpiresAtUtc=DecisionUtc+60 giây, ExpiryRequestId khác rỗng; khi CONFIRM/CANCEL/EXPIRE phải giữ nguyên ba field đã tạo. Ticket.SoldUtc=DecisionUtc khi SOLD_CONFIRMED. Các thời gian đều UTC datetime2(7), biểu diễn ISO 8601 bảy chữ số phần giây.

NO_CHANGE không có patch, vẫn có BeforeSeatVersion và kết quả cố định. CONFIRM quá hạn được kiểm chứng bằng DecisionUtc đã ghi. Follower kiểm tra before-version, định danh, owner/status, hạn và quan hệ after-image, không chạy lại quyết định bằng giờ của nó, không sinh GUID/timestamp và không chọn kết quả khác. EXPIRE phải có Origin=SYSTEM; các action quầy phải có Origin=CLIENT. Decoder từ chối tổ hợp/version/field không hợp lệ.

### 8.4 Bảo toàn lịch sử byte-for-byte

Giữ nguyên bộ đọc/ghi canonical event v1, public command v1, result v1, thuật toán EventHash và seed của dataset. EventHash tiếp tục SHA-256(PreviousHash 32 byte nối PayloadBytes). Chuỗi ASCII seed đã khóa của giao thức là PTIT-DE6-V12-SEED|DatasetIdN; tên version trong hằng này là dữ liệu hash lịch sử, không đổi khi đổi tên thiết kế hoặc schema. Không băm lại seed theo tên tài liệu mới.

OperationLog có thể có tiền tố event v1 và đuôi event v2. Decoder dispatch theo protocolVersion trong payload, xác minh envelope/hash/result bằng canonical đúng version. PayloadBytes, EventHash, EventId, epoch, writer, RequestId và ResultPayload cũ được giữ nguyên khi truyền/replay/archive; không chuyển event v1 thành JSON v2. Event v1 giải mã sang projection hiện hành với expiry null, nhưng không ghi lại event đó. Một khi bắt đầu đuôi v2, writer mới không phát event v1; fixture phải chặn hạ version trong lịch sử mới. Wire vẫn giới hạn frame 1 MiB và không serialize tùy ý để so hash.

### 8.5 Projection digest và recovery manifest

Material digest giữ version=1 khi tất cả reservation đều thiếu metadata expiry; bytes/hash của những tiền tố legacy được giữ chính xác. Khi có một reservation có expiry, material dùng version=2 và bao gồm metadata expiry. Metadata được giữ qua CONFIRM/CANCEL/EXPIRE nên không hạ về v1 chỉ vì không còn HELD. Dữ liệu sắp theo khóa canonical chung; result giữ nguyên payload bytes dưới base64. Null expiry bị bỏ khi serialize legacy material. Cùng prefix, schema và binary phải dựng cùng material/version/hash; không gán version chỉ theo tên schema.

RecoveryManifest giữ nguyên định dạng canonical hiện hành (format v1); SchemaVersion đã nằm trong material được hash. Manifest mới cho binary V13 yêu cầu SchemaVersion=3; không thêm cột ManifestVersion hoặc ProjectionDigestVersion chưa có trong code. Completed manifest của schema cũ được giữ nguyên và có API đọc/hash lịch sử, nhưng không được dùng để kích hoạt binary schema3. Manifest đang active của schema cũ phải được hoàn tất bằng binary phù hợp trước migration; migration từ chối thay vì xóa/chuyển version giữa cùng RunId.

Migration không cấp ServingEnabled. Chỉ quy trình freeze, audit prefix/hash/digest, stage/readback/complete và verified activation tương thích schema hiện hành mới cấp quyền phục vụ.

## 9 Mô hình dữ liệu schema3 và transaction Apply

**Migration 003 và mã nguồn schema3 đã được bổ sung. Database LAN hiện có không được tự nâng cấp trong lượt sửa code.** Giữ bảy bảng nghiệp vụ/log/node hiện có và bảng RecoveryManifest của phục hồi; không thêm payment ledger hay bảng hành khách. Migration schema3 phải có checksum/version riêng và chạy theo cửa nâng cấp ở mục 17.

| Bảng | Khóa và thuộc tính chính | Ràng buộc schema3 |
| --- | --- | --- |
| Trips | TripId PK, TotalSeats | Duy nhất TripId=1, TotalSeats=10 |
| Seats | PK(TripId,SeatNo), Status, CurrentReservationId, CurrentOwnerId, VersionIndex | Đúng 10 hàng; SeatNo 1..10; AVAILABLE có hai current field null; HELD/SOLD có cả hai; VersionIndex không vượt LastAppliedIndex |
| Reservations | ReservationId PK, TripId,SeatNo,OwnerId,Status,CreatedUtc,ExpiresAtUtc nullable,ExpiryRequestId nullable,UpdatedIndex | FK ghế; UNIQUE(ReservationId,TripId,SeatNo,OwnerId); filtered UNIQUE(TripId,SeatNo) khi HELD; filtered UNIQUE ExpiryRequestId khi khác null; Status thuộc HELD/CONFIRMED/CANCELLED/EXPIRED |
| Tickets | TicketId PK, ReservationId,TripId,SeatNo,OwnerId,SoldUtc,CreatedIndex | UNIQUE(TripId,SeatNo), UNIQUE ReservationId; FK ghép đúng reservation/ghế/chủ; không xóa khi quầy CANCEL |
| OperationLog | LogIndex PK, EventId,Epoch,WriterId,RequestId,PreviousHash,EventHash,PayloadBytes | UNIQUE EventId/RequestId; log liên tục; payload chứa event version; giữ nguyên bytes cũ |
| RequestResults | RequestId PK,OwnerId,CommandHash,LogIndex,ResultPayloadBytes | Một result cho một event; FK LogIndex và liên hệ RequestId/log được Apply/oracle kiểm tra; không UPDATE kết quả cũ khi expiry |
| NodeState | Một hàng NodeId,DatasetId,AcceptedEpoch,AcceptedLeader,LastAppliedIndex,HeadHash,SchemaVersion | SchemaVersion=3 sau migration; không chứa cờ tự boot ServingEnabled |
| RecoveryManifest | Các field/định dạng canonical hiện có, có SchemaVersion | Manifest cũ giữ nguyên hash; activation V13 yêu cầu schema3; không thay plan của RunId đang chạy |

ExpiresAtUtc dùng datetime2(7); ExpiryRequestId là uniqueidentifier. Hai field cùng null cho dữ liệu event v1, hoặc cùng có giá trị. Với reservation có TTL, ExpiresAtUtc=CreatedUtc+60 giây và ExpiryRequestId khác GUID rỗng. EXPIRED bắt buộc có hai field; timestamp/hạn/ExpiryRequestId không đổi khi chuyển trạng thái. CHECK/FK/index là hàng rào cục bộ; Apply và oracle còn xác minh nguồn phiên bản, quan hệ trạng thái và lịch sử. Không dùng “CreatedUtc trước ngày migration” để suy dữ liệu cũ.

Seats giữ FK ghép (CurrentReservationId,TripId,SeatNo,CurrentOwnerId) tới Reservations. HELD phải trỏ reservation HELD đúng chủ/ghế; SOLD phải trỏ reservation CONFIRMED và đúng một ticket; CANCELLED/EXPIRED không còn là current reservation của bất cứ ghế nào. Một ghế không đồng thời HELD và có ticket. Tổng SOLD/ticket không vượt 10. Tính hết hạn theo thời gian không phải CHECK phụ thuộc GETUTCDATE: reservation quá hạn vẫn HELD cho tới event giải phóng Stable.

### 9.1 Transaction ghi mới

Một transaction fully durable theo thứ tự:

1. Giữ trusted access lease; kiểm tra dataset, schema3, authority hiện hành và expected index; khóa NodeState/seat/reservation bằng isolation/lock thích hợp. Serialize mọi Apply trên node.
2. Kiểm tra RequestId trước khi lấy thời gian hoặc quyết định. Cùng identity trả nguyên event/result; khác identity trả conflict. Không gia hạn HOLD khi duplicate.
3. Đọc state và đúng reservation/ticket liên quan trong transaction; lấy DecisionUtc đúng một lần sau khi chờ khóa hoàn tất. Lệnh expiry kiểm tra admission nội bộ, hạn và ExpiryRequestId đã lưu; NOT_DUE/OBSOLETE không tạo event.
4. Primary quyết định bằng state và DecisionUtc; sinh ID cần thiết đúng một lần. HOLD mới tạo cả ReservationId/ExpiryRequestId. Tạo event v2 canonical rồi xác minh patch/result và mọi invariant. Với CONFIRM quá hạn, lưu NO_CHANGE/RESERVATION_EXPIRED, không tự gộp expiry của reservation khác vào event.
5. INSERT reservation mới hoặc UPDATE đúng trạng thái cũ; UPDATE Seats theo BeforeSeatVersion; INSERT Tickets khi bán. CANCEL/EXPIRE giữ hàng reservation cuối, không xóa lịch sử.
6. INSERT OperationLog và RequestResults, kể cả lỗi nghiệp vụ NO_CHANGE của lệnh quầy; UPDATE LastAppliedIndex/HeadHash có điều kiện prefix cũ; kiểm tra số hàng ảnh hưởng và các invariant cần thiết; COMMIT không bỏ dở theo cancellation socket.

Toàn bộ projection/log/result/cursor cùng commit hoặc cùng rollback. NO_CHANGE tăng LogIndex nhưng không đổi Seat.VersionIndex. HOLD_EXPIRED là thay đổi trạng thái và tăng Seat.VersionIndex/Reservation.UpdatedIndex bằng LogIndex mới. NOT_DUE/OBSOLETE không tăng chỉ số và không ghi RequestResults. Socket ngắt sau admitted Apply không hủy commit/replication. Không giữ SQL transaction hoặc khóa SQL khi chờ TCP/ACK.

Sau local commit vẫn chưa được trả FINAL hoặc cho đọc projection mới. EXPIRE và lệnh quầy đều cần primary+backup lưu cùng event/result và chỉ công bố sau receipt khớp. SQL failure hoặc commit outcome chưa rõ phải đóng gate; tra lại RequestId/log trong phục hồi, không tạo ID khác để thử lại.

### 9.2 Follower, replay, oracle và đọc

Follower dùng chung lõi Apply transaction, nhưng kiểm tra quyền APPEND hiện hành hoặc RecoveryContext cho replay theo hai đường riêng. Xác minh event v1/v2 theo version; event v2 dùng DecisionUtc trong payload để kiểm tra biên hạn. Không lấy giờ máy nhận để chọn hết hạn; replay sau một năm không làm event CONFIRM lịch sử thất bại vì hạn hiện tại đã qua. BeforeSeatVersion, owner/ghế/reservation, ticket uniqueness và hash prefix đều phải khớp.

Rebuild từ seed+log dựng event v1 với hai field expiry null và event v2 với giá trị đã ghi; không bù hạn từ giờ chạy rebuild. Oracle kiểm tra EXPIRED không có ticket/current seat, bất biến TTL và digest đúng version. Không thay digest v1 bằng material tự serialize từ DTO mới có thêm null.

GET_SEATS, GET_RESULT và GET_MY_RESERVATIONS chỉ đọc tại primary có thẩm quyền và tiền tố Stable. GET_MY_RESERVATIONS giữ paging với cursor dataset/epoch/K/owner; K đổi thì lấy lại từ đầu. ReservationReadRow gồm identity/trạng thái/thời gian/chỉ số của reservation, ExpiresAtUtc nullable và TicketId nullable. SQL LEFT JOIN Tickets theo ReservationId/TripId/SeatNo/OwnerId rồi lọc owner từ phiên; chỉ CONFIRMED có mã vé. Không tạo endpoint GET_MY_TICKETS riêng, không gửi ExpiryRequestId nội bộ cho quầy. SDK dùng cùng API này để khôi phục danh sách vé sau restart mà không cần nhớ RequestId.

Không bổ sung PII hoặc sửa BusinessResult để nhét bản vé hiện tại vào kết quả lịch sử. Read-model ticket được join/kiểm tra với reservation CONFIRMED/SOLD và lọc owner từ phiên. Một quầy không đọc vé/kết quả/lịch sử reservation của quầy khác. Các API riêng có thể trả K khác nhau nếu có mutation xen giữa; UI không gộp chúng thành một snapshot nguyên tử giả.

## 10 Luồng ghi primary-backup đồng bộ

1. SDK ghi pending bền vững rồi gửi command. Server kiểm tra phiên, dataset và đầu vào.
2. Coordinator cấp một grant nội bộ cho worker. Đây là ánh xạ Request/Grant/Release của loại trừ tập trung: server thực thi vùng găng thay quầy. Không cấp SQL cho quầy. Grant giữ tới khi operation Stable hoặc cụm bị đóng gate.
3. Nếu RequestId đã có ở tiền tố Stable, trả ResultPayload cũ. Nếu nội dung khác, REQUEST_CONFLICT.
4. Primary chạy một SQL transaction DecideAndApply. Sau commit, LastAppliedIndex tăng một; StableIndex chưa tăng. Không công bố trạng thái mới cho đọc nghiệp vụ.
5. Primary gửi APPEND_APPLY nguyên event tới các backup hợp lệ. Backup ghi log, result và projection cùng SQL transaction; chỉ ACK_APPLIED sau commit bền vững. ACK chứa NodeId, AuthorityEpoch, EventEpoch, LogIndex, EventId và EventHash khớp request. Với ghi mới, hai epoch đều bằng epoch đang phục vụ.
6. Khi ít nhất một backup ACK hợp lệ, primary đặt StableIndex bằng LastAppliedIndex trong RAM. Đây là điều kiện công bố. Backup thứ ba có thể chậm và bắt kịp sau.
7. Trả FINAL với ResultPayload đã lưu, nhả grant, nhận thao tác tiếp. Client lưu kết quả rồi cập nhật trạng thái xác nhận trên UI.

Một mutation chỉ có đúng một event. Không thay payload khi đổi backup hoặc retry ACK. Nếu một backup chậm, thử backup còn lại với đúng event, đồng bộ prefix trước nếu cần. Chỉ cần một ACK backup hợp lệ; test chặn một ACK không mặc nhiên phải làm cả cụm dừng.

Nếu hết thời gian replication mà chưa có ACK, trả UNKNOWN khi còn kết nối và chuyển BLOCKED_UNCERTAIN. Không xử lý mutation hoặc đọc nghiệp vụ tiếp. Tiếp tục đối soát/nhân bản đúng event này; khi xác nhận được hai bản bền vững thì mở gate và client có thể GET_RESULT. Primary đang sống không được tùy ý bỏ event LocalApplied để tiếp tục lịch sử khác.

Sau UNKNOWN, một worker giữ trách nhiệm đối soát đúng event bền vững trong cùng authority. Khoảng chờ nền tăng 1, 2, 4, 8, 15 giây và giữ trần 15 giây, cộng jitter 0..250 ms; mỗi đợt gọi replica có deadline 5 giây. Đây là giới hạn tốc độ đối soát, không kéo dài vô hạn thời gian chờ của quầy. Mất kết nối tạm thời tiếp tục chờ, receipt sai không mở gate. Prefix conflict hoặc lỗi không được phân loại tạm thời đóng quyền để điều tra. Shutdown hủy worker; freeze/đổi authority chấm dứt quyền đối soát cũ. Phản hồi đến sau freeze không được đổi trạng thái phục hồi. Restart dùng log SQL và quy trình recovery hiện có, không dựa vào timer RAM.


Client ngắt kết nối không hủy operation đã bắt đầu. CancellationToken của socket không được dùng để rollback hay bỏ replication sau LocalApplied. Lệnh còn nằm trong queue, chưa bắt đầu, có thể bị từ chối an toàn; SDK vẫn giữ RequestId để retry.

Khi host dừng trong lúc gọi Apply SQL hoặc chờ nhân bản, kết quả commit có thể chưa quan sát được. Nếu còn trả lời được, coordinator trả UNKNOWN và đóng quyền phục vụ. Lệnh chắc chắn chưa gọi Apply có thể trả CLUSTER_NOT_READY. Quầy giữ RequestId để truy kết quả sau recovery.

**Chỉnh đúng nhận thức:** Apply ở primary trước nhân bản không tự nó là lỗi. Lỗi là trả thành công/cho đọc hoặc quyết định lệnh tiếp quá sớm, hay phục hồi từ bản sao thiếu lịch sử. V13 cho phép local Apply trước replication nhưng khóa công bố và chỉ FINAL sau hai bản lưu bền vững. Không gọi SQL commit này là distributed commit/2PC.

### 10.1 Cập nhật quyền xử lý và tác vụ hết hạn

Worker lấy AcceptedAuthority và ServingGeneration nguyên tử trước xử lý. Các completion/catch muộn dùng thao tác kiểm token và chuyển trạng thái trong cùng khóa Control; không dùng cặp kiểm CanServe rồi BlockUncertain tách rời. Freeze, activation và chuyển vòng đời liên quan phải vô hiệu hóa lượt cũ. Cùng Epoch/Leader vẫn có thể là một lượt mới sau Rejoin. Không giữ khóa Control hoặc lease SQL xuyên qua chờ mạng.

Công việc cũ hết quyền trả UNKNOWN nếu có khả năng đã Apply, nhưng không ghi đè trạng thái recovery mới. Lỗi SQL đang thực thi dưới lease vẫn đóng gate theo đường lỗi storage; không sửa bằng cách bỏ mọi lỗi khi Maintenance. Nhánh pending replication tiếp tục kiểm đúng event đang có quyền.

Worker hết hạn chỉ đề nghị EXPIRE nội bộ khi Primary có quyền. Một lượt giữ có một identity hết hạn bền vững để retry cùng ý định. EXPIRE không chen qua mutation chưa Stable, không UPDATE SQL trực tiếp từ timer, không được dùng chứng cứ local để làm UI trống ghế trước công bố. Backup chậm bắt kịp qua CatchUp/Rejoin có kiểm soát; không coi có heartbeat là tự đồng bộ dữ liệu.

## 11 Quy tắc APPEND và retry

| Tình huống follower | Hành vi |
| --- | --- |
| Sai certificate/WriterId/AcceptedLeader/Epoch | REJECT_AUTHORITY; không đổi SQL |
| Sai DatasetId/schema/protocol | REJECT_DATASET_OR_VERSION |
| Index=LastApplied+1, PreviousHash khớp, BeforeVersion khớp | Apply transaction và ACK_APPLIED |
| Index đã có và EventId/hash/payload đều giống | ACK_APPLIED lại; không Apply lần hai |
| Index đã có nhưng khác event/hash | PREFIX_CONFLICT; đóng node, không ghi đè |
| Index lớn hơn LastApplied+1 | GAP(expected=LastApplied+1); yêu cầu catch-up |
| Projection/owner/status trái bất biến | INVARIANT_VIOLATION; không ACK, cách ly |

Lặp bản tin, lặp ACK và ACK đến muộn chỉ được khớp với event đang chờ. Receipt của epoch trước hoặc EventId khác không làm tăng StableIndex. Peer connection thay đổi không thay đổi identity của event.

## 12 Bầu chọn Bully và chuyển quyền

Heartbeat mỗi 1 giây; nghi ngờ sau 3 heartbeat liên tiếp không nhận được. Tham số là lựa chọn demo, không phải bằng chứng crash. Timeout Answer 2 giây, timeout Coordinator 5 giây; có backoff ngẫu nhiên 0..500 ms khi khởi động lại vòng để tránh dồn bầu. Đo thời gian bằng đồng hồ đơn điệu.

Nút đủ điều kiện bầu là node đã được đồng bộ và admitted trong đợt hoạt động hiện tại. Node RECOVERING không trả ANSWER với tư cách ứng viên đủ điều kiện. Khi nhận ELECTION hợp lệ, gửi ANSWER, rồi khởi động/duy trì vòng bầu tới các ID lớn hơn. Không có ANSWER thì phát COORDINATOR; có ANSWER thì chờ COORDINATOR; hết thời gian chờ thì phát động lại. ElectionRound có InitiatorId và GUID để khử lặp; bỏ kết quả chỉ tới node đã biết không đủ điều kiện. Coordinator chỉ ghi CANDIDATE, không mở gate.

Lưu ElectionCandidateId/round riêng với ServingState và AcceptedLeader. COORDINATOR cập nhật kết quả bầu trong giai đoạn phục hồi, không ghi đè quyền phục vụ đang được công nhận và không tự demote/promote một PRIMARY_READY khỏe. Message bầu có AuthorityEpoch của đợt hiện hành; kết quả epoch cũ bị bỏ sau khi activation mới hoàn tất. Thay ServingState/quyền phục vụ chỉ qua ClusterControl và các điều kiện đóng gate hoặc chuyển quyền đã quy định.

Trong quiescent recovery, người vận hành chờ bầu hội tụ trên hai node sống đủ điều kiện; node ID lớn hơn là ứng viên. Nếu một node chưa đồng bộ/khác epoch, không tự coi nó là đủ điều kiện chỉ vì đang online.

Quy trình Promote bắt buộc:

1. Đóng gate nghiệp vụ ở hai node tham gia; chờ hoặc đánh dấu operation hiện tại chưa rõ. Tạo RecoveryRunId và snapshot chứng cứ log/metadata của cả hai.
2. Cách ly primary cũ bằng dừng hẳn Server.Host và ngăn tự khởi động, hoặc tắt máy. Ping timeout, một cờ gửi qua mạng hoặc epoch mới không thay thế bước này.
3. Kiểm tra hai node cùng DatasetId, schema và AcceptedEpoch/AcceptedLeader hiện hành. Nếu khác epoch/quyền không rõ, giữ BLOCKED; không chọn lịch sử bằng “node ID lớn hơn”. Trường hợp lỗi chồng khi chưa sửa xong đợt trước không thuộc mức cam kết một lỗi.
4. Đọc toàn bộ hash chain và kiểm tra projection/result của hai node. Hai lịch sử phải có quan hệ tiền tố. Nếu có cùng Index khác hash, giữ BLOCKED và điều tra; không chọn lịch sử dài hơn một cách mù quáng.
5. Chọn lịch sử dài hơn trong hai lịch sử tương thích, bao gồm event cuối có thể chưa từng được client nhận FINAL. Replay để cả hai node có cùng K, HeadHash và business/result digest. UNKNOWN có thể được hoàn tất thành công hoặc lỗi nghiệp vụ trong phục hồi.
6. Lập manifest gồm RunId, OldEpoch, NewEpoch=OldEpoch+1, CandidateId, hai ParticipantId, K, HeadHash và digest. Lưu manifest và AcceptedEpoch/Leader mới bền vững trên cả hai node sau khi dữ liệu đã khớp. Chưa ACK đủ hai node thì không mở gate. Nếu crash giữa bước này, xem quy tắc tiếp tục manifest bên dưới.
7. Ứng viên đọc lại xác nhận hai bản cùng manifest/epoch/prefix; đặt StableIndex=K, mở PRIMARY_READY ở đúng một node. Node kia BACKUP_READY. Mọi API công bố quyền phục vụ kiểm tra epoch/leader đã chấp nhận.
8. SDK reconnect, đăng nhập lại và resolve pending bằng cùng RequestId. Node cũ trở lại chỉ RECOVERING.

Manifest dở dang: gate của tất cả node boot lại luôn đóng. Nếu chưa hoàn tất bước ghi quyền trên cả hai participant, người vận hành chỉ được **tiếp tục chính RecoveryRunId đã lưu**, với cùng CandidateId, K/hash và cùng NewEpoch; đối chiếu hai bản rồi hoàn thành bản còn thiếu. Không tạo một promotion cạnh tranh, không tự giảm epoch, không cho ghi trong thời gian này. Nếu không lấy đủ hai participant hoặc metadata trái nhau, BLOCKED để phục hồi thủ công đầy đủ. Một người vận hành và việc không cho mở quyền ngoài API quản trị là giả thiết của bản cơ sở.

Epoch không tự fence node vật lý; toàn bộ mức an toàn chuyển quyền phụ thuộc cả fencing, dữ liệu, manifest và một cổng kích hoạt. Không tự động chuyển writer về S3 khi S3 trở lại. Chỉ admit S3 sau catch-up; mọi chuyển vai trò chủ động tiếp theo cũng thực hiện quy trình dừng ghi/cách ly writer cũ.

### 12.1 Completion cũ và phạm vi công cụ kiểm thử

Sau freeze, cài recovery context hoặc activation, callback cũ không được thay role/xóa context. Phải kiểm cả generation, không chỉ epoch. Với Rejoin đã đối soát, phục hồi authority của nguồn trong manifest; một candidate cũ trong RAM không tự thay đổi authority đó. Bootstrap/promotion vẫn phải kiểm ứng viên và bằng chứng đúng loại run.

Flag --approve-primary trong test chỉ được sử dụng cho profile kiểm thử mới do operator chủ động cho chạy. Không áp dụng flag đó vào cấu hình LAN đang phục vụ hoặc dùng dashboard để bỏ qua fencing. Các ca pause/crash có cleanup đúng PID, start time, executable và ownership record; không kill mọi tiến trình dotnet.

## 13 Crash ở từng mốc và dữ liệu chưa rõ

| Mốc crash primary | Dữ liệu có thể có | Quy tắc |
| --- | --- | --- |
| Trước local SQL commit | Chưa có event ở đâu | Retry cùng RequestId có thể quyết định lại |
| Sau local commit, chưa backup nào Apply | Chỉ máy cũ có event | Không có FINAL; hai survivor có thể không chứa event này |
| Backup Apply xong, ACK mất | Event có ở primary và backup | Hai survivor giữ event nếu có trong một log; replicate lại rồi công bố |
| Primary nhận ACK, chưa trả FINAL | Event đã đủ hai bản | Giữ event; client UNKNOWN tra lại kết quả |
| Sau FINAL, response tới client hoặc bị mất | Event và kết quả đã đủ hai bản | Không được mất/đổi kết quả sau một node crash |

Với ba node và một node crash, cặp hai survivor giao với mọi cặp hai node đã lưu một FINAL. Bởi vậy, xem cả hai survivor sẽ giữ được mọi FINAL nếu log không bị sửa và hai lịch sử tương thích. Không có cơ sở này khi chỉ khảo sát DB của candidate hoặc đã mất hai node chưa phục hồi.

Sự kiện chỉ có trên primary cũ và chưa từng đủ điều kiện FINAL có thể bị loại khi hai survivor tạo lịch sử mới. Khi node cũ rejoin, nhánh đó phải được lưu vào kho lưu trữ phục hồi rồi thay bằng lịch sử hiện hành; không mang qua replay tự động. Nếu LogIndex bị dùng lại trong nhánh mới, Epoch, EventId và hash khác phân biệt hai sự kiện. Khóa đối chiếu ACK luôn gồm epoch/event/hash, không chỉ LogIndex. RequestId của lệnh chưa có trong lịch sử được giữ được phép retry cùng ID và quyết định lại; vì chưa FINAL nên không có hai kết quả đã xác nhận mâu thuẫn.

Các mốc crash trên áp dụng cả event EXPIRE. Nếu hết hạn đã FINAL thì phục hồi giữ EXPIRED/AVAILABLE; nếu mới LocalApplied thì xử lý như đuôi chưa rõ. Nếu CONFIRM đã FINAL thì replay giữ vé, không chạy lại logic hết hạn để thu hồi vé. Client mất kết quả HOLD rồi hạn trôi vẫn tra kết quả HOLD cũ, sau đó đọc trạng thái hiện tại.

## 14 Rejoin và đối soát

Với 10 ghế, chọn catch-up trong khoảng dừng mutation ngắn để dễ làm đúng. Primary hoàn tất event đang chờ nếu có, rồi chuyển MAINTENANCE; nếu không thể hoàn tất, giữ BLOCKED_UNCERTAIN. Chốt K=StableIndex=LastAppliedIndex.

Node trở lại gửi DatasetId, AcceptedEpoch, LastAppliedIndex và HeadHash. Node bị lệch dataset không được sửa lén bằng đổi DatasetId. Cùng lịch sử tiền tố thì gửi các event còn thiếu từ LastApplied+1. Nếu nhánh cũ có đuôi khác, cần RepairPlan do admin xác nhận, archive trước, rồi dựng lại từ seed và log hiện hành. Không auto overwrite log xung đột của node đang được dùng làm survivor trong promotion.

Transfer payload nhận và kiểm tra ngoài SQL transaction. Apply/rebuild cục bộ không chờ mạng trong transaction. Chỉ sao chép dữ liệu cụm; không copy NodeId, SQL credentials, private key hoặc quyền phục vụ. Sau replay phải so HeadHash và digest canonical của Seats, Reservations, Tickets, RequestResults cùng mốc K. Chỉ sau đó lưu AcceptedEpoch/Leader hiện hành và admit BACKUP_READY. Primary mở lại khi dữ liệu của chính nó Stable và vẫn có một backup hợp lệ.

**Quyền replay khác quyền ghi mới:** APPEND_APPLY bình thường chỉ nhận event mới do AcceptedLeader ở đúng AcceptedEpoch phát hành. REPLAY_ENTRY đi qua API riêng với RecoveryContext, được admin cài trước trên node đang freeze/RECOVERING: RunId, DatasetId, SourceNodeId được xác thực, TargetNodeId, TargetEpoch/Leader, base index/hash, K/head hash và loại Join hoặc Promotion. Context chỉ cấp quyền nhận lịch sử đã chốt; không cấp ServingEnabled và không nhận mutation từ client. Vì vậy node có AcceptedEpoch cũ vẫn nhận được replay được ủy quyền, trước khi AcceptedEpoch được cập nhật ở cuối. Event lịch sử giữ nguyên Epoch/WriterId/EventId/hash; kiểm tra quyền trên envelope/context hiện hành, không buộc event cũ mang epoch của nguồn mới. Context bị thu hồi sau hoàn tất hoặc hủy run. Thiếu context hoặc sai nguồn/mốc thì từ chối, không nới điều kiện của APPEND_APPLY.

Digest sắp theo khóa, chuẩn hóa null, GUID và thời gian; định nghĩa serializer chung trong Contracts. Không dùng CHECKSUM SQL ngắn làm bằng chứng duy nhất. Không có ReadSnapshot(K) lịch sử trên bảng hiện tại: muốn K cũ thì dựng projection tạm từ seed+log tới K. Không gọi phép so ở mốc tĩnh là thuật toán snapshot toàn cục ND6.

Sau khi primary được kích hoạt, worker quét các reservation HELD có ExpiresAtUtc đã quá hạn từ SQL và tiếp tục bằng identity đã lưu. Không tạo hạn mới từ thời điểm boot. Giữ nguyên dữ liệu NodeId/PFX/pin cục bộ. Khi schema/digest version khác nhau, không coi digest khác là bằng chứng business conflict để tự sửa; chuyển sang quy trình nâng phiên bản ở mục 24.

## 15 TCP/TLS, SQL và bảo vệ công cụ kiểm thử

### 15.1 Các cơ chế đang dùng

Client, peer và operator đi qua TCP/TLS, khung length-prefix tối đa 1 MiB và JSON có phiên bản. Client kiểm pin SHA-256, tên/IP SAN và thời hạn chứng thư; peer gắn pin với NodeId; operator dùng mTLS và pin riêng. TLS 1.2/1.3 do SslStream của nền tảng cung cấp. Không có chế độ bỏ kiểm tra tên/pin để nối được khi IP thay đổi. Khi đổi endpoint phải provision lại SAN/pin/cấu hình đồng bộ.

OwnerId lấy từ phiên đăng nhập. Tài khoản quầy được kiểm bằng salt ngẫu nhiên, PBKDF2-HMAC-SHA256 và so sánh hash constant-time. A/B/C là quầy, không phải tài khoản SQL hay vai Primary. Client không có connection string SQL; Host dùng Windows Authentication tới SQL cục bộ, không cập nhật database của máy khác qua SQL LAN.

Host giới hạn 128 kết nối đang hoạt động cho mỗi listener, TLS handshake 10 giây, queue mutation 256. Khi queue đầy trả RETRY_LATER trước Apply. Deadline socket chỉ dừng chờ của caller; operation đã LocalApplied vẫn phải nhân bản/đối soát đúng event, không tạo RequestId mới.

### 15.2 Startup SQL được sửa trong V13

Probe startup là SELECT-only, kiểm schema/checksum, node/dataset, durability và lịch sử. Tối đa ba attempt trong budget tổng 60 giây; backoff 500 rồi 1.000 ms; chỉ retry nhóm SQL timeout/deadlock/reset/network transient đã phân loại. Probe dùng kết nối không pooling và không bật driver retry ẩn để tránh nhân số lượt thử hoặc cache lỗi đăng nhập. Caller cancellation được ưu tiên; schema/node/dataset sai không được retry thành công giả.

Không áp dụng policy này cho DecideAndApply, commit, Append hoặc replay mutation. Lỗi mutation vẫn giữ quy tắc UNKNOWN/đóng gate, không chạy lại transaction bằng danh tính mới. Background health probe vẫn một lượt fail-closed, kết quả được áp dụng bằng state generation để lượt probe cũ không phá recovery mới. Lỗi SQL thật trong storage lease vẫn được chặn.

Cấu hình do công cụ demo tạo dùng connect timeout 15 giây. Readiness demo chờ tối đa 75 giây để bao startup policy, phát hiện Host đã exit và chỉ rõ node/exit code thay vì chỉ báo TLS timeout. Negative test phải kiểm đúng lý do từ chối, không chỉ dựa exit code 1.

### 15.3 Phạm vi bảo mật còn lại

Bản review ngày 10/12/2026 bổ sung deadline LOGIN/idle/frame và admission riêng cho client chưa đăng nhập; profile công khai tách khỏi secret DPAPI, bàn giao qua AES-GCM; monitor không sao chép account; manifest v2 kiểm SQL resource và bundle DLL/EXE/runtime JSON. Agent kiểm lại trước PREPARE/START và giữ read lease trên artifact khi Host/worker chạy. Chi tiết chuyển định dạng và đổi ca ở docs/operations/HARDENING_AND_CASE_SWITCH.md. Bằng chứng localhost/agent loopback được ghi riêng; chưa suy thành nghiệm thu ba laptop LAN.

Đợt nghiệm thu tự động chỉ dùng tài khoản/chứng chỉ ngẫu nhiên dành cho test, profile lưu trong thư mục ACL riêng cho user Windows hiện tại và SYSTEM. Không commit PFX, password, session token, account.json hoặc nguyên thư mục profile. Báo cáo chia sẻ chỉ chứa kết quả đã loại bí mật. Đây cũng là yêu cầu vận hành: không đưa DPAPI store, encrypted transfer hoặc PFX vào report công khai. Bản sửa dùng secret store riêng cho công cụ demo; cần import lại khi đổi máy/tài khoản Windows.

### 15.4 Quyền của dashboard

Dashboard/Agent/Worker là công cụ kiểm thử tách khỏi nghiệp vụ và ba thuật toán chính. Fault hook mặc định tắt, chỉ dùng profile được cho phép và operator mTLS, có lease. Monitoring không được coi là bằng chứng FINAL, không tự cấp Primary. S3 có thể là máy điều phối demo vì ban đầu là Primary, nhưng vòng đời dashboard độc lập Host; dừng S3 Host không được làm mất toàn bộ log của controller.

## 16 Hợp đồng module theo mã nguồn V13

| Module/API | Trách nhiệm |
| --- | --- |
| Contracts | Enum/DTO/canonical/hash; HoldPolicy.DurationSeconds=60; StorageSchema.CurrentVersion=3; InternalExpiryCommand và read row |
| CommandCoordinator.SubmitAsync | Public HOLD/CONFIRM/CANCEL, từ chối EXPIRE và field nội bộ; một queue/mutex và stamp phục vụ gắn lúc enqueue |
| CommandCoordinator.SubmitExpiryAsync | Cổng in-process tin cậy cho InternalExpiryCommand; cùng queue/Apply/replication với quầy |
| ExpiringBookingDecisionEngine.Decide | Quyết định thuần trên state đã khóa và UTC do SQL cấp; tạo deadline một lần, kiểm biên, không I/O |
| SqlBookingStore.DecideAndApplyAdmittedAsync | Kiểm stamp tại admission SQL nguyên tử; quyết định và commit log/result/projection cùng transaction |
| SqlBookingStore.DecideAndApplyAsync | API authority trực tiếp dùng trong lớp storage/test tin cậy; không phải cổng cho client hoặc worker bỏ qua coordinator |
| SqlCoordinatorStore.MarkStableAsync | PublishStableIndex kiểm generation/authority/prefix nguyên tử |
| HoldExpiryWorker | Qua CommandCoordinator.GetDueExpiriesAsync để tuần tự hóa cả scan và ghi; quét mỗi giây; gửi đúng persisted ExpiryRequestId, không UPDATE SQL trực tiếp |
| SqlBookingStore.ReadDueExpiriesAsync | Đọc primary Stable, join current seat/reservation và metadata đã lưu; tối đa 10 ứng viên |
| SqlSnapshotReader/read reservations | Đọc row có expiry/TicketId theo owner và mốc K; paging khóa cursor dataset/epoch/K/owner |
| ReplicaReceiver/SynchronousReplicaSender | Append đúng event nguyên byte, ACK sau commit; primary cần một backup receipt khớp; conflict giữ đóng gate |
| ClusterControl | Quản lý authority/generation, storage lease, Maintenance, pending replication và verified activation |
| RecoveryOperator/Planner | Freeze, đối chiếu hai lịch sử, fencing khi promotion, replay/audit/manifest/readback trước activation |
| Client SDK/WinForms | Persist pending trước gửi; retry/resolve cùng identity; tra mã vé từ server; countdown không tự giải phóng ghế |

ServingAuthorityStamp là dữ liệu cục bộ trong process gồm Generation/Epoch/LeaderId, không thêm vào canonical command/event/manifest. Freeze, block và activation vô hiệu stamp cũ kể cả epoch không đổi. Kết quả bất đồng bộ cũ không được xóa context phục hồi mới; storage Block thật dưới lease vẫn có tác dụng khi freeze đang chờ lease.

Worker chỉ đọc ứng viên expiry, SQL quyết định lại sau lock. Public payload không được khai SYSTEM, EXPIRE hoặc hạn để vượt quyền. Early/obsolete expiry không tạo event/result và không tiêu thụ danh tính, còn duplicate đã lưu trả đúng kết quả cũ. Replay kiểm DecisionUtc của event, không chạy worker giữa replay.

## 17 Vận hành, giao diện và nâng cấp phối hợp

### 17.1 Ba máy và khởi động

Mỗi máy chạy một Server.Host và một SQL cục bộ; mọi process boot ở RECOVERING, không tự mở Primary từ NodeId hoặc SQL. Bootstrap chỉ dành dataset seed mới đã kiểm trên ba node. Lịch sử đã có dùng run recovery phù hợp, giữ RunId/checkpoint khi tiếp tục. Không tự promote vì timeout hoặc dùng database rỗng làm chuẩn.

Client có thể nằm trên cùng máy server hoặc một máy quầy riêng. Ví dụ máy thứ tư dùng quầy B trong khi máy S2 chỉ chạy Host; không tạo server S4. Mỗi process client có pending directory riêng, giữ khóa store một process; không sao chép thư mục pending giữa các quầy để dùng chung.

### 17.2 Nâng schema2 lên schema3

Đây là nâng đồng bộ, không rolling upgrade. Dừng tiếp nhận lệnh, xử lý run recovery active bằng binary cũ đúng phiên bản, sao lưu mỗi database/cấu hình/pending và ghi mốc node/dataset/authority/K/hash. Dừng có kiểm soát mọi Host cũ trước explicit init/migrate; không để writer schema2 chạy song song khi bắt đầu event2.

SqlDatabaseBootstrap.InitializeAsync và lệnh init hiện tại kiểm database/NodeId/DatasetId/checksum rồi nâng 1→2→3 hoặc 2→3 trong transaction. Dữ liệu cũ giữ nguyên ID, bytes/hash event/result, authority, completed manifest và expiry null. Một active run cũ, checksum/schema/identity sai hoặc constraint không đúng phải dừng; không tự repair/reset. Host startup chỉ kiểm, không tự migration.

Sau nâng, dùng cùng binary schema3 trên các participant, audit/replay version-aware và một run phục hồi mới hợp lệ để mở quyền. Completed manifest schema2 chỉ đọc/hash để đối chiếu lịch sử, không cấp activation schema3. Nếu không hoàn tất được thì giữ đóng, giữ backup/log/checkpoint; không chạy lại seed, đổi DatasetId hay xóa bảng để ép thành công.

Database S1 thật chưa được nâng trong đợt sửa code. Mỗi máy cần thực hiện bước nâng cấp có backup/đóng Host trước khi chạy bản mới; kết quả test fixture không có nghĩa đã cấu hình lại cụm LAN.

### 17.3 Pending, UNKNOWN và mã vé

SDK ghi pending bằng atomic replace+flush trước khi gửi. Timeout, mất phiên, đổi endpoint, UNKNOWN và NOT_FOUND không sinh RequestId khác. Resolve GET_RESULT gửi hash mong đợi; conflict được giữ bền vững để điều tra. INVALID_COMMAND_FIELDS/INVALID_RESERVATION_ID được ghi vào lịch sử từ chối trước khi mở thao tác mới. Lỗi chưa phân loại giữ pending.

Sau đăng nhập/restart, GET_MY_RESERVATIONS trả ReservationReadRow có TicketId và hạn từ server theo owner. UI hiện full TicketId, có ô readonly và nút sao chép; CONFIRM FINAL mang mã vé cũng được hiển thị ngay. Không cần bấm CONFIRM lại để lấy vé; không suy mã vé từ màu SOLD hoặc tự sinh mã ở client. Chỉ chọn reservation CONFIRMED có TicketId mới bật copy. UNKNOWN không bật vé thành công.

![MainForm thật tra lại cùng mã vé từ server khi mở client mới — SQL/TLS fixture, cùng một máy](testing/evidence/v13/05-ticket-after-client-restart.png)

### 17.4 Countdown và thời hạn

HoldPolicy cố định 60 giây cho demo này, không phải runtime setting có thể đổi tùy ý mà giữ nguyên version lịch sử. UI cập nhật countdown mỗi giây theo ExpiresAtUtc server trả; refresh nghiệp vụ định kỳ ba giây. Client restart khôi phục thời gian còn lại, không cấp lại 60 giây. Legacy hold null hiển thị xử lý thủ công, không bịa hạn.

Tại 0 giây, nút xác nhận bị khóa và UI báo chờ server xác nhận; ghế vẫn HELD nếu chưa có expiry Stable. Khi mất mạng phải đánh dấu stale, không tự đổi AVAILABLE. CONFIRM tại primary chỉ được chấp nhận khi DecisionUtc nhỏ hơn deadline; đúng bằng là hết hạn. CANCEL của hold còn HELD có thể giải phóng ngay cả sau deadline nếu EXPIRE chưa thắng; vé SOLD không bị hủy hoặc hết hạn.

Thời gian vật lý UTC primary quyết định hạn; kiểm tra giờ hệ điều hành/NTP trước demo ba máy. Lamport dùng biểu diễn thứ tự, không đo 60 giây. Chuyển primary/restart không gia hạn; khi cụm đóng quyền thì expiry có thể chậm công bố, không cam kết giải phóng đúng mili giây trong lúc hệ thống không đủ điều kiện phục vụ.

![Host công bố expiry sau một phút; vé SOLD trước đó còn nguyên — fixture, chưa chứng nhận LAN](testing/evidence/v13/07-expired-by-server.png)

## 18 Ma trận lỗi và lời hứa chính xác

| Tình huống | Hành vi V13 | Cam kết |
| --- | --- | --- |
| Một backup dừng, primary và backup kia liên lạc | Ghi với ACK backup còn lại; nếu thiếu prefix thì catch-up | Tiếp tục bán sau khi đạt điều kiện Stable |
| Primary crash thật, hai backup hợp lệ còn | Bully candidate; fence; union tiền tố tương thích; activation | Phục hồi sau gián đoạn có thao tác vận hành |
| Heartbeat timeout nhưng không fence được | Candidate không mở ghi | Dừng chuyển quyền, không hứa tiếp tục bán |
| Phân vùng 1-2, primary ở phía hai node | Có thể tiếp tục nếu backup đó hợp lệ và ACK được | Không tự mở writer ở phía một node |
| Phân vùng 1-2, primary ở phía một node | Không đủ backup ACK; UNKNOWN/BLOCKED | Nhánh hai node không promote trước fencing |
| SQL primary lỗi/commit outcome không rõ | STORAGE_FAULT, dừng công bố, xác minh log | Không suy TCP sống nghĩa là phục vụ đúng |
| ACK/response mất | Giữ identity, gửi lại event hoặc GET_RESULT | Không nhân đôi tác động của RequestId được giữ |
| Peer hợp lệ có prefix/hash conflict | Đóng gate cụm để điều tra, giữ chứng cứ | Không chọn bên nào đúng theo ID hay độ dài |
| Node cũ quay lại | RECOVERING, freeze/catch-up/repair có kiểm soát | Không giành quyền hoặc phát lại đuôi cũ |
| Một node chưa rejoin xong rồi node khác hỏng | Thiếu hai node hợp lệ; BLOCKED | Ngoài đợt chịu một lỗi đã định nghĩa |
| Cả ba restart, ổ còn | Boot đóng quyền; đối soát manifest và log | Có thể phục hồi có kiểm soát, không hứa tự khởi động lại dịch vụ |
| Hai bản dữ liệu cần thiết cùng mất | Dừng, giữ dữ liệu còn lại | Không cam kết giữ mọi FINAL |

| Tình huống bổ sung | Hành vi đích | Giới hạn |
| --- | --- | --- |
| Đồng hồ client về 0, server chưa công bố EXPIRE | Hiện chờ xác nhận; chưa mở giữ mới theo suy đoán local | Đếm ngược không phải bằng chứng SQL |
| Quầy đóng ứng dụng khi đang HELD | Server tiếp tục theo hạn đã lưu | Không cần client online để worker chạy |
| CONFIRM đã lưu nhưng mất phản hồi | UNKNOWN, tra cùng RequestId, cùng TicketId | Không giả định chưa thu tiền từ timeout |
| Cụm đóng quyền khi một lượt giữ hết hạn | Giữ an toàn; xử lý khi phục hồi đủ điều kiện | Không hứa giải phóng đúng giây |
| Chỉ monitor mất kết nối | Hiện số liệu cũ kèm thời điểm; không tự dừng server | Không suy mất polling là máy crash |

## 19 Lập luận tính đúng trong mô hình đã chốt

**Không bán trùng:** coordinator chỉ quyết định một mutation tại một thời điểm trên projection đã Stable. HOLD chỉ tạo giữ ghế khi AVAILABLE, CONFIRM chỉ chuyển reservation hợp lệ, SOLD không bán lại. Transaction giữ mọi quan hệ nhất quán và UNIQUE ticket/ghế chặn lỗi cục bộ. Follower áp dụng cùng Decision theo thứ tự. Sau chuyển quyền, mọi quyết định mới dựa trên tiền tố đã đối soát, không dựa riêng vào ID node.

**Không mất kết quả đã FINAL khi một node crash:** tại thời điểm trả FINAL, event và ResultPayload tồn tại trên hai node. Trong ba node, hai survivor sau một crash chứa ít nhất một bản của event đó. Vì hai log phải tương thích và recovery chọn tiền tố dài hơn rồi lưu ở cả hai trước READY, event và kết quả ấy không bị bỏ. Điều này dựa trên lưu trữ bền vững và xem đủ hai survivor; không dựa vào Bully.

**Retry không nhân đôi:** event/result mang RequestId và CommandHash cùng transaction; primary serialize kiểm tra trùng. Follower duplicate chỉ ACK. Recovery giữ nguyên ResultPayload của lịch sử được giữ; client retry cùng identity. Lệnh chưa từng FINAL và bị bỏ khỏi nhánh cũ có thể được quyết định lại, nhưng không có hai kết quả đã FINAL khác nhau theo lập luận trên.

**Một writer sau chuyển quyền:** primary cũ bị fence vật lý, mọi boot đóng gate, chỉ candidate trong manifest được cấp quyền sau hai bản metadata/dữ liệu khớp. Lập luận phụ thuộc quy trình quản trị tin cậy và không áp cho hai người tự mở quyền ngoài hệ thống. Epoch chỉ giúp từ chối bản tin cũ, không thay bước fence.

**Không lộ trạng thái chưa ổn định:** đọc nghiệp vụ qua cùng coordinator và chỉ khi StableIndex=LastAppliedIndex; transaction đọc lấy dữ liệu và mốc cùng nhau. Backup không phục vụ đọc. Thông tin quản trị local được phân biệt rõ trên UI.

Các lập luận là kiểm tra thuật toán trong mô hình đã nêu. Chương trình thực còn phải kiểm tra migration, SQL isolation, serializer, I/O, cancellation và quyền admin bằng test tích hợp/fault injection. Mô hình hữu hạn, nếu có, không chứng minh chương trình C# hay SQL đã đúng.

**Hạn giữ không tạo writer thứ hai:** CONFIRM, CANCEL và EXPIRE cùng được tuần tự hóa trên state khóa trong SQL. Chỉ một quyết định có thể đổi reservation HELD tương ứng; event cũ không khớp reservation mới không được giải phóng nó. Mốc quyết định được ghi nên backup/replay kiểm cùng điều kiện. Đây là lập luận trong giả thiết giờ và authority, chưa là bằng chứng code đích đã đúng.

**Tra vé sau restart:** vé và RequestResults nằm trong lịch sử bền vững; đọc có owner/gate/snapshot trả lại TicketId đã phát hành. Không dùng tồn tại file resolved trên một máy client làm điều kiện duy nhất để tìm lại vé.

## 20 Kế hoạch kiểm thử và điều kiện đạt

| ID | Tình huống | Oracle bắt buộc |
| --- | --- | --- |
| T01 | Bootstrap đúng/sai dataset | Ba bản seed đúng; dữ liệu cũ không bị reset âm thầm |
| T02 | Ba quầy HOLD cùng ghế | Một OK_HELD; hai lỗi nghiệp vụ cố định |
| T03 | HOLD rồi CONFIRM | Một ticket, ghế SOLD, reservation CONFIRMED |
| T04 | HOLD rồi CANCEL rồi HOLD lại | Lịch sử giữ cũ CANCELLED; một giữ mới hợp lệ |
| T05 | CONFIRM/CANCEL sai chủ | Không đổi ghế/vé, kết quả cố định nếu lệnh hợp lệ |
| T06 | CONFIRM lại với ID cũ và ID mới | ID cũ cùng OK_SOLD; ID mới ALREADY_CONFIRMED cùng ticket |
| T07 | Retry đồng thời cùng RequestId | Một event/result, không thêm tác động |
| T08 | Cùng RequestId đổi nội dung/chủ | REQUEST_CONFLICT; không ghi đè |
| T09 | Bán đủ 10 ghế và yêu cầu dư | Tối đa 10 ticket, không bán lại SOLD |
| T10 | Local commit rồi mất replication | Không FINAL, không đọc trạng thái local; lệnh sau không chạy |
| T11 | Backup Apply rồi mất ACK | Retry APPEND không Apply lần hai; đủ chứng cứ thì trả cùng result |
| T12 | Chỉ chặn một ACK, backup khác ACK được | Có thể FINAL với ACK hợp lệ còn lại |
| T13 | Kill primary trước local SQL commit | Không có nửa transaction; retry cùng identity |
| T14 | Kill primary sau local commit trước replica | Không mất FINAL trước đó; xử lý đuôi chưa FINAL đúng quy tắc |
| T15 | Kill primary sau backup Apply trước ACK | Survivor có event phải được giữ/nhân bản trước READY |
| T16 | Kill primary sau ACK trước response | GET_RESULT sau phục hồi trả đúng result |
| T17 | Mất response FINAL và kill/restart client | Pending resolve cùng TicketId/ReservationId |
| T18 | Candidate stale, survivor khác mới hơn | Candidate lấy lịch sử từ survivor, không chọn DB theo ID |
| T19 | SQL exception sau commit nhưng client thư viện báo lỗi | Dừng gate; tra RequestId, không tạo event thứ hai |
| T20 | Backup crash và rejoin | Freeze, replay, hash/digest cùng K; NodeId không bị copy |
| T21 | Node cũ có đuôi khác ở LogIndex được dùng lại | Archive/repair; epoch/event/hash cũ bị từ chối |
| T22 | Mất heartbeat, old primary vẫn chạy | Không promote khi chưa fence |
| T23 | Partition với primary ở mỗi phía | Hành vi đúng hai dòng ma trận lỗi; không hai writer |
| T24 | Hai node đồng thời bầu, mất ANSWER/COORDINATOR | Tái bầu, hội tụ khi hai node liên lạc ổn định; chưa tự mở gate |
| T25 | Crash trong ghi manifest ở participant thứ nhất | Cả hai đóng quyền; tiếp tục cùng RunId rồi mới mở |
| T26 | Chỉ còn một participant hợp lệ | Không mở quyền/FINAL ghi mới |
| T27 | ACK cũ/sai event/sai hash | Không tăng StableIndex |
| T28 | GAP, duplicate và prefix conflict | Replay đúng mốc; duplicate ACK; conflict đóng gate |
| T29 | GET_SEATS xen giữa LocalApplied và Stable | Không trả snapshot chưa công bố hoặc mốc sai |
| T30 | Đối soát K khi đang có yêu cầu mới | Freeze trước; dữ liệu và result cùng K |
| T31 | Frame chia/gộp, EOF, size ngoài giới hạn | Không lệch JSON/frame, đóng kết nối đúng, không sửa nghiệp vụ |
| T32 | Queue đầy/socket mất sau bắt đầu operation | RETRY_LATER trước nhận; operation đã bắt đầu không bị bỏ |
| T33 | Giả peer/owner/leader hint | Không vượt xác thực hoặc đổi quyền ghi |
| T34 | Pending dataset cũ hoặc hai client dùng cùng store | Từ chối dataset, khóa store; không replay chéo |
| T35 | Restart ba process với dữ liệu còn | Không tự mở bán; bảo toàn FINAL sau đối soát |
| T36 | Một node chưa sẵn sàng rồi thêm lỗi | Dừng đúng giới hạn, không báo chịu được hai lỗi |

Mỗi record gồm commit SHA, DatasetId, epoch, IP/node, cấu hình timeout, mốc gây lỗi, request/event/hash, log ba máy và SQL oracle. Chỉ PASS khi bằng chứng đúng. Kiểm tra LocalApplied, Stable và FINAL riêng, không chỉ nhìn màu ghế.

Đo latency từ một đồng hồ đơn điệu tại client; báo số mẫu, median/p95/max và điều kiện tải. Đo failover tách phát hiện, chờ người vận hành/fence, đối soát, activation và reconnect. Không lấy timestamp hai máy chưa đồng bộ trừ trực tiếp. Không biến số test dự kiến thành số test đã chạy.

### 20.1 Kiểm thử hồi quy bổ sung khi rà kiến trúc

- L01 peer S1 bị blackhole 5 giây, S2/S3 vẫn nhận heartbeat độc lập; mỗi peer tối đa một heartbeat đang chờ. Mất primary thật vẫn tạo ứng viên Bully và không tự mở quyền ghi.
- L02 identity/payload lệch ghế, alias mâu thuẫn hoặc JSON trùng trường phải bị từ chối. Pending v1 bị sửa bytes không được tự gửi lại và file được giữ nguyên.
- L03 cùng owner/RequestId nhưng khác command không nhận kết quả cũ. Kiểm tra cả Host/coordinator/SDK, metadata hash thiếu/sai và conflict sau restart.
- L04 backup trở lại sau hơn ba lượt retry nền vẫn đối soát cùng event. Sai receipt, lỗi tạm, xung đột, freeze trong lúc đang đợi phản hồi và shutdown đều phải đúng gate.
- L05 bộ kiểm tra lịch sử độc lập tìm thứ tự xử lý hợp lệ tôn trọng thứ tự gọi/trả từ một driver. Mười ghế, ba quầy, HOLD/CONFIRM/CANCEL, đọc và retry; phải từ chối lịch sử bị cố ý sửa thành đọc cũ. Phạm vi là lịch sử hữu hạn trong test, chưa là chứng minh mọi lịch thực thi hay record LAN thật.
- L06 status giữ tương thích trường cũ, trả số liệu chẩn đoán mới và không dùng các bộ đếm thay điều kiện FINAL.

L01-L06 bổ sung cho T01-T36. Kết quả local và thử LAN thật được ghi riêng trong docs/testing/LOCAL_INTEGRATION_EVIDENCE.md và TEST_MATRIX.md.

### 20.2 Ca bổ sung cho V13 và tiêu chí nghiệm thu

| ID | Tình huống | Điều kiện đạt |
| --- | --- | --- |
| T37 | HOLD mới và retry/reconnect | Một reservation; giữ nguyên ExpiresAtUtc và ExpiryRequestId |
| T38 | CONFIRM trước/bằng/sau hạn | Quyết định đúng DecisionUtc; bằng hạn không phát vé |
| T39 | Worker chậm, CONFIRM đã quá hạn | Từ chối mua dù projection cũ còn HELD; giải phóng chỉ qua EXPIRE Stable |
| T40 | CONFIRM, CANCEL, EXPIRE tranh nhau | Một chuyển trạng thái hợp lệ; không bán trùng hoặc thu hồi SOLD |
| T41 | Lượt cũ hết hạn sau HOLD mới | Lượt mới và hạn mới không bị sửa |
| T42 | HOLD UNKNOWN rồi EXPIRE, sau đó GET_RESULT | Kết quả HOLD gốc giữ nguyên; UI không báo lượt giữ còn hiệu lực |
| T43 | Mất ACK của EXPIRE | Không lộ AVAILABLE chưa Stable; retry cùng expiry identity |
| T44 | Restart/đổi Primary trước và sau hạn | Không gia hạn; quét lại từ SQL sau activation; không dùng giờ backup quyết định |
| T45 | Mua FINAL rồi restart/chuyển máy quầy | Tra được cùng TicketId từ server, không cần biết RequestId trước |
| T46 | Quầy khác tra vé hoặc đọc khi chưa Stable | Từ chối đúng owner/gate; không lộ vé hoặc prefix chưa công bố |
| T47 | Freeze trước Apply hoặc sau PublishStable | Completion cũ không phá Maintenance/context |
| T48 | Rejoin/activation lại cùng Epoch | Token cũ không đóng quyền lượt mới |
| T49 | Lỗi storage thật khi freeze đang chờ lease | Gate vẫn đóng an toàn; không bị bỏ qua vì sửa race |
| T50 | Hash hoa/thường và hash sai | Ràng buộc cùng canonical intent; đầu vào sai bị từ chối trước tác động |
| T51 | Nâng schema, replay log v1/v2, digest/manifest | Giữ bytes/hash/result cũ; từ chối trộn phiên bản không hỗ trợ |
| T52 | Client giả EXPIRE hoặc system identity | Không đi vào đường mutation nội bộ |
| T53 | Pin/SAN/thời hạn/mTLS sai | Từ chối trước nghiệp vụ, không bỏ xác thực để nối được |
| T54 | TLS xong rồi đứng im hoặc frame bị kéo dài | Hết deadline đúng giai đoạn; trả slot; không hủy operation đã admitted |
| T55 | Gói node và export evidence | Không có operator private key hoặc mật khẩu thật dạng rõ trong evidence chia sẻ |
| T56 | SQL resource/binary khác nhưng source C# giống | Manifest nhận ra khác build; không cho chạy chung bằng chứng |
| T57 | Dừng Host S3 khi S3 điều phối test | Bộ điều phối độc lập vẫn thu được log và trạng thái |
| T58 | Probe SQL sai schema/node/durability | Kiểm đúng lý do từ chối; timeout không được tính như đạt ca khác |

Giữ mã T01-T36 và L01-L06 để truy hồi record. Bộ 15 ca chính trước đó gồm 5 ca tay T01/T02/T03/T04/T09 và 10 ca hỗ trợ T07/T08/T10/T11/T16/T17/T18/T20/T22/T29; bộ rút gọn này chưa bao phủ toàn bộ bổ sung V13. T09 bán hết ghế chạy cuối và không được tự reset giữa ca.

### 20.3 Baseline được chạy trước khi cập nhật tài liệu

| Phạm vi tại commit 76df9c6 | Kết quả thật | Giới hạn |
| --- | --- | --- |
| Restore/build Release, 31 project | PASS; 0 warning, 0 error | Không chứng minh nghiệp vụ hay triển khai V13 |
| Smoke và 11 unit harness | 12/12 harness exit 0; Domain 175/175, TLS loopback và demo safeguards đạt | Có test dùng fake I/O; không đồng nhất toàn bộ với LAN |
| Full SQL Persistence integration | PASS | Database fixture riêng; ba Host/TLS cục bộ, không ba laptop |
| Host SQL probe | Lần đầu 1 lỗi timeout; chạy lại nguyên code đạt 0 failure | Fixture 2 giây dễ timeout; giữ cả hai log, cần siết lý do rejection |
| 10 scenario Dashboard/Core LOCAL | T07/T08/T10/T11/T16/T17/T18/T20/T22/T29 đều PASS | SQL/TLS thật, ba process cùng máy/cùng SQL instance |
| MainForm thật với SDK/TLS/SQL | PASS 35 kiểm tra; giữ, hủy, giữ lại, mua; ba DB cùng 4 event/result và 1 vé, hash/digest khớp | Không tự gõ LoginForm; không tiền thật; không LAN vật lý |
| Probe race của Coordinator/Control thật với I/O giả | Tái hiện lỗi 2/2; exit 1 có chủ ý để báo vi phạm | Code baseline vẫn chưa sửa lỗi Maintenance |
| Database LAN S1 trước/sau | Không đổi: K=0, 10 ghế, 0 vé; hash và metadata giữ nguyên | Chỉ xác nhận database local đã kiểm |

Log không chứa credential dùng chung nằm trong .review/code-check-76df9c6-20261206. Profile/PFX/mật khẩu giả của scenario nằm trong thư mục con có ACL riêng, chỉ user Windows hiện tại và SYSTEM. Không đưa nguyên thư mục private đó vào report, Git hoặc gói chia sẻ. Các tiến trình fixture đã được dừng sau test; database fixture được giữ theo chính sách công cụ.

Không ghi PASS V13 hoặc PASS ba máy chỉ vì bảng baseline trên đạt. Baseline cho thấy luồng chính hoạt động trong môi trường đã thử; các lỗi và kết quả sau sửa được phân biệt tại mục 20.4/25.

### 20.4 Kiểm chứng bản sửa V13

Build Release không warning/error; 12/12 harness smoke/unit đạt, gồm Domain 211/211. SQL integration, expiry, migration và Host SQL probes đạt trong fixture. Agent loopback đạt 10/10 ca (134 kiểm tra); bốn regression recovery đạt 4/4 (20 kiểm tra). MainForm thật đạt 45 kiểm tra: cả hai kích thước cửa sổ, mã vé sau mở client mới và expiry sau 60 giây thật. Đây là kiểm chứng cùng một máy/SQL instance, chưa phải ba laptop LAN.

Kết quả sau sửa được ghi trong docs/testing/V13_VERIFICATION.md và summary.json đi kèm. Phải đọc riêng từng nhóm: unit có fake I/O, SQL fixture thật, Agent loopback, MainForm thật và LAN vật lý. Không cộng các lượt chạy lại thành số ca nghiệp vụ độc lập. Bản baseline ở mục 20.3 giữ nguyên để thấy lỗi nào từng tái hiện; số PASS hiện hành chỉ lấy từ hồ sơ sau sửa.

T37-T52/T58 là danh sách nghiệm thu phần expiry/migration/ticket/generation/probe; cần nối từng bằng chứng thay vì tự đánh dấu mọi T01-T58 đạt từ một build. T54-T56 liên quan hardening bổ sung ở mục 15.3 chưa được nhận là hoàn tất. Nghiệm thu Wi-Fi/LAN ba laptop và kịch bản thao tác vật lý vẫn cần chạy riêng sau nâng cấp cấu hình/schema phù hợp.

## 21 Phân công và các mốc tích hợp

| Thành viên | Trách nhiệm | Điều kiện bàn giao |
| --- | --- | --- |
| Huy | Schema, transaction Apply, receiver, oracle và rebuild projection | Nguyên tử, FK/UNIQUE, SQL failure handling và receipt sau commit |
| Gia Quân | Domain/Contracts, coordinator, dedup, snapshot và replication sender | T02-T12, T27-T29; công bố FINAL đúng sự kiện và mốc Stable |
| Đức An | Bully, authority gate, manifest/recovery và peer identity | T18-T26, T30, T33; cách ly writer cũ và cấp quyền sau đối soát |
| Văn Khoa | WinForms, SDK/pending/reconnect, framing TCP và kết nối client | T17, T31-T35; hiển thị trạng thái có thẩm quyền và giữ đúng RequestId |

G0 chốt DTO/canonical bytes/schema và các quy tắc V13. G1 kiểm tra domain/SQL/coordinator một server bằng unit hoặc local integration; chưa gọi đó là PASS chịu lỗi. G2 có ít nhất primary+backup thật để nghiệm thu FINAL/dedup; chạy lại test đầu cuối. G3 đủ ba server để nghiệm thu crash/candidate stale/rejoin. G4 ghép Bully với fencing/manifest, lỗi TCP/SQL và client restart. G5 hoàn thiện số liệu, đối chiếu nội dung học và video demo.

Không có chế độ một server âm thầm trả FINAL như cấu hình ba bản sao. Nếu làm dev mode riêng, phải gắn nhãn và không dùng kết quả đó cho nghiệm thu bản cơ sở.

H1 của V13 khóa hợp đồng thời gian/expiry/version/tra vé và bổ sung regression. H2 sửa quyền xử lý muộn/hash, không che lỗi storage. H3 triển khai migration, Domain/SQL, EXPIRE và replay/oracle. H4 tích hợp SDK/UI và vé sau restart. H5 kiểm thử tích hợp, dashboard và ba máy LAN, rồi mới đánh dấu từng ca V13 đạt. Huy giữ phần SQL/oracle; Gia Quân phần quyết định/coordinator; Đức An phần authority/recovery/TLS identity; Văn Khoa phần SDK/UI/transport. Một người làm thay nhiều vai vẫn giữ ranh giới hợp đồng của từng module.

## 22 Nguồn, đối chiếu nghiệp vụ và quy tắc dùng bằng chứng

### 22.1 Thứ tự ưu tiên và phạm vi học phần

Nguồn yêu cầu ưu tiên là [đề HTPT 26-27 do người học lựa chọn](<C:/Users/ADMIN/Downloads/Danh sach do an mon hoc HTPT 26-27.doc>) và bài giảng của ThS. Lê Ngọc Bảo: [ND7 — loại trừ tương hỗ, bầu cử](<C:/Users/ADMIN/Downloads/Noi dung 7 -  Loai tru tuong ho- giai thuat bau cu.pptx>), [ND11 — giao dịch và tương tranh](<C:/Users/ADMIN/Downloads/Noi dung 11 - quan tri giao dich va dieu khien tuong tranh.pptx>), [ND12 — phục hồi và chịu lỗi](<C:/Users/ADMIN/Downloads/Noi dung 12 - phuc hoi va chiu loi.pptx>) và [ND14 — nhất quán, nhân bản](<C:/Users/ADMIN/Downloads/Noi dung 14 - Nhát quan va nhan ban.pptx>). ND1, ND2, ND10, ND13 hỗ trợ kiến trúc, định danh/truyền thông, tiến trình/I/O và xác thực/quyền. Bài giảng Nguyễn Xuân Anh 2014 được dùng bổ trợ thuật ngữ ở các mục 2.3.3.1, 2.3.5.1, 2.6.5, 2.8.5.2; không thay nguồn yêu cầu của lớp.

Ma trận ở mục 2 là truy vết từ nội dung học sang hành vi và bằng chứng của đồ án. [Đề cương INT1405 công khai của PTIT](https://clc.ptit.edu.vn/wp-content/uploads/2023/02/DISTRIBUTED-SYSTEMS.pdf) chỉ hỗ trợ đối chiếu phạm vi. Không tự gán mã CLO, tỷ trọng điểm hoặc bảo đảm đáp ứng rubric của lớp khi chưa có đề cương/rubric đúng lớp và xác nhận của giảng viên. [Tanenbaum và van Steen, Distributed Systems bản 2](https://www.distributed-systems.net/index.php/books/ds2/) là nguồn học liệu nền, không yêu cầu nhóm thêm công nghệ.

Ba cơ chế trọng tâm vẫn là điều phối tập trung, Bully chọn ứng viên và primary-backup đồng bộ có phục hồi kiểm soát. TLS, pending, hash, dashboard và fault hook hỗ trợ triển khai/kiểm chứng những nội dung đó. Mỗi lựa chọn phải chỉ ra vấn đề giải quyết và oracle; không suy ra điểm số từ tên công nghệ hoặc số lượng module.

### 22.2 Nguồn nghiệp vụ chính thức và giới hạn mô phỏng

Các trang bên dưới được đối chiếu ngày 07/12/2026. Chính sách áp dụng theo nhà cung cấp, kênh bán, tuyến/suất và thời điểm; một số trang không công bố ngày cập nhật. Dẫn URL trực tiếp và ghi ngày truy cập khi chốt báo cáo. Chúng mô tả hành vi khách hàng thấy được, không công bố giao thức nhân bản hoặc cấu trúc dữ liệu nội bộ.

| Nguồn chính thức | Điều nguồn xác nhận | Cách dùng trong đồ án |
| --- | --- | --- |
| [DSVN — phương thức thanh toán](https://giavere.dsvn.vn/dsvn/quydinh/phuongthucthanhtoan) | Chọn hành trình/ngày/tàu/toa/ghế; có thời gian giữ; vé chưa thanh toán trực tuyến được giải phóng sau thời hạn 30 phút theo hướng dẫn | Dùng giải thích giữ chỗ khác mua thành công; thời hạn là chính sách của nguồn, không tự gán cho HELD của mô hình |
| [DSVN — điều kiện sử dụng](https://giavere.dsvn.vn/dsvn/quydinh/dieukiensudunghethong) | Đặt chỗ chưa được bảo đảm tới khi thanh toán thành công; phân biệt chấm dứt trước thanh toán với đổi/trả sau thanh toán | CANCEL của đồ án chỉ giải phóng giữ chỗ; không diễn giải là hoàn vé SOLD |
| [DSVN — hoàn trả, đổi vé](https://giavere.dsvn.vn/dsvn/quydinh/chinhsachhoantra) | Điều kiện, phí và hạn trả/đổi khác theo tuyến, loại vé và thời điểm | Cho thấy hoàn tiền là nghiệp vụ riêng; không nhập toàn bộ bảng phí vào bài một chuyến |
| [MoMo — cách mua vé xem phim](https://www.momo.vn/hoi-dap/cach-mua-ve-xem-phim) | Chọn phim/suất/ghế, kiểm tra và thanh toán; nhận mã vé sau giao dịch thành công, xem lại trong lịch sử | Đối chiếu thứ tự chọn chỗ, xác nhận và tra cứu; CONFIRM chỉ mô phỏng việc chốt bán |
| [MoMo — giao dịch vé đang chờ xử lý](https://www.momo.vn/hoi-dap/phai-lam-gi-khi-giao-dich-mua-ve-xe-phim-dang-cho-xu-ly) | Hướng dẫn chờ 5–15 phút, kiểm tra trạng thái và liên hệ hỗ trợ nếu chưa có mã vé | Minh họa chưa thấy kết quả không đồng nghĩa thất bại; không lấy khoảng chờ này làm timeout giao thức |
| [MoMo — đổi trả, hoàn hủy](https://www.momo.vn/hoi-dap/ve-xem-phim-co-duoc-doi-tra-hoan-huy-khong) | Trang trợ giúp hiện nêu vé xem phim qua kênh MoMo không hỗ trợ đổi trả/hoàn hủy | Chỉ là chính sách của kênh được dẫn; không khẳng định mọi rạp hoặc vé tàu cùng quy định |
| [MoMo — mã QR/Barcode](https://www.momo.vn/hoi-dap/ma-qr-barcode-khi-mua-ve-xem-phim-la-gi) | Mã vé dùng cho nhận/soát vé, có cách sử dụng theo rạp | TicketId của đồ án là định danh nội bộ; chưa có cổng soát vé hoặc chống dùng lại QR |

Quy định số hành khách/vé trên các trang hướng dẫn DSVN có khác nhau; tài liệu này không chốt một giới hạn giao dịch thực tế từ các trang đó. Không suy ra nhà cung cấp dùng Redis, SQL lock, Raft/Paxos, atomic transaction nhiều ghế hoặc đúng một cơ chế TTL backend chỉ từ giao diện đếm giờ.

Phạm vi được chủ động giản lược: TripId=1 và 10 ghế; OwnerId là quầy; mỗi command tác động một ghế; CONFIRM không trừ tiền thật; không có hành khách, nhiều đơn/nhiều vé trong một thanh toán, nhiều ngày/chặng tàu, nhiều phòng/suất phim, đổi vé/hoàn tiền hoặc kiểm vé đầu vào. Đây là giới hạn mô hình học phần, không phải kết luận hệ thống bán vé thực tế chỉ cần ba trạng thái. Mở rộng nghiệp vụ phải cập nhật bất biến, event/schema và recovery trước; không chèn tác động thanh toán ngoài hệ thống vào SQL Apply.

### 22.3 Nguồn kỹ thuật và phần được áp dụng

| Nguồn | Phần áp dụng có giới hạn |
| --- | --- |
| [Microsoft — transaction durability của SQL Server](https://learn.microsoft.com/en-us/sql/relational-databases/logs/control-transaction-durability?view=sql-server-ver16) | Chọn fully durable commit; log cục bộ bền vững không tự chứng minh đã có hai bản sao hoặc đã đủ FINAL |
| [Microsoft — SslClientAuthenticationOptions](https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslclientauthenticationoptions?view=net-10.0) | Dùng API TLS của nền tảng hiện có, kiểm tên/chứng thư và cấu hình xác thực; không thêm thư viện mật mã tự viết |
| [AWS — Making retries safe with idempotent APIs](https://aws.amazon.com/builders-library/making-retries-safe-with-idempotent-APIs/) và [Stripe — Idempotent requests](https://docs.stripe.com/api/idempotent_requests) | Ràng buộc caller, RequestId và nội dung; retry giữ identity và kiểm xung đột. Đồ án giữ log/result theo dataset, không sao chép thời hạn xóa key của dịch vụ khác |
| [Microsoft — Transactional Outbox](https://learn.microsoft.com/en-us/azure/architecture/databases/guide/transactional-out-box-cosmos) | Tham khảo nguyên tắc lưu thay đổi nghiệp vụ cùng sự kiện cần gửi. OperationLog/RequestResults nằm trong Apply; không thêm broker và không dùng eventual delivery thay ACK backup bền vững |
| [AWS — Timeouts, retries, and backoff with jitter](https://d1.awsstatic.com/builderslibrary/pdfs/timeouts-retries-and-backoff-with-jitter.pdf) và [etcd — Tuning](https://etcd.io/docs/v3.6/tuning/) | Tách connect/handshake/frame/request/replication timeout, giới hạn tài nguyên và backoff có jitter. Các giá trị mặc định của nhóm cần đo lại trên LAN; quy tắc Raft của etcd không chứng minh Bully |
| [Burrows — Chubby, mục 2.4](https://storage.googleapis.com/gweb-research2023-media/pubtools/4444.pdf) | Quyền cần được kiểm tại nơi thực thi; thiết kế vẫn cần fencing vật lý, manifest và authority gate của chính đồ án |
| [Herlihy và Wing — Linearizability, 1990](https://cs.brown.edu/people/mph/HerlihyW90/p463-herlihy.pdf) và [Maelstrom](https://github.com/jepsen-io/maelstrom) | Thuật ngữ lịch sử đúng và cách kiểm thử/gây lỗi; bộ kiểm tra hữu hạn trong repo không chứng minh mọi lịch thực thi, không thay TCP bằng giao thức Maelstrom |
| [Google SRE — Monitoring Distributed Systems](https://sre.google/sre-book/monitoring-distributed-systems/) | Quan sát latency, lưu lượng, lỗi và bão hòa; số liệu hỗ trợ ND10/ND12/ND14, không cấp quyền phục vụ |

[Phunguy65](https://github.com/Phunguy65/train-ticket-booking-system/blob/main/DEVELOPMENT.vi.md), [ohbriansung](https://github.com/ohbriansung/Distributed_Event_Purchase_System) và [RailSync Bologna](https://apice.unibo.it/bin/view/Courseproject/RailSync) chỉ là tham khảo công khai về tổ chức chương trình hoặc kịch bản acceptance. Không kế thừa tuyên bố chịu N-1 lỗi, không nhập Redis/Mongo/microservice hoặc dùng repo khác làm chứng cứ đồ án đã đạt. Báo cáo sinh viên, kể cả có tên giảng viên, không thay CLO/rubric. Các source bên ngoài chưa được nhóm build/test độc lập thì phải ghi đúng giới hạn đó.

### 22.4 Quy tắc truy vết và công bố kết quả

Mỗi khẳng định trong báo cáo thuộc một trong bốn loại: yêu cầu từ đề/bài giảng; lựa chọn thiết kế của nhóm; hành vi quan sát được ở code/build xác định; hoặc kết quả test có evidence. Không dùng một nguồn kinh doanh hay bài viết kỹ thuật để biến lựa chọn thiết kế thành tính năng đã tồn tại hoặc thành chứng minh tính đúng.

Bản đối chiếu triển khai lấy commit 76df9c6 làm baseline đã kiểm thử. Mỗi lượt nghiệm thu tiếp theo phải ghi source/SQL/binary manifest, dataset, topology thực, cấu hình deadline, ca gây lỗi và oracle theo mục 15, 20. Hash source hiện có không thay chứng cứ binary thực sự chạy; chênh lệch build, SQL/schema hoặc process identity phải được xử lý trước khi gộp kết quả.

PASS local, PASS SQL tích hợp, PASS kịch bản dashboard và PASS ba máy LAN được báo riêng với số ca thực chạy và giới hạn. Kết quả dự kiến, ca chưa chạy, test bị chặn và khoảng cách mã–thiết kế phải có nhãn rõ; không biến ba process hoặc ba địa chỉ loopback thành ba máy vật lý. Không đưa secret, profile riêng hoặc private key vào báo cáo/tệp evidence chia sẻ.

Khi nguồn web đổi chính sách hoặc có mâu thuẫn, lưu lại URL/ngày truy cập và phát biểu đúng phạm vi được xác nhận; không tự giải quyết bằng suy đoán backend. Tài liệu thiết kế mới chỉ thay đặc tả sau khi được chốt; mọi khoảng cách nêu trong mục 15 vẫn phải có thay đổi code và test riêng trước khi công bố đã nghiệm thu.

## 23 Bảng khóa quyết định để tránh code lệch

Trước khi viết module, cả nhóm dùng chung các quyết định sau: một dataset; ba member cố định; một writer; một mutation chưa Stable; event bất biến; Apply transaction nguyên tử; ACK sau durable commit; đủ primary+backup mới FINAL; không đọc trạng thái chưa Stable; retry cùng RequestId; không tự promote; inspect hai survivor; manifest một RunId; node cũ RECOVERING; prefix conflict thì dừng.

Mọi đề xuất đổi một quyết định trên phải cập nhật thiết kế, hợp đồng và test liên quan trước khi merge. Không trộn REPLICATE_PREPARE/COMMIT của V11 với APPEND_APPLY của V13. Không sửa enum/protocol ở riêng một module. V13 là đặc tả để triển khai; mức nghiệm thu cuối cùng dựa trên code và bằng chứng chạy đúng các điều kiện đã nêu.

Khóa bổ sung: hạn tạo tại primary, CONFIRM quyết định trong transaction, EXPIRE nội bộ và có identity bền vững, không gia hạn khi retry, không cho client đếm ngược tự giải phóng ghế, không thu hồi SOLD, tra vé theo owner từ Stable snapshot, bảo toàn log/pending lịch sử và dừng khi version không tương thích. Thanh toán mô phỏng không tạo một trạng thái tiền đã trừ giả hoặc thay kết quả SQL bằng màu xanh trên UI.

## 24 Trình tự nâng cấp và chạy demo 60 giây

1. Xác minh cùng branch/build V13 và đủ ba máy, NodeId/DatasetId không đổi. Ghi commit/hash binary/schema; kiểm IP/SAN/pin/chứng thư còn hạn và đồng bộ giờ UTC.
2. Chốt pending đang có, sao lưu database và bằng chứng từng máy; dừng Host cũ. Nếu có manifest active, hoàn tất bằng phiên bản cũ phù hợp trước migration.
3. Explicit init/migrate trên chính máy chứa database. Cùng NodeId/DatasetId; không DELETE/DROP/reset. Công cụ kiểm version/checksum/schema và nâng trong transaction, dữ liệu legacy nhận expiry null.
4. Khởi động Host bản mới ở RECOVERING, kiểm SQL/schema3; chạy recovery mới phù hợp lịch sử, đối chiếu prefix/hash/digest và readback trước activation. Không dùng Bootstrap seed cho database đã có giao dịch.
5. Mở client đúng quầy, resolve pending với ID cũ và tra lại mã vé đã bán. HOLD mới phải thấy hạn 60 giây; CANCEL/CONFIRM theo owner. Để một hold hết hạn rồi chờ primary công bố EXPIRED/AVAILABLE; vé SOLD trước đó phải nguyên vẹn.
6. Kiểm ba replica cùng mốc/hash/digest khi đã hội tụ, oracle đúng, không vé trùng. Khi thử tắt primary: thực hiện fencing, bầu ứng viên và recovery có kiểm soát, không cấp quyền ghi chỉ từ timeout.
7. Nếu bước nào lỗi thì giữ đóng, ghi BLOCKED cùng node/log/checkpoint; không sửa RequestId hoặc reset data để vượt lỗi. Kết quả local trước đó không thay cho nghiệm thu ba máy này.

## 25 Kết luận triển khai và giới hạn còn lại

V13 giữ ba cơ chế chính phù hợp phạm vi môn học: điều phối tập trung, Bully chọn ứng viên, primary-backup đồng bộ. SQL transaction là nguyên tử cục bộ; ACK primary và ít nhất một backup không được gọi là 2PC/all-three atomic commit. TLS, expiry, hash, RequestId và công cụ test hỗ trợ kiến trúc, không phải các thuật toán phân tán thứ tư để tăng số lượng.

| Nội dung | Trạng thái và cách đánh giá |
| --- | --- |
| Completion cũ phá Maintenance | Sửa bằng generation stamp từ enqueue đến admission/publish, guarded background probes; có regression giữ context và lỗi storage thật |
| SQL startup timeout | Probe read-only retry bounded; không retry mutation; negative tests kiểm đúng reason, demo báo node/exit/readiness |
| Hiển thị/tra TicketId | SQL owner-filtered join → Host/SDK → MainForm full ID/copy; đọc lại từ server khi client mới |
| Giữ 60 giây | SQL metadata bền vững, event2 DecisionUtc, worker nội bộ và replication; timer UI không tự giải phóng |
| Lịch sử schema2/event1 | Migration3/version-aware replay/digest giữ bytes/hash/result/authority; legacy holds null, completed manifests không mất |
| Đối chiếu thực tế | Giữ → xác nhận mua mô phỏng → cấp/tra mã vé; hủy giữ tách khỏi hoàn vé; UNKNOWN tra lại cùng identity |
| Hardening sau review 10/12/2026 | Client LOGIN/idle/frame và admission, DPAPI/transfer mã hóa, manifest SQL/DLL và read lease đã triển khai; có regression local, vẫn cần nghiệm thu LAN vật lý |
| Nghiệm thu còn phải làm | Ba laptop thật sau nâng cấp có backup; kiểm firewall, SAN/pin/IP, clock và các lỗi vật lý |

Phạm vi đã rút gọn có chủ đích: chưa giá vé/khuyến mãi/hành khách, giỏ nhiều vé nguyên tử, nhiều chuyến/chặng, gateway thanh toán thật, refund hay QR/check-in. Không quảng cáo hệ thống tương đương toàn bộ MoMo/Đường sắt hoặc bảo đảm điểm số. Bám bài giảng và evidence hiện có; CLO/rubric đúng lớp cần đề cương chính thức để đối chiếu mã số/tỷ trọng.
