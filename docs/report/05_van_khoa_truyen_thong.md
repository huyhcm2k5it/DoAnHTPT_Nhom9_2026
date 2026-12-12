# Truyền thông khách chủ và định danh yêu cầu

> Các mã T trong phần kỹ thuật dưới đây theo thiết kế gốc. Khi thuyết trình, dùng [bảng đối chiếu T01–T15](../testing/TEST_MATRIX.md).

Người phụ trách: **Văn Khoa**. Đây là khung để thành viên tự hoàn thiện cùng phần code/test của mình; chưa phải báo cáo kết quả đã chạy.

Nguồn cần đọc: ND2/ND12; Nguyễn Xuân Anh 2014 mục 2.1.2, 2.2.1 và 2.6.3. Phạm vi code: `src/De6.Client.Sdk/ và src/De6.Client.WinForms/`. Đặc tả triển khai: [V13](../De6_Thiet_Ke_Trien_Khai_V13.md).

## 1 Cơ sở lý thuyết

Trình bày khái niệm bằng lời của mình, dẫn đúng mục/trang sách và slide.

## 2 Giả thiết và các bước

Nêu điều kiện thuật toán áp dụng; mô tả bước, trạng thái và message liên quan.

## 3 Bất biến và giới hạn

Giải thích điều bảo đảm được, điều không bảo đảm và trường hợp phải dừng.

## 4 Ánh xạ vào code

Ghi file, class/method, PR và ranh giới phối hợp với các module khác.

## 5 Trace và demo

Đính kèm trace message/state cho ít nhất một luồng bình thường và một lỗi của phần mình.

## 6 Kiểm thử và bằng chứng

Dẫn TestID theo ma trận T01-T36, commit SHA, record, log/oracle và kết quả thật.

## 7 Nhận xét và tài liệu tham khảo

Ghi phần chưa hoàn thành, câu hỏi bảo vệ và nguồn đã dùng; không coi test dự kiến là PASS.


## Phụ lục tích hợp ngày 01/12/2026

Phụ lục tích hợp đã triển khai: Contracts.BookingCommandCodec giải mã chung HOLD/CONFIRM/CANCEL; kiểm identity/hash/payload khi ghi và mở lại pending. GET_RESULT của SDK gửi commandHash, Host so với RequestResults, FINAL lookup phải kèm hash khớp. REQUEST_CONFLICT được giữ bền vững và khóa gửi lại; hash thiếu/sai giữ pending. UUID N/D và file pending v1 đúng hợp đồng vẫn dùng được. Host/SDK cần nâng cùng build, BusinessResult v1 không đổi. Status thêm blockReason, queueDepth, replicationRetryCount, pendingReplication; UI tách số liệu chẩn đoán khỏi kết quả nghiệp vụ. Nội dung thuộc ND2 định danh/truyền thông và ND12 truyền thông tin cậy. Phụ lục này không biến các phần khung báo cáo cá nhân ở trên thành record đã nghiệm thu LAN.
