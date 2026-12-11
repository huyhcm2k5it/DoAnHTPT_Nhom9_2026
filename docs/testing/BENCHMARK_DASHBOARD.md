# Đo hiệu năng trong Dashboard

Tab LAN → Hiệu năng là công cụ kiểm thử, không thay đổi nghiệp vụ hay thuật toán phân tán. Không coi benchmark hoàn tất là chứng nhận hiệu năng PASS.

## Cách dùng trên ba laptop

1. Ba máy dùng cùng bản chạy, đúng gói của phiên, nhập cùng bảng IP. S1/S2 giữ Agent; S3 mở Agent và Dashboard. SQL SQLEXPRESS chạy local từng máy.
2. Ở Cụm & kiểm thử, kết nối đủ ba Agent. Sang Hiệu năng, chọn Chuẩn bị bài đo và xác nhận bootstrap. Thao tác dừng ca trước và tạo ca SQL riêng, không xóa dữ liệu cũ.
3. Đọc danh sách ghế: chọn 1 hoặc 3 quầy, 1–500 yêu cầu/quầy (mặc định 100). Ba quầy tranh một ghế: đúng ba tài khoản A/B/C, mỗi quầy gửi một HOLD. Chạy thử 10–20 mẫu trước để kiểm tra môi trường, rồi mới tăng số mẫu.
4. Bắt đầu đo. Worker SDK chạy ở chính laptop tương ứng, không gửi cả ba quầy từ Dashboard. Mỗi worker đọc khởi động qua TLS trước khi READY; bộ điều phối gửi GO sau khi tất cả sẵn sàng. GO không phải đồng bộ thời điểm tuyệt đối giữa laptop.
5. Không mở quầy bán tay hoặc thực hiện test gây lỗi trong lúc đo. UI chặn thao tác cùng phiên. Đọc phải giữ nguyên seed; tranh ghế phải có một OK_HELD và hai SEAT_BUSY, đối chiếu dữ liệu SQL cả ba node không Rejoin để sửa kết quả.
6. Hoàn tất: xuất JSON/CSV/HTML. Muốn đo bài tiếp theo, chuẩn bị ca mới. Dừng đo giữ mẫu từng phần, dừng worker; server của ca vẫn chạy. Dừng ca ở tab Cụm mới dừng server.

## Ý nghĩa số liệu

- Stopwatch tại mỗi worker đo từ lúc gọi SDK tới phản hồi. Có cả định tuyến/kết nối lại nếu SDK thực hiện trong lượt gọi. Không tính khởi tạo SQL, lượt đọc khởi động, polling của Dashboard, đối chiếu SQL cuối hay vẽ UI.
- Trung vị: giá trị giữa, hoặc trung bình hai giá trị giữa khi số mẫu chẵn. p95: nearest-rank ceil(0.95*N). Thống kê bao gồm mọi mẫu đã ghi (cả lỗi/UNKNOWN), không âm thầm lọc lỗi làm số đẹp.
- Thông lượng quan sát: số mẫu ghi được chia khoảng thời gian bộ điều phối từ phát GO tới quan sát DONE; gồm độ trễ phát GO/polling. Đây không phải thông lượng tối đa của hệ thống.
- Hợp lệ gồm phản hồi FINAL bị từ chối đúng nghiệp vụ; SEAT_BUSY không phải lỗi hệ thống. UNKNOWN giữ nguyên RequestId/pending, không tự tạo lệnh mới.
- Tranh ghế chỉ có ba mẫu: dùng để minh chứng tương tranh và độ trễ lần thử, không dùng p95 đó kết luận năng lực phục vụ hàng nghìn khách.
- Biểu đồ dùng thời gian tương đối tại mỗi quầy, không trừ giờ hai laptop chưa đồng bộ. Các đường không chứng minh đồng thời tuyệt đối.
- Mất worker/mạng, lệch phiên, SQL không khớp hoặc chưa dừng sạch: BLOCKED/FAIL. Dừng chủ động: CANCELLED, dữ liệu chưa đầy đủ. Không có nút đổi kết quả thành PASS.

## Bằng chứng

Controller giữ benchmarks/<RunId>/report.json, samples.csv, report.html, sql-before.json, sql-after.json trong thư mục ca. Worker giữ mẫu và pending trong benchmarks/<RunId>/workers/sN của node. Khóa/mật khẩu không nằm trong báo cáo xuất.

Mỗi ca có database riêng trên từng laptop. Không xóa database đang dùng để chạy lại bài đo. Các số đo cùng máy phải ghi rõ cùng máy, không thay thế nghiệm thu Wi-Fi/LAN ba laptop.
## Ranh giới giữa kiểm thử lỗi và đo hiệu năng

Mười ca fault scenario kiểm chứng tính đúng; benchmark đo độ trễ qua SDK trên cụm khỏe. Không chạy hai nhóm cùng một ca dữ liệu. Khởi tạo SQL, bootstrap, Rejoin và xuất báo cáo có thời gian riêng, không tính vào latency mỗi yêu cầu.

T11 cố tình chặn ACK của S1 và APPEND tới S2. FINAL chỉ yêu cầu Primary cùng một Backup đã lưu bền; vì vậy S2 có thể còn chậm dù kết quả FINAL hợp lệ. Kịch bản ghi SQL trước/sau, kiểm tra S1/S3 giữ đúng kết quả gốc, rồi chạy bước “Bắt kịp Backup S2 bị chặn riêng” nếu cần. Đây là bước phục hồi hiển thị công khai của ca gây lỗi. Bước đối chiếu cuối chung của mười ca chỉ đọc, không tự Rejoin để làm kết quả trở thành PASS.

Trường hợp CANCELLED/BLOCKED không được dùng làm báo cáo benchmark hoàn chỉnh. Mẫu đã có vẫn được lưu để điều tra; muốn đo lại phải chuẩn bị ca mới. Nếu bộ đo không dừng được worker, dashboard báo chưa xác minh dừng, không báo thành công giả.

Lần đầu nâng lên bản có benchmark, S3 tạo bộ phiên LAN mới để gói S1 có quầy A, S2 có quầy B, S3 có quầy C. Gói cũ chỉ phục vụ worker C sẽ bị chặn với thông báo rõ; không nhập chung tài khoản C cho cả ba quầy để làm ca tương tranh. Sau khi cài bộ mới, đổi IP vẫn giữ nguyên tài khoản/chứng chỉ của phiên.
