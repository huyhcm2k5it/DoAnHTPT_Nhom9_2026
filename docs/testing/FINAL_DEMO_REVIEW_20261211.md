# Chốt kiểm thử dashboard và nghiệp vụ — 11/12/2026

## Kết luận và phạm vi

Các ca dưới đây đạt sau khi sửa lỗi phát hiện. Có thể chuyển bản này sang nghiệm thu ba laptop thật. Chưa phải chứng nhận ba máy vật lý: SQL/TLS, Agent, Host, Worker chạy thật nhưng cùng laptop/cùng SQL instance; bộ LAN dùng ba IP loopback và ba thư mục node độc lập. Không bảo đảm tuyệt đối hết lỗi mạng, firewall, Wi-Fi isolation hay cấu hình máy khác.

Giữ nghiệp vụ mô phỏng thanh toán và hạn giữ ghế 60 giây. Benchmark chỉ đọc ghế, ba quầy tranh một ghế, hiển thị số liệu và xuất báo cáo.

## Những thay đổi đã kiểm tra

- Số “Chờ” trên quầy lấy từ pending hiện còn, không dùng bộ đếm UNKNOWN lũy kế.
- T07 đối chiếu mỗi phản hồi FINAL gửi trùng với kết quả lưu bền.
- Đối chiếu cuối mười ca chỉ đọc SQL, không tự Rejoin làm che lỗi.
- T11 ghi rõ bước bắt kịp S2 bị chặn riêng nếu cần, có SQL trước/sau; FINAL chỉ cần Primary và một Backup lưu bền.
- Chuẩn bị ba node song song trong từng giai đoạn, sau khi kiểm tra đầy đủ ba Agent; báo cáo ghi thời gian từng bước.
- Định danh tiến trình Windows dùng QueryFullProcessImageName theo handle. Khắc phục MainModule trả ntdll.dll lúc loader khởi động; vẫn kiểm tra PID, thời điểm khởi động và executable trước khi dừng.
- Tab Hiệu năng dùng Worker SDK/TCP/TLS và đối chiếu SQL thật. Hủy/lỗi giữ bằng chứng dở dang, không báo hoàn tất giả.
- Snapshot benchmark ghi thay thế nguyên tử, xử lý tranh chấp file ngắn hạn có giới hạn, không retry lệnh nghiệp vụ.
- Gói node có tài khoản quầy tương ứng A/B/C; giữ C cho worker phục hồi đã có, không đưa khóa operator sang node.

## Kết quả thực thi

| Kiểm tra | Kết quả | Bằng chứng |
| --- | --- | --- |
| Build Release | 0 lỗi, 0 cảnh báo | .review/benchmark-build10.log |
| Smoke và 11 bộ unit | Đạt trong đợt này; Demo cập nhật đạt 117 checks | .review/benchmark-*.log; benchmark-unit-final.log |
| Khởi động/dừng tiến trình | 40 vòng dừng đồng thời đạt | De6.Demo.Tests --process-identity |
| Cú pháp PowerShell | 18 script đạt | Parser kiểm tra, không khởi động server người dùng |
| Mười ca LAN protocol | T07/T08/T10/T11/T16/T17/T18/T20/T22/T29 đạt; 134 kiểm tra; dừng sạch từng ca | .tools/benchmark-final-lan/b7399cb9ad87/controller/lan-verification.json |
| Benchmark tranh ghế | 1 OK_HELD, 2 SEAT_BUSY; SQL khớp, worker dừng | .tools/benchmark-lan-ui-final2/0a09dfd3a7b7/controller/lan-verification.json |
| Hủy benchmark | CANCELLED, giữ 12 mẫu; chưa xác minh SQL; worker dừng, Host giữ chạy | Cùng phiên benchmark trên |
| UI benchmark thật | 300/300 lượt đọc, SQL đạt, 0 lỗi/UNKNOWN; 7 kiểm tra UI | controller/benchmark-ui/benchmark-ui-smoke.json trong phiên trên |
| T29 chờ 65 giây | UNKNOWN, giữ RequestId/kết quả gốc, không nhân đôi HOLD | .tools/benchmark-recovery-final/four-fix-regressions-20261211-014652.json |
| Resume phục hồi bị ngắt | Đúng request/checkpoint, không chạy lại bước đã hoàn thành | Cùng báo cáo recovery trên |
| Hủy phục hồi | Dừng dưới 10 giây, giữ checkpoint, không PASS giả; hết listener thuộc ca | Cùng báo cáo recovery trên |
| T10 timeout chạy lại | Đạt: timeout test 10 giây, cố ý chờ 12 giây, giữ RequestId | .tools/benchmark-timeout-final/four-fix-regressions-20261211-014816.json |
| Nghiệp vụ qua TLS | 32 kiểm tra đạt: tranh ghế, NOT_OWNER, hủy giữ, mua/hủy đồng thời, bán hết 10 ghế | .tools/booking-final-review/live-booking-races.json |
| Giữ ghế khi đổi Primary | 14 kiểm tra đạt: deadline giữ nguyên, retry cùng vé, EXPIRE đúng một lần, SQL khớp | .tools/hold-final-review/; .review/hold-final-review.log |

Đường dẫn .tools/ thuộc worktree lan-stable-release; .review/ thuộc checkout Downloads/DoAnHTPT_Nhom9_2026. Bằng chứng chưa tải lên GitHub. Không phát tán profile, secrets hay PFX cùng báo cáo.

Số đo minh họa 300 lượt đọc cùng laptop: trung vị 114,3 ms, p95 1.894,6 ms, thông lượng quan sát 6,13 yêu cầu/giây, khoảng GO đến quan sát DONE 48,95 giây. Có độ trễ đuôi rõ; đây không phải cam kết tốc độ ba laptop hoặc ngưỡng PASS hiệu năng.

## Các lỗi đã phát hiện và kiểm tra lại

Lượt đầu có T11 chưa bắt kịp S2 và lỗi nhận diện tiến trình khi dừng sau T22; đã sửa và chạy lại đủ mười ca đạt. Snapshot đồng thời ban đầu lỗi chia sẻ file; sau sửa, unit và benchmark LAN đạt. Gói node ban đầu thiếu A/B, đã sửa và chạy lại thành công. T10 hồi quy đặt 1 giây chưa tới hook; chỉ sửa thời lượng harness để chờ thực sự vượt deadline sau khi hook chạm, không sửa timeout ứng dụng. Báo cáo thất bại vẫn được giữ, không ghi đè thành PASS.

## Điều kiện bàn giao cho ba laptop

1. Bản kiểm thử được ghi nhận trên worktree trước khi commit và mở PR. Run-S* lấy bản Git đã commit; sau khi PR được tích hợp, cả nhóm phải lấy cùng bản đã thống nhất trước khi phát phiên mới.
2. Khi phát bản thống nhất, ba máy dùng cùng commit và SDK 10.0.404. S3 tạo bộ phiên mới một lần bằng bản có benchmark để S1/S2 có đúng tài khoản quầy; gửi đúng gói từng máy và mật khẩu bàn giao riêng.
3. Cả ba nhập cùng bảng IP S1/S2/S3; mạng cho phép TCP 9200/9001/9100. SQL SQLEXPRESS chạy local từng máy. Dừng ca và Agent cũ trước khi đổi IP.
4. S3 kết nối đủ ba Agent, chuẩn bị ca, xác nhận bootstrap; kiểm tra một PrimaryReady, hai BackupReady và SQL khỏe. Phải xác minh trên mạng thật.
5. Demo nghiệp vụ trước rồi ca lỗi. Benchmark tùy chọn, không chạy cùng bán vé tay trong một ca.
6. UNKNOWN giữ nguyên RequestId để tra kết quả. Không cấp Primary bằng tay hoặc xóa dữ liệu để biến test lỗi thành PASS.

Hướng dẫn: [benchmark](BENCHMARK_DASHBOARD.md), [chạy ba laptop](../operations/LAN_QUICKSTART.md).
