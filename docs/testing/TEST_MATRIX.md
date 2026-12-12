# Bộ kiểm thử demo chính thức: 15 ca

**T01–T05** là năm ca thủ công. **T06–T15** là mười ca chạy từng bước trên Dashboard Local hoặc LAN.

Khi trình bày và ghi kết quả, dùng cột **Mã demo**. Khi gọi script với `-Case`, tìm thư mục bằng chứng hoặc đọc `caseId` trong JSON, dùng cột **Mã kỹ thuật**. Ví dụ, T10 trên Dashboard là tình huống Primary dừng trước phản hồi, có mã kỹ thuật T16. Lệnh `-Case T10` chạy ca mất nhân bản, tương ứng T08 trên Dashboard. Các bản ghi và thư mục cũ giữ nguyên mã kỹ thuật.

Đây là danh sách hiện hành cho phần trình bày, hướng dẫn demo và phân công thu bằng chứng. Các danh sách mở rộng trong lịch sử Git và báo cáo cũ dùng để truy vết lần kiểm tra trước, không bổ sung ca vào bộ demo này. Unit, SQL, TLS, expiry và các hồi quy kỹ thuật vẫn được giữ để kiểm tra implementation; số assertion của chúng không được tính thành số ca demo. Tab Hiệu năng là công cụ đo bổ trợ, không có mã ca riêng trong danh sách 15 ca.

## 1. Năm ca thao tác tay

Thực hiện bằng chế độ **Bán vé thủ công** và các quầy WinForms, theo [hướng dẫn từng ca](MANUAL_DEMO_TESTS.md). Người chạy ghi kết luận trong [mẫu record](TEST_RECORD_TEMPLATE.md); chế độ này không tự báo PASS.

| Mã demo | Mã kỹ thuật | Tình huống | Điều kiện đạt | Chủ trì/phối hợp | Kết quả LAN / record |
| --- | --- | --- | --- | --- | --- |
| T01 | T01 | Bootstrap và kiểm tra dataset ba node | Ba node đúng DatasetId, đúng NodeId riêng, đủ 10 ghế seed; chỉ phục vụ sau bootstrap hợp lệ; dữ liệu không khớp bị từ chối thay vì reset | Huy | CHƯA GHI NHẬN / — |
| T02 | T02 | Ba quầy HOLD cùng ghế | Chính xác một OK_HELD; hai quầy còn lại bị từ chối do ghế bận; một reservation giữ ghế | Gia Quân | CHƯA GHI NHẬN / — |
| T03 | T03 | HOLD rồi CONFIRM | Xác nhận trước hạn tạo đúng một ticket; ghế SOLD, reservation CONFIRMED; ba replica hội tụ | Gia Quân + Huy | CHƯA GHI NHẬN / — |
| T04 | T04 | HOLD rồi CANCEL rồi HOLD lại | Lượt cũ CANCELLED; ghế được giữ lại bằng lượt mới với ReservationId mới; chưa tạo ticket | Gia Quân + Huy | CHƯA GHI NHẬN / — |
| T05 | T09 | Bán đủ 10 ghế và kiểm tra yêu cầu dư | Đúng 10 ticket, mỗi ghế một vé; không giữ/mua lại ghế SOLD | Gia Quân + Huy | CHƯA GHI NHẬN / — |

## 2. Mười ca Dashboard

Bảng ánh xạ lấy theo `DemoCase` trong mã nguồn. Dùng **Chuẩn bị ca → Chạy bước tiếp**; xác nhận riêng các bước bootstrap/promotion được ứng dụng yêu cầu. Không gửi thêm giao dịch tay vào ca tự động vì oracle cần đúng lịch sử của kịch bản.

| Mã demo | Mã kỹ thuật | Tình huống | Điều kiện đạt | Chủ trì/phối hợp | Kết quả LAN / record |
| --- | --- | --- | --- | --- | --- |
| T06 | T07 | Retry đồng thời cùng RequestId | Giữ owner/hash/payload; một event/result; mọi FINAL trả cùng kết quả gốc | Gia Quân | CHƯA GHI NHẬN / — |
| T07 | T08 | Cùng RequestId đổi nội dung/chủ | REQUEST_CONFLICT; không ghi đè hoặc tạo thêm tác động | Gia Quân | CHƯA GHI NHẬN / — |
| T08 | T10 | Primary local commit nhưng mất replication | APPEND tới cả hai Backup bị chặn; chưa FINAL, chưa công bố Stable; mutation sau không vượt qua | Gia Quân + Huy | CHƯA GHI NHẬN / — |
| T09 | T11 | Backup commit nhưng mất ACK | S1 commit rồi mất ACK, APPEND tới S2 bị chặn để không có receipt thay thế; sau gỡ lỗi trả cùng result, không Apply trùng; có bước bắt kịp S2 công khai | Huy + Gia Quân | CHƯA GHI NHẬN / — |
| T10 | T16 | Primary crash sau receipt, trước response | Writer cũ đã dừng; đối soát/phục hồi rồi GET_RESULT cùng identity trả kết quả đã lưu | Huy + Văn Khoa | CHƯA GHI NHẬN / — |
| T11 | T17 | Mất response rồi restart client worker | Pending ghi trước gửi, khôi phục và resolve cùng RequestId/ReservationId/TicketId; không tạo lệnh mới để né UNKNOWN | Văn Khoa | CHƯA GHI NHẬN / — |
| T12 | T18 | Candidate còn sống nhưng thiếu dữ liệu | Bully chọn S2; S2 phải lấy lịch sử mới hơn từ S1, audit và activation trước khi được phục vụ | Đức An + Huy | CHƯA GHI NHẬN / — |
| T13 | T20 | Backup crash rồi Rejoin | Primary và Backup còn lại vẫn FINAL hợp lệ; node quay lại RECOVERING rồi replay/audit, giữ NodeId riêng trước BACKUPREADY | Huy + Đức An | CHƯA GHI NHẬN / — |
| T14 | T22 | Mất heartbeat nhưng Primary cũ vẫn sống | Có candidate nhưng promotion bị từ chối đúng lý do thiếu fencing; không tạo writer thứ hai | Đức An | CHƯA GHI NHẬN / — |
| T15 | T29 | Đọc xen giữa LocalApplied và Stable | GET_SEATS chờ hoặc không trả projection chưa công bố; sau Stable đọc đúng trạng thái và mốc | Gia Quân | CHƯA GHI NHẬN / — |

## 3. Thứ tự chạy và bằng chứng

1. Xác minh cùng bản chạy, ba Agent kết nối và SQL local khỏe. Ghi commit, session/DatasetId và topology thật.
2. Chạy T01 trước, sau đó các ca tay T02/T03/T04. Chạy T05 cuối phần nghiệp vụ trên ca mới để bắt đầu từ 10 ghế trống.
3. Chạy từng ca Dashboard trên dữ liệu riêng do **Chuẩn bị ca** tạo; giữ dữ liệu và bằng chứng ca cũ. Không trộn hai mục đích trong cùng ca.
4. Thu log ba node, phản hồi client/worker, SQL oracle và report. Với ca phục hồi, thu thêm fencing, participant, RunId/checkpoint và manifest.
5. Đối chiếu event/result và K/hash/digest sau khi các replica hội tụ. FINAL chỉ đòi Primary cùng ít nhất một Backup lưu bền; audit cuối ca mới kiểm tra đủ ba replica hội tụ.
6. Dừng ca và xác minh Host/quầy/worker thuộc ca đã dừng; Agent và SQL có thể tiếp tục chạy để chuẩn bị ca sau.

**Các mốc phải phân biệt:** LocalApplied là ghi SQL local; Stable là mốc đủ điều kiện công bố; FINAL là kết quả trả về client, có thể thành công hoặc lỗi nghiệp vụ. UNKNOWN chưa xác định kết quả, không đồng nghĩa giao dịch thất bại.

Dùng CHƯA GHI NHẬN khi chưa có record của lượt LAN đang nghiệm thu, BLOCKED khi thiếu tiền điều kiện, FAIL khi sai oracle, PASS khi bằng chứng đủ và được review. Bảng không tự xác nhận đã chạy trên ba laptop. Kết quả local/loopback trước đó vẫn nằm trong [hồ sơ kiểm chứng](V13_VERIFICATION.md) và các báo cáo theo ngày, giữ nguyên phạm vi và kết luận cũ.

## 4. Kiểm tra kỹ thuật hỗ trợ

| Phạm vi | Lệnh hoặc tài liệu | Ý nghĩa |
| --- | --- | --- |
| Build | `scripts/build.ps1 -Configuration Release` | Kiểm tra biên dịch |
| Smoke và unit | `scripts/test.ps1 -Configuration Release` | Hồi quy cấu hình, Domain, SDK, Control, Host và transport |
| SQL | `scripts/test-huy-sql.ps1` | Kiểm tra lưu trữ, transaction và fixture SQL theo hướng dẫn của script |
| Tự động local | `scripts/test-demo-local.ps1 -Case ALL -ApprovePrimary` | Chạy đúng 10 ca Dashboard trên profile LOCAL mới; không vận hành cụm LAN thật |
| LAN Dashboard | [Hướng dẫn LAN](../operations/DEMO_CONTROL_LAN.md) | Thu record đúng ba máy/SQL local cho từng ca |

Giữ nguyên nghiệp vụ HOLD 60 giây, EXPIRE, mã vé, TLS và các điều kiện authority của [V13](../De6_Thiet_Ke_Trien_Khai_V13.md). Việc chốt 15 ca demo không thay thuật toán, không xóa hồi quy kỹ thuật và không chứng minh mọi lịch thực thi đều đúng.
