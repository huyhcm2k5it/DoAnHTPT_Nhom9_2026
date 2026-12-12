# Hướng dẫn 5 ca thao tác tay

Bộ demo chính thức gồm đúng **5 ca tay T01/T02/T03/T04/T05** và **10 ca Dashboard** trong [ma trận](TEST_MATRIX.md). Tài liệu này hướng dẫn năm ca tay, không thêm mã test. T05 bán hết 10 ghế tương ứng với mã kỹ thuật T09 trong dữ liệu cũ.

## Chuẩn bị chung

1. Chạy ba Agent theo [LAN_QUICKSTART](../operations/LAN_QUICKSTART.md), kết nối đủ S1/S2/S3 trên Dashboard.
2. Chọn **Bán vé thủ công**. Dashboard chuẩn bị ba Host và DB riêng, chưa cấp quyền bán vé.
3. Kiểm tra DatasetId/NodeId/SQL, bấm **Mở bán vé**, đọc và xác nhận bootstrap. Chờ S3 PRIMARYREADY, S1/S2 BACKUPREADY và SQL khỏe.
4. Dùng **Tài khoản quầy** để lấy thông tin đúng phiên. **Mở quầy bán vé** mở C1/A, C2/B, C3/C trên laptop tương ứng. Máy thứ tư có thể chạy quầy độc lập **C4/D** bằng mục **Xuất gói C4 / D cho máy thứ tư** (phiên mới đã có D); vẫn hỗ trợ xuất C2/B của quầy hiện có. Xuất đúng gói ca đang chạy, mỗi process dùng pending store riêng. Xem [bàn giao C4](../operations/CLIENT_C4.md). T02 chính thức giữ ba quầy như dưới đây; kiểm tra thêm bốn quầy là phép bổ trợ, không thêm mã ca demo.
5. Thu ảnh giao diện, log và SQL đọc bằng [mẫu record](TEST_RECORD_TEMPLATE.md). Chỉ thao tác trên ca thủ công, không gửi thêm lệnh vào ca Dashboard đang tự động gây lỗi.

Thực hiện từng ca trên bộ dữ liệu phù hợp. Khi cần 10 ghế trống cho lượt mới, dừng ca rồi chuẩn bị một ca thủ công mới; DB cũ được giữ lại. Ghế HELD có hạn 60 giây nên T02/T03/T04 cần hoàn thành thao tác trước hạn để không lẫn với expiry.

## T01 — Bootstrap và kiểm tra dataset ba node

- **Thao tác:** bắt đầu từ bước chuẩn bị chung, ghi trạng thái ba Host trước bootstrap, xác nhận mở bán rồi ghi trạng thái sau.
- **Cần thấy:** trước bootstrap, Host RECOVERING chưa phục vụ; sau bootstrap hợp lệ, một Primary và hai Backup sẵn sàng. Ba DB có cùng DatasetId, NodeId riêng 1/2/3, 10 ghế AVAILABLE và chưa có vé.
- **Bằng chứng:** SQL seed/NodeState và log bootstrap trên ba máy; ghi đúng DB của ca. Dữ liệu sai identity phải bị từ chối, không được sửa DatasetId hoặc reset DB đang có để ép qua.
- **Giải thích:** khởi động tiến trình hoặc Agent READY chưa đủ quyền bán vé; quyền phục vụ chỉ mở sau đối soát/activation.

## T02 — Ba quầy giữ cùng một ghế

- **Thao tác:** ba quầy cùng tải sơ đồ trống, chọn cùng ghế, ví dụ ghế 3. Đếm chung rồi cùng bấm **Giữ ghế**; ghi cả ba kết quả.
- **Cần thấy:** đúng một OK_HELD; hai quầy còn lại nhận ghế bận. Chỉ quầy thắng được tiếp tục mua/hủy lượt giữ đó.
- **Bằng chứng:** kết quả ba quầy và SQL sau hội tụ: một reservation đang giữ ghế, không có hai lượt HELD cho cùng ghế. Các yêu cầu bị từ chối có thể vẫn có event/result riêng; không yêu cầu tổng log chỉ một hàng.
- **Giải thích:** coordinator tuần tự hóa quyết định trên trạng thái Stable, tránh hai quầy cùng chiếm ghế.

## T03 — Giữ ghế rồi xác nhận mua

- **Thao tác:** một quầy giữ ghế trống, ghi ReservationId và xác nhận mua trước khi hết 60 giây. Xem mục vé/lượt giữ; refresh hai quầy còn lại.
- **Cần thấy:** OK_SOLD với TicketId; ghế SOLD, reservation CONFIRMED. Mã vé tra từ server khớp mã đã phát hành.
- **Bằng chứng:** phản hồi FINAL và cùng TicketId trong SQL; mỗi ghế đúng một ticket; ba replica hội tụ cùng lịch sử/digest.
- **Giải thích:** CONFIRM mô phỏng chốt mua, không chuyển tiền thật. Chỉ hiển thị thành công khi có FINAL hợp lệ.

## T04 — Giữ, hủy rồi giữ lại

- **Thao tác:** A giữ một ghế trống rồi **Hủy giữ**. Chờ trạng thái AVAILABLE được server công bố, B refresh và giữ ghế đó.
- **Cần thấy:** lượt của A CANCELLED; B nhận OK_HELD với ReservationId mới. Chưa có vé vì chưa CONFIRM.
- **Bằng chứng:** lịch sử hai reservation và trạng thái ghế sau hội tụ. Giữ lại là một yêu cầu mới hợp lệ, không sửa/reuse RequestId của lượt cũ.
- **Giải thích:** hủy lượt giữ giải phóng ghế nhưng vẫn giữ lịch sử; vé SOLD không thuộc thao tác hủy này.

## T05 — Bán đủ 10 ghế và kiểm tra yêu cầu dư

- **Thao tác:** chạy cuối phần nghiệp vụ, bắt đầu bằng ca thủ công mới có 10 ghế trống. Phân chia ghế cho các quầy; lần lượt HOLD rồi CONFIRM từng ghế trước hạn. Khi đủ 10 ghế SOLD, thử chọn/giữ lại một ghế đã bán.
- **Cần thấy:** toàn bộ ghế SOLD; không tạo thêm lượt mua cho ghế SOLD. Giao diện khóa thao tác không hợp lệ; nếu có yêu cầu đến server thì server cũng phải từ chối.
- **Bằng chứng:** SQL đúng 10 ticket và 10 ghế SOLD, mỗi ghế một vé; ghi ảnh ba quầy và kết quả đồng bộ.
- **Giải thích:** giới hạn 10 vé thuộc chuyến 1 cố định của đồ án. Không reset/xóa dữ liệu giữa T05 để tạo cảm giác bán vượt 10 vé hợp lệ.

## Ghi kết luận và chuyển ca

Chế độ thủ công không tự chấm PASS. Người chạy ghi từng mã, thao tác, quan sát và đường dẫn record; reviewer xác nhận theo ma trận. UNKNOWN, SQL lỗi hoặc thiếu bằng chứng chưa được coi là thành công. Dừng ca trước khi chuyển sang một trong 10 ca Dashboard; giữ log và DB cũ để đối chiếu.
