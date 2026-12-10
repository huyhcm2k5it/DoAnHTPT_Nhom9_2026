# Rà soát giao diện, luồng LAN và bán vé — 10/12/2026

Phạm vi: nhánh `codex/lan-stable-release`, tiếp nối bản nền `2ea6670`. Các thay đổi trong đợt này được lưu cục bộ; chưa push, chưa tạo PR. Không thay schema SQL, thuật toán bầu chọn, điều kiện cấp quyền Primary hay thời gian giữ ghế 60 giây.

## Kết quả và giới hạn

| Kiểm tra | Kết quả đã thu |
| --- | --- |
| Solution Release và hai chương trình kiểm thử giao diện | Build thành công; không warning/error ở lượt build thành công cuối |
| Smoke và thư mục unit theo danh sách chính thức | 12 suite PASS; Demo chạy lại sau thay đổi cuối: 105 checks PASS |
| Dashboard qua ba Agent, TCP/TLS và SQL thật | 33 checks PASS: theo dõi, mất liên lạc, failover, giữ deadline, phục hồi, mở quầy, T17 và hủy T29 |
| Quầy WinForms thật | 46 checks PASS: nút giữ/hủy/mua, đầy đủ mã vé, mở lại quầy đọc vé, hết hạn 60 giây, đối chiếu SQL ba bản sao |
| Tranh ghế / tranh xác nhận-hủy / bán hết vé | 30 checks PASS; một chủ thắng giữ ghế, đúng một chuyển trạng thái cuối, 10 ghế bán tương ứng 10 vé khác nhau |
| Kiểm tra tập trung sau sửa nhãn dừng | 14 checks PASS; Agent không đổi ca khi quầy cũ còn sống, mở/đóng quầy đúng máy, ba thẻ OFFLINE và bước bán vé ĐÃ DỪNG |
| Windows PowerShell 5.1 | Năm script parse được; IP hợp lệ được nhận; wildcard, trùng IP, IP không thuộc máy, cổng bị chiếm bị từ chối |

**Tất cả các kiểm thử trên chạy trong một laptop, ba tiến trình Host/Agent và các database fixture riêng trên cùng SQL instance. Chưa phải nghiệm thu ba laptop vật lý.** Không suy rộng kết quả thành toàn bộ 36 ca hay toàn bộ tổ hợp lỗi mạng. Không thử thanh toán thật. Chưa kiểm thử giao diện ở mọi mức DPI/độ phân giải.

## Giao diện và thao tác mới

- Quầy dùng bố cục xanh đậm/xanh ngọc, sơ đồ 10 ghế, nút có trạng thái hover/focus/disabled, đầy đủ mã vé và nút sao chép. Chữ phân biệt giữ ghế, hủy giữ, xác nhận mua mô phỏng và yêu cầu chưa rõ kết quả.
- Dashboard có thẻ S1/S2/S3: phản hồi Host, vai trò phục vụ, SQL, Epoch, Log/Stable/Lag và Agent. Không suy luận chết server chỉ từ timeout; đánh dấu số liệu cũ. OFFLINE/ĐÃ DỪNG chỉ hiển thị khi Agent đã xác nhận dừng tiến trình do phiên sở hữu.
- Nút **Bán vé thủ công** chuẩn bị phiên riêng. **Mở bán vé** vẫn yêu cầu xác nhận bootstrap. **Mở quầy bán vé** mở C1/C2/C3 qua Agent trên laptop tương ứng; không tự đăng nhập hay tự báo PASS.
- Run-S3 nạp đúng controller, chọn tab LAN, chờ ba Agent. Kiểm tra phiên, manifest và bảng IP/cổng/pin trước chuẩn bị SQL. Kiểm tra đầu vào chạy trước bước build tốn thời gian.
- Khi đổi IP trong phiên dùng tên TLS cố định, giữ nguyên pin/chứng chỉ/dataset. Gói cũ chỉ có SAN IP cần tạo lại một lần; vẫn kiểm hạn chứng chỉ. Bộ chạy khác commit hoặc khác hash vẫn bị chặn.

## Những lỗi đã xử lý trong lượt review

1. Nút quầy bị cắt ở cửa sổ nhỏ: tăng chiều cao hàng và kiểm tra biên nút bằng form thật.
2. Trạng thái ONLINE và bước ĐANG MỞ còn lưu sau dừng phiên: cập nhật ngay sau xác minh cleanup; không giữ số liệu sang ca mới.
3. Đổi ca khi Host đã crash nhưng client cũ còn sống: Agent chặn, giữ nguyên phiên đến khi client được đóng.
4. Kiểm tra replication quá sớm sau FINAL: đợi có giới hạn cả ba bản sao; phát hiện sự kiện/kết quả trùng vẫn thất bại ngay.
5. Bảng IP không khớp giữa Agent/controller và cổng bị chiếm: báo sớm, không chuẩn bị SQL trên cấu hình sai.

Hai lỗi riêng của chương trình kiểm thử cục bộ cũng đã được sửa: dùng hash biên nhận fencing thay đường dẫn dài, và đọc ReservationId định dạng N bằng Guid.Parse. Không nới điều kiện fencing hay thay dữ liệu nghiệp vụ để làm test PASS.

## Bằng chứng cục bộ

Thư mục `.tools/lan-review-20261210-203912` của worktree chứa log, snapshot SQL và báo cáo JSON:

- `dashboard-state-final/audit.json`, `lan-ui/lan-ui-smoke.json` bên trong thư mục đó.
- `booking-state-final/report.json` và ảnh các bước quầy.
- `races-final/live-booking-races.json`, `race-sql-final.json`, `sellout-sql-final.json`.
- `manual-label-final/audit.json` và ảnh sau dừng phiên.

Giữ cả các lần FAIL trước khi sửa để truy vết. Các gói fixture, khóa, mật khẩu và log thô nằm ngoài Git, có ACL riêng. Chương trình kiểm thử UI dùng handler thật và DrawToBitmap của ứng dụng. Riêng assertion ưu tiên thông báo UNKNOWN là kiểm tra trình bày bằng trạng thái chèn trong bộ nhớ, không phải ca mất mạng nghiệp vụ; ca tranh chấp/failover dùng RPC và SQL thật.

## Nghiệm thu còn lại trên ba laptop

Sau khi nhóm cho phép chia sẻ bản mới: cả ba máy lấy đúng commit; S3 tạo một phiên bằng bản chạy sạch, gửi đúng gói S1/S2. Mỗi laptop mở Run đúng vai, nhập cùng bảng ba IP. Kiểm tra Agent, mở bán, thao tác ở ba quầy, ngắt/mở lại một Host và đối soát theo runbook. Wi-Fi/firewall, tài khoản Windows tương tác, SQL và quyền mạng vẫn phải được kiểm tra thực tế. Không thể cam kết chỉ đổi IP sẽ khắc phục mọi lỗi môi trường.

Hướng dẫn thao tác: [LAN_QUICKSTART](../operations/LAN_QUICKSTART.md). Bằng chứng build tái lập trước đợt này: [LAN_STABLE_IP_REVIEW](LAN_STABLE_IP_REVIEW.md).
