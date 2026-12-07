# Rà luồng V13 và màn giám sát — 07/12/2026

Mốc trước lượt rà: `c0d3799acce36ca6826825b5dd8b5475adb76a45`, nhánh `codex/de6-v13-booking-fixes`, [PR #18 vào develop](https://github.com/huyhcm2k5it/DoAnHTPT_Nhom9_2026/pull/18). Thiết kế vẫn là [V13](../De6_Thiet_Ke_Trien_Khai_V13.md); ba cơ chế chính không đổi. [Summary và bằng chứng đã lọc](evidence/v13-followup/summary.json) ghi riêng từng lượt chạy.

## Kết quả và phạm vi

| Nhóm | Kết quả quan sát được | Giới hạn |
| --- | --- | --- |
| Build Release | PASS, 0 warning/error | .NET SDK 10.0.404, Windows |
| Smoke/unit | 12/12 harness PASS; Domain 211/211, K6 44/44, Control 28/28 | Có fake clock/I/O trong unit; không phải số ca T-matrix |
| TCP/TLS | Framing 30/30, K2 TLS 4/4; peer/operator identity còn được kiểm qua SQL/Agent | Loopback, không đo Wi-Fi hay packet loss vật lý |
| SQL | Full integration, migration và expiry races PASS | Database fixture mới, cùng SQL instance; không nâng DB LAN |
| Dashboard Local thật | PASS 8 kiểm tra | T10 chạy đến đối chiếu SQL; hủy T29 khi recovery đang pause |
| Dashboard LAN thật | PASS 8 kiểm tra | Ba Agent trên ba IP loopback; T17, polling và hủy recovery |
| Monitor và HOLD qua failover | PASS 21 kiểm tra kết hợp trong helper UI | Profile monitor fixture được gắn vào control để gọi Poll/Shutdown; không gọi Connect của cụm thật |
| Ba quầy tranh cùng ghế | PASS qua TCP/TLS/SQL thật | Một OK_HELD, hai SEAT_BUSY; quầy khác không xác nhận được reservation của người thắng |
| CONFIRM/CANCEL tranh nhau | PASS | Chỉ một chuyển trạng thái cuối hợp lệ; ba SQL có cùng lịch sử và oracle |
| Bán hết chuyến | PASS, đúng 10 ghế SOLD và 10 TicketId khác nhau trên cả ba replica | Chạy cuối trên cùng dataset kiểm thử, giữ nguyên lịch sử trước đó; yêu cầu tiếp bị ALREADY_SOLD |
| Đổi Primary khi HOLD còn hạn | PASS trong helper LAN và regression CLI mới | S3 thực sự dừng; Bully chọn S2, operator recovery; deadline/expiry identity không đổi; chỉ một expiry |
| Bốn regression phục hồi | 4/4 PASS | Pause 65 giây, transport timeout, tiếp tục đúng Rejoin/checkpoint, hủy và dừng process sở hữu |
| MainForm bán vé thật | PASS 45 kiểm tra | Giữ/hủy/mua, cửa sổ tối thiểu, full TicketId, client mới tra vé, chờ 60 giây thật và expiry qua ba replica |
| Demo safeguards | PASS 80 kiểm tra sau sửa | Bao gồm 6 kiểm tra mới cho status observation |
| Database S1 thật | SELECT đối chiếu không đổi; schema2; không còn process fixture | Không kết luận trạng thái database trên hai laptop khác |

Không cộng các lượt chạy lại thành số test độc lập. Bộ 10 scenario Agent có đủ 10 report nghiệp vụ PASS: T07/T08/T10/T11/T16/T17/T18/T20/T22/T29. **Lượt chạy gốc vẫn được giữ là harness FAIL** vì bước cleanup sau cùng gặp Win32Exception5 khi mở lại PID lịch sử. Sau sửa, chạy riêng T29 qua đầy đủ harness đến xuất report và cleanup đạt exit0, `lastCaseStopVerified=true`. Không đổi nhãn exit cũ thành PASS; xem hai phần riêng trong summary.

Kết quả này kiểm chứng các luồng đã nêu trong môi trường hữu hạn. Không phải bằng chứng mọi lịch thực thi hoặc toàn bộ T01–T58 đều đã nghiệm thu trên ba laptop.

## Những điểm tìm thấy và sửa

1. **Truy vấn trạng thái làm gián đoạn bước đối chiếu.** GET_CLUSTER_STATUS có hạn riêng hai giây; một TLS handshake chậm khiến ca Local chuyển BLOCKED. `DemoStatusObservation` chỉ thử lại observation read-only bị timeout, tối đa ba lượt. Không retry mutation, certificate/authentication/protocol rejection hoặc cancellation của người gọi. Regression kiểm giữ nguyên payload authority, giới hạn lượt, cancellation và các rejection này.
2. **Hủy/dọn dẹp UI smoke khi bước test lỗi.** Smoke chờ hook chỉ 20 giây trong khi có hai Rejoin nối tiếp. Hạn chờ hook kiểm thử tăng lên 60 giây; vẫn phải thật sự quan sát hook. Nhánh finally dùng RequestStop để hủy action đang chạy trước cleanup, tránh mắc ở hộp thoại lỗi. Đây là thay đổi harness kiểm thử; không nới deadline bán vé, SQL hay điều kiện cấp Primary.
3. **Cleanup đọc lại PID lịch sử.** Khi từng ca đã xác nhận Host/worker dừng và Agent đã dừng bằng handle sở hữu, harness không mở lại PID cũ để dò process khác. Khi chưa xác minh được, vẫn dùng fallback PID/start-time/executable; lỗi quyền được lưu là CLEANUP_UNVERIFIED và exit khác0, không bỏ qua rồi báo sạch. Thêm lựa chọn `--case` để chạy lại đúng ca cần kiểm.
4. **Mô tả bước LAN bị cắt.** Grid bước test bật wrap và tự tăng chiều cao hàng. Không đổi CaseId, nội dung điều kiện hoặc nguồn verdict.

Lượt đầu regression ba quầy đã có kết quả tranh ghế đúng, nhưng helper đọc GUID canonical dạng N bằng JsonElement.GetGuid bị FormatException. Đã sửa parser của test, giữ nguyên wire bytes/contract; lượt đó được lưu là lỗi helper, không tính là lỗi product đã sửa.

## Bằng chứng giao diện thật

Ảnh dùng Dashboard production và dữ liệu fixture; không mở hộp thoại tài khoản, không đưa PFX/password vào ảnh. PASS của scenario chỉ xuất hiện sau assertions và audit SQL. BLOCKED trong ca hủy là kết quả mong đợi, không phải PASS cho giao dịch đang dở.

![Dashboard Local sau T10 và đối chiếu SQL](evidence/v13-followup/dashboard-local-pass.png)

![Dashboard Local sau hủy recovery, giữ trạng thái BLOCKED](evidence/v13-followup/dashboard-local-cancel.png)

![Dashboard LAN sau T17, ba Host và Agent thật trên loopback](evidence/v13-followup/dashboard-lan-pass.png)

![Dashboard LAN sau hủy và xác minh process đã dừng](evidence/v13-followup/dashboard-lan-cancel.png)

## Chạy lại các regression mới

Build Release trước. Các lệnh này chỉ dành cho instance SQL Express phát triển và fixture mới. Cần quyền tạo database; profile, tài khoản/chứng thư sinh cho test phải giữ trong thư mục cục bộ riêng, không commit hoặc chia sẻ nguyên gói. `--approve-primary` chỉ cho phép cấp quyền trong fixture mới, không áp dụng cho database LAN đang bán vé.

```powershell
dotnet run --project tests/integration/De6.Demo.Scenarios.Tests -c Release --no-build -- --approve-primary --repository . --evidence .review/recheck-races --booking-races
dotnet run --project tests/integration/De6.Demo.Scenarios.Tests -c Release --no-build -- --approve-primary --repository . --evidence .review/recheck-hold-failover --hold-failover
dotnet run --project tests/integration/De6.Demo.Lan.Tests -c Release --no-build -- --approve-primary --repository . --evidence .review/recheck-agent-cleanup --case T29
```

Không truyền hai chế độ booking-races/hold-failover cùng lúc. Không truyền `--case` thì Agent harness vẫn chạy đủ 10 ca cũ. Bộ bốn regression recovery mặc định giữ nguyên. UI smoke Local/LAN có entry point sẵn trong Dashboard; helper bổ sung monitor/failover và MainForm ở `.review` là công cụ rà cục bộ, không được nhận là UI CI từ clean clone.

## Kết luận logic và phần còn lại

Các ca đã chạy giữ đúng: primary và ít nhất một backup cùng lưu bền vững mới FINAL; SQL log/result/projection/cursor nguyên tử cục bộ; retry cùng identity; đọc đúng Stable/owner; CONFIRM sau hạn không phát vé; EXPIRE đi qua coordinator/replication; HOLD lịch sử không bị sửa result sau expiry. Chuyển Primary giữ deadline và dữ liệu được đối soát; không gọi primary-backup là 2PC, không coi Bully là quyền ghi.

Monitor mất liên lạc hiển thị số liệu cũ có nhãn. Ngắt monitor không dừng Host; dừng controller chỉ tác động các process của profile đó. Khi hủy, ca giữ BLOCKED và request/checkpoint gốc; không cấp quyền lại hoặc tạo RequestId khác để vượt lỗi.

**Còn nghiệm thu ba laptop thật** với cùng build/schema3, IP/SAN/pin, giờ UTC và fencing vật lý. Dashboard vẫn có 10 ca trong selector; các regression CLI mới chưa thành mục chọn riêng. Cụm thật chưa được migration/reset/cấp quyền hoặc đổi TLS trong lượt rà này; S1 vẫn schema2 nên cần backup và nâng đồng bộ theo [runbook V13](../operations/RECOVERY_V13.md) trước chạy binary mới. Các hạn chế LOGIN/idle/frame deadlines, plaintext profile/export và bắt buộc binding SQL/DLL tại thiết kế15.3 vẫn còn.

Log đầy đủ và mọi lượt lỗi được giữ cục bộ dưới `.review/allflows-20261207-a`; phần có secret có ACL riêng. Git chỉ nhận summary và ảnh đã lọc. Rà tĩnh độc lập SQL/Domain/Control, TLS/SDK/replication và Dashboard không phát hiện thêm lỗi mức cao có thể kết luận; kết quả đó không thay cho phạm vi thực nghiệm đã nêu.
