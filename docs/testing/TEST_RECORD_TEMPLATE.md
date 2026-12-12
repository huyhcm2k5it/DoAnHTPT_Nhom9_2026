# Mẫu record cho bộ 15 ca demo

Sao chép mẫu này cho từng ca trong [bộ 15 ca chính thức](TEST_MATRIX.md): 10 ca Dashboard và 5 ca tay T01/T02/T03/T04/T05. Ghi rõ hình thức; ca tay do người chạy/reviewer kết luận. Điều kiện đạt theo TEST_MATRIX và [thiết kế V13 mục 20](../De6_Thiet_Ke_Trien_Khai_V13.md); build/unit/loopback không thay kết quả ba laptop.

## 1. Định danh lần chạy

| Trường | Giá trị cần điền |
| --- | --- |
| Record ID / mã demo | … / T01–T15 |
| Mã kỹ thuật | … theo cột tương ứng trong TEST_MATRIX, ví dụ T16 cho demo T10 |
| Hình thức / topology | Dashboard hoặc thao tác tay / LOCAL, loopback hoặc ba laptop LAN |
| Người chạy / reviewer | … / … |
| Commit SHA / nhánh | … / … |
| Thời điểm bắt đầu/kết thúc và múi giờ | … |
| Kết quả | CHƯA CHẠY / PASS / FAIL / BLOCKED |
| DatasetId / SchemaVersion / SDK | … / … / … |
| Epoch / writer / Recovery RunId | … / … / … hoặc không áp dụng |
| Cổng tích hợp / invariant | G… / I… |

## 2. Môi trường và tiền điều kiện

| Node/quầy | Máy/IP; client/peer port | SQL DB / data directory | Role; AcceptedEpoch/Leader; LastAppliedIndex/HeadHash |
| --- | --- | --- | --- |
| S1 | … | … | … |
| S2 | … | … | … |
| S3 | … | … | … |
| C1/A | … | pending store … | session … |
| C2/B | … | pending store … | session … |
| C3/C | … | pending store … | session … |

Ghi phiên bản SQL Server thực tế, fully durable setting, OS, cấu hình TLS/peer identity đã loại secrets, timeout/deadline/queue limit, cấu hình fault hook, hash file cấu hình và lệnh khởi chạy. Nêu trạng thái đồng bộ trước lỗi: ba bản cùng tiền tố tại K, node nào đang không sẵn sàng. Nếu tiền điều kiện không đạt, ghi BLOCKED; không chạy rồi diễn giải thành PASS.

## 3. Các bước tái lập

1. Chuẩn bị dataset/cấu hình theo cách có kiểm soát; ghi baseline oracle, K và SeedHash/HeadHash. Không reset dữ liệu để che lỗi.
2. Gửi command cụ thể: owner, action, trip, seat, reservation; ghi RequestId, CommandHash và canonical payload bytes/fixture.
3. Với ca Dashboard, gây lỗi đúng mốc kịch bản và ghi fault hook/command, node, chứng cứ thời điểm. Với ca tay, ghi thứ tự bấm, quầy/ghế và thời gian; mục gây lỗi ghi không áp dụng nếu ca không yêu cầu.
4. Thu trace phản hồi và retry cùng RequestId; nếu recovery, ghi fence proof, hai participant, manifest/RunId, freeze và activation/readback.
5. Chạy SQL oracle trên từng node ở mốc xác định; đối chiếu event/result, ghế/reservation/ticket và log/prefix tại K.
6. Khôi phục/rejoin theo runbook, xác minh giới hạn một lỗi và lưu đầy đủ artifact để reviewer tái lập.

## 4. Trace và oracle

| Mốc/thứ tự | Node | RequestId / EventId / LogIndex / EventHash | LocalApplied | StableIndex | Response FINAL/UNKNOWN/khác | Artifact |
| --- | --- | --- | --- | --- | --- | --- |
| … | … | … | … | … | … | … |

| Kiểm tra bắt buộc của Txx | Giá trị mong đợi theo V13 | Giá trị quan sát/SQL query | Kết luận + bằng chứng |
| --- | --- | --- | --- |
| … | … | … | … |

Đính kèm log **cả ba node**, log client, nguyên payload/hash cần đối chiếu, output SQL oracle và truy vấn đã chạy; với node chết, lưu phần log còn lại và ghi rõ thời gian không thu được. Thiếu chứng cứ bắt buộc phải ghi FAIL/BLOCKED hoặc chưa đủ kết luận. Không lấy màu ghế làm bằng chứng duy nhất. Không suy FINAL từ local SQL commit hay TCP ACK không đúng receipt.

## 5. Số liệu và kết luận

Nếu đo latency, dùng một đồng hồ đơn điệu ở client; ghi số mẫu, tải, median/p95/max, đơn vị và cách tính. Failover tách: phát hiện → chờ vận hành/fence → đối soát → activation → reconnect. Không trừ timestamp hai máy chưa đồng bộ để tính thời lượng.

- Kết quả thực: …
- Invariant/oracle đạt hoặc vi phạm: …
- Sai lệch, issue/PR liên quan và giới hạn: …
- Đường dẫn artifact tương đối trong repo hoặc nơi lưu được nhóm truy cập, đã loại mật khẩu/token: …
- Reviewer, kết luận review và lần chạy lại nếu cần: …

Chỉ chuyển test sang PASS trong ma trận khi reviewer kiểm tra record đầy đủ; giữ record FAIL cũ để không mất dấu lỗi.
