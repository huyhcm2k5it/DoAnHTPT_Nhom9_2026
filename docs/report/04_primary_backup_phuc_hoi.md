# Primary-backup và phục hồi

> Các mã T trong phần kỹ thuật dưới đây theo thiết kế gốc. Khi thuyết trình, dùng [bảng đối chiếu T01–T15](../testing/TEST_MATRIX.md). Dùng T08 cho mất nhân bản, T09 cho mất ACK và T10 cho Primary dừng trước phản hồi.

Phần này do Huy, Gia Quân và Đức An cùng hoàn thiện. Mỗi người trình bày phần gắn với module và test mình trực tiếp làm. Đây là khung báo cáo, chưa phải kết luận nghiệm thu.

Nguồn sách là ND14/ND12 và sách Nguyễn Xuân Anh, *Bài giảng Hệ thống phân tán*, mục 2.8.5.2 về giao thức dựa trên bản chính, tr. 106–107, cùng mục 2.6.6 về phục hồi, tr. 88. Phạm vi kỹ thuật là V13 mục 10–14 và 20–23.

## Huy về durable Apply và receipt

Một lần Apply lưu event, kết quả và projection trong cùng transaction. Receiver chỉ trả receipt khi SQL đã commit và cập nhật mốc LocalApplied của Control. Nếu ACK bị mất sau commit, lần retry giữ nguyên EventId và bytes. Backup đối chiếu bản đã ghi rồi trả receipt cùng nội dung mà không Apply lại. GAP báo index cần tiếp theo. Conflict giữ dữ liệu cũ và đóng cổng. LocalApplied và receipt là các bằng chứng để coordinator kiểm hai bản sao trước khi trả FINAL. [Lý thuyết, trace T11/T13–T15 và oracle phía Huy](01_huy_giao_tac.md)

## Gia Quân về replication và FINAL

Giải thích sender chuyển đúng event đã tạo, backup trả receipt khớp NodeId/epoch/index/EventId/hash và coordinator chỉ công bố Stable/FINAL khi có chứng cứ hợp lệ. Liên hệ `CommandCoordinator`, `IReplicaSender`, T10–T12, T27 và luồng LocalApplied → ACK → Stable → FINAL. Nêu cách xử lý timeout và ACK sai.

## Đức An về recovery và fencing

Bully chọn ứng viên theo ID. Sau khi xác minh primary cũ đã bị cách ly, `ClusterRecoveryPlanner` so hash và digest của hai lịch sử đã freeze tại từng index chung. Ví dụ, S2 thắng bầu nhưng chỉ có log đến K−1, còn S1 có log đến K. Nếu hai lịch sử khớp đến K−1, S1 là nguồn replay và S2 vẫn là ứng viên. `RecoveryContext` giới hạn replay theo RunId, peer nguồn đã xác thực và mốc đích. S2 giữ cổng nghiệp vụ đóng trong thời gian này.

Khi cả hai node đã khớp đến K, `RecoveryManifestCoordinator` ghi và đọc lại cùng manifest trên cả hai trước khi cấp quyền kích hoạt. Nếu lần ghi thứ hai lỗi, thử lại bằng chính RunId và nội dung cũ. Nếu chỉ còn một participant, hoặc hash hay digest lệch tại cùng index, giữ cổng đóng. Node quay lại với đuôi xung đột cần archive và kế hoạch repair trước khi admit. Các trường hợp trên tương ứng T18, T20–T26 và T28. Xem [trace và giới hạn kiểm chứng của phần Đức An](03_duc_an_bully.md).

## Trace cần ghi khi nghiệm thu LAN thật

Ghi một trace bình thường từ Apply primary đến backup ACK và FINAL. Ghi riêng tình huống backup commit nhưng ACK mất, retry cùng event, duplicate không Apply lần hai rồi ACK lại. Kèm tên test, commit SHA, log đã loại bí mật, SQL oracle/HeadHash/digest và giới hạn của môi trường chạy.

## Câu hỏi bảo vệ

- Vì sao primary SQL commit chưa đủ để trả FINAL?
- Receipt phải khớp những trường nào và vì sao TCP ACK không thay thế receipt?
- Vì sao Bully không tự chứng minh node mới được quyền ghi?
- Khi hai participant khác hash tại cùng index thì nhóm dừng ở đâu?
- Điều gì giúp retry sau khi mất response không tạo vé hoặc event thứ hai?

## Tài liệu tham khảo

- Nguyễn Xuân Anh, *Bài giảng Hệ thống phân tán*, PTIT, 12/2014, mục 2.8.5.2 và 2.6.6.
- Bài giảng PTIT ND14 về replication và ND12 về phục hồi.
- [Thiết kế triển khai V13](../De6_Thiet_Ke_Trien_Khai_V13.md), mục 10–14, 20–23.
- [Ma trận kiểm thử](../testing/TEST_MATRIX.md) và [mẫu record](../testing/TEST_RECORD_TEMPLATE.md).


## Phụ lục tích hợp ngày 01/12/2026

Một lệnh có cùng identity, bytes event và kết quả trong suốt các lượt đối soát. Worker nền tiếp tục sau giới hạn ba retry cũ nhưng có backoff và chỉ hoạt động trong quyền pending hiện hành. Khi receipt khớp mới mở gate; mọi phản hồi sau freeze đều mất quyền thay đổi trạng thái phục hồi. Trace replication_pending/retry/resumed/conflict/fault có dataset/node/epoch/request/event/index. Bản thử SQL kiểm bốn lần mất ACK và bản thử SDK/Host kiểm hash lookup. Các record local và giới hạn LAN được ghi trong LOCAL_INTEGRATION_EVIDENCE.md.
