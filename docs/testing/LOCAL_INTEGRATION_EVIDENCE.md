# Kết quả kiểm tra tích hợp local

> Hồ sơ lịch sử tại ngày ghi; không mô tả bản V13 hiện tại. Xem [thiết kế V13](../De6_Thiet_Ke_Trien_Khai_V13.md) và hồ sơ kiểm chứng bản sửa trước khi vận hành.
## Rà soát bổ sung ngày 02/12/2026

Bản được rà lại có nền b3efc19 trên feature/huy-database, PR #13 vào develop. Đợt này kiểm tra thêm lịch thực thi đồng thời giữa Freeze và xử lý phản hồi lỗi của replication.

Phản ví dụ đã tái hiện: sau khi IsPendingReplication trả true, Freeze chuyển Control sang Maintenance; nhánh conflict cũ vẫn gọi BlockUncertain và ghi đè Maintenance, đồng thời có thể xóa context phục hồi. Ca hồi quy có tên `Freeze between the pending check and conflict handling preserves maintenance`. Trước sửa, Domain đạt 174/175 và ca này báo Expected Maintenance, Actual BlockedUncertain. Đây là lỗi gián đoạn phục hồi, không phải bằng chứng bán trùng hoặc mất kết quả FINAL.

Đã bổ sung TryBlockPendingReplication vào gate. ClusterControl kiểm vai trò và đúng event đang chờ, rồi kết thúc quyền đối soát trong cùng mutex với Freeze/activation. Nhánh conflict và lỗi không tạm thời của coordinator dùng thao tác này; phản hồi đã mất quyền chỉ ghi replication_stale_reply. Fake gate trong bộ test được cập nhật theo hợp đồng mới. Điều chỉnh thuộc ND10 đồng bộ tiến trình/luồng và ND12 phục hồi.

| Phạm vi chạy lại sau sửa | Kết quả |
| --- | --- |
| Build toàn solution Release | PASS, 0 lỗi, 0 cảnh báo |
| Toàn bộ 11 executable smoke/unit harness | PASS, mọi harness exit 0 |
| Domain và các hồi quy mới | 175/175 PASS, bao gồm interleaving Freeze mới và 12 lịch sử nghiệp vụ hữu hạn |
| SDK K3/K4/K5 và K6 | 9/9, 12/12, 9/9 và 30/30 PASS |
| Control, TLS và TCP | 23/23, 4/4 và 30/30 PASS |
| SQL integration chạy trọn lệnh không đối số | PASS, exit 0. Bao gồm Apply/dedup/oracle/replay/manifest/paging, mất bốn ACK, GET_RESULT có hash, lỗi nghiệp vụ, ba Host độc lập, promotion/fence, staging gián đoạn, catch-up/restart và remote bootstrap |
| Host harness --sql | PASS, exit 0, Host/persistence failures bằng 0 |
| Git diff whitespace | PASS |

Log local có tiền tố .review/recheck-2026-12-02-. Full SQL nằm ở recheck-2026-12-02-full-sql.log, probe ở recheck-2026-12-02-host-sql.log, phản ví dụ trước sửa ở recheck-2026-12-02-before.log; các log De6.* ghi kết quả từng harness sau sửa. Các record 01/12 bên dưới được giữ nguyên như lịch sử. Lượt 02/12 đã hoàn tất SQL tổng trong một lần, thay vì chỉ ghép kết quả từ các chế độ chạy riêng.

Chưa có record nghiệm thu T01-T36 trên ba máy LAN vật lý. Lịch sử kiểm thử hữu hạn không phải chứng minh mọi lịch thực thi. Tiếp tục dùng giả thiết một người vận hành tin cậy, fence writer cũ và đối soát hai survivor của V12.

## Hoàn thiện bốn điểm kiến trúc và kiểm chứng ngày 01/12/2026

Nhánh kiểm tra là feature/huy-database, nền origin/develop baeb87d được fetch và xác nhận không lệch khi chuẩn bị PR. Phạm vi gồm cả các sửa shutdown/backup/pending đã rà trước đó và bốn điều chỉnh kiến trúc bên dưới. Đề bài 26-27, V12 và bài giảng thầy Bảo tiếp tục là căn cứ, giữ coordinator tập trung, Bully chọn ứng viên và primary-backup đồng bộ trên ba máy độc lập.

| Thay đổi đã triển khai | Kiểm chứng hiện hành | Liên hệ môn học |
| --- | --- | --- |
| Vòng heartbeat riêng cho từng peer, một lời gọi đang chờ trên mỗi peer; detector/election độc lập | Blackhole S1 5 giây không chặn heartbeat S3 tới S2; sau mất liên lạc S3 thật vẫn bầu ứng viên và không tự cấp quyền ghi | ND7 bầu chọn, ND10 tiến trình/luồng |
| BookingCommandCodec chung giữa Host và pending SDK; đối chiếu payload, CommandData và hash | Chấp nhận type/action cùng nghĩa và UUID N/D; từ chối alias trái nghĩa, JSON trùng, payload lệch ghế; pending v1 bị sửa bị chặn và file giữ nguyên | ND2 định danh/truyền thông |
| GET_RESULT gửi hash mong đợi; Host so command đã lưu, SDK xác minh hash của FINAL | SDK/Host/coordinator giữ conflict khi cùng owner/ID khác ghế; hash thiếu/sai không lưu resolved; SQL/TLS trả kết quả đúng hash và từ chối ý định khác | ND2, ND12 truyền thông tin cậy |
| Đối soát nền sau UNKNOWN với backoff có trần và jitter | Qua hơn ba retry cũ vẫn gửi cùng object event; lỗi tạm/sai receipt không mở gate; conflict, freeze đang chờ và shutdown đúng trạng thái; SQL cố ý mất bốn ACK rồi phục hồi Stable với một event | ND11 giao tác, ND12 phục hồi, ND14 nhân bản |
| Kiểm tra lịch sử và chẩn đoán | 12 lịch sử hữu hạn với ba quầy, HOLD/CONFIRM/CANCEL, read và retry được kiểm bằng mô hình riêng; mỗi lịch sử có biến thể đọc sai bị oracle từ chối. Status qua wire có lý do khóa, hàng đợi và retry counter | ND7, ND10, ND12, ND14 |

| Phạm vi chạy | Kết quả và giới hạn |
| --- | --- |
| Build toàn solution Release và build WinForms sau chỉnh bố cục | PASS, 0 lỗi, 0 cảnh báo |
| Domain/coordinator/codec/wire và hồi quy kiến trúc | 174/174 PASS, gồm 26 ca mới so với snapshot 148 |
| SDK K3/K4/K5 và controller K6 | 9/9, 12/12, 9/9 và 30/30 PASS; K6 dùng cluster mô phỏng để kiểm logic SDK/UI |
| Smoke, Control, Host composition và Persistence contracts | PASS; smoke 23/23, Control 23/23, Host và contracts failures bằng 0 |
| TLS và TCP thật trên loopback | TLS 4/4, TCP 30/30 PASS |
| Nhóm SQL Apply/dedup/oracle/replay/manifest/paging/coordinator và lỗi nghiệp vụ | PASS trong lượt SQL tổng trước ca standalone; bao gồm 27 ca nâng cao, 8 hồi quy, 140 reservations và kiểm canonical NO_CHANGE |
| SQL mất bốn ACK và GET_RESULT có hash qua TLS | PASS, vượt giới hạn retry cũ, cùng event/result, không tạo tác động thứ hai; lookup khác hash bị từ chối |
| --standalone với ba tiến trình Host, ba DB SQL và TLS thật | PASS riêng sau khi sửa cleanup fixture; có ba quầy tranh ghế, restart pending, Bully, fence, staging gián đoạn, promotion, catch-up và restart participant |
| --remote-bootstrap | PASS, audit và kích hoạt ba Host/SQL qua admin TLS |
| Host harness --sql | PASS, failures bằng 0; kiểm probe chỉ đọc, sai node/dataset/schema/log và forced delayed durability |
| Sáu cấu hình LAN theo bước kiểm tra offline của CI | PASS ở chế độ -Check; S3 trống được điền IP tài liệu 192.0.2.3 chỉ trong bản sao .review/lan-ci-check, không đổi config triển khai |
| Tài liệu | README, V12 Markdown/PDF, runbook, ma trận và phụ lục báo cáo đã đồng bộ. PDF 20 trang được render và kiểm tra bố cục toàn bộ |

Lượt unit đầu có một ca mới thất bại vì ExecuteAsync còn ném lỗi mất kết nối sau khi lookup đã xác định REQUEST_CONFLICT. Mã đã trả conflict rõ cho caller, giữ pending bền vững, và lượt Domain sau đạt 174/174. TLS bị sandbox chặn kho khóa Windows trong lượt đầu; chạy lại ngoài sandbox đạt 4/4. Lượt SQL tổng ban đầu dừng ở cleanup standalone do sharing violation trên file khóa tạm, vì vậy không ghi lượt đó là một lệnh tổng PASS. Harness được bổ sung log lỗi gốc và retry ngắn khi dọn file trong chính thư mục tạm; --standalone, --remote-bootstrap và Host --sql được chạy lại thành công. Không thay timeout nghiệp vụ hoặc bỏ assertion để đạt PASS.

Log chi tiết nằm local trong .review/architecture-pr-build.log, architecture-verified-build.log, architecture-De6.*.log, architecture-tls-unsandboxed.log, architecture-tcp.log, architecture-full-sql.log, architecture-standalone-rerun.log, architecture-remote-bootstrap.log và architecture-host-sql.log. Database và chứng thư của test là tài nguyên tạm; fixture lỗi đã được dọn đúng thư mục. Chưa có record T01-T36 trên ba máy vật lý. Các kết quả ở đây không được chuyển thành PASS LAN hoặc bảo đảm điểm số/CLO chưa có rubric của đúng lớp.

Các phần phản ví dụ và record phía dưới được giữ như lịch sử trước khi sửa.

## Phản ví dụ trước đợt khắc phục ngày 01/12/2026

Lượt đọc sâu tài liệu và mã sau lần kiểm thử bên dưới phát hiện thêm các điểm cần chỉnh trước khi chốt kiến trúc triển khai. Các kết quả PASS đã ghi bên dưới vẫn phản ánh đúng các ca đã chạy. Những phản ví dụ mới bổ sung phạm vi mà các ca đó chưa bao phủ.

Harness tạm nằm tại `.review/architecture-probe`, log tại `.review/architecture-probe-run.log`. Harness dùng mã HostElectionWorker, ClusterControl, CommandCoordinator và SDK hiện tại. Kênh mạng và storage của các phản ví dụ được mô phỏng qua interface để kiểm soát thời điểm và phản hồi. Đây là kiểm tra hợp đồng và lịch thực thi, còn phép thử LAN thật cần record riêng.

| Phản ví dụ đã tái hiện | Kết quả quan sát | Điều chỉnh thiết kế cần thực hiện |
| --- | --- | --- |
| S1 mất mạng, S2/S3 liên lạc bình thường; lời gọi tới S1 chờ 5 giây | S3 vẫn có quyền phục vụ, S2 phát động bầu ứng viên. Vòng heartbeat chờ cả hai peer khiến tín hiệu tới peer khỏe bị chậm quá ngưỡng nghi ngờ 3 giây. | Tách lịch heartbeat/phát hiện lỗi khỏi lời gọi tới từng peer, giới hạn số lời gọi đang chờ trên mỗi peer. |
| Identity ghi HOLD ghế 2, bytes lệnh ghi HOLD ghế 9 | Pending store hiện nhận cặp dữ liệu lệch nghĩa này. | Dùng một cách giải mã/chuẩn hóa command chung, đối chiếu nội dung bytes với CommandData và CommandHash trước khi lưu/gửi và khi đọc pending cũ. |
| Mô phỏng server đã có RequestId của cùng owner cho ghế 1, client khác lưu pending cùng ID cho ghế 2; lệnh mới mất trước khi đến server | GET_RESULT chỉ gửi RequestId. SDK nhận và lưu FINAL của ghế 1 cho pending ghế 2. Trường hợp này buộc dùng lại ID, chưa chứng minh phát sinh trong luồng UI sinh GUID mới bình thường. | Ràng buộc tra cứu kết quả với CommandHash mong đợi hoặc trả metadata command để SDK kiểm tra. Giữ nguyên BusinessResult và kiểm tra tương thích caller hiện có. |
| Mạng phục hồi sau khi hết ba lượt đối soát bổ sung | Số lần gửi đứng ở 4 gồm lần đầu và 3 retry. Primary vẫn BLOCKED_UNCERTAIN/REPLICATION_UNCERTAIN sau khi backup đã có thể phản hồi. | Giới hạn retry của lời gọi người dùng, giữ UNKNOWN khi chưa rõ kết quả. Bổ sung một cơ chế đối soát nền có giới hạn tốc độ, backoff có trần và jitter hoặc tiếp tục theo tín hiệu kết nối phục hồi. Chỉ gửi lại đúng sự kiện đang chờ trong cùng authority. Chỉ mở khi receipt khớp, dừng khi authority đổi hoặc có lỗi dữ liệu. |

Điểm heartbeat là nguồn nghi ngờ sai do lịch gửi. Gate vẫn chặn ứng viên tự mở quyền ghi. Hai phản ví dụ định danh liên quan tới đầu vào lệch hợp đồng hoặc dùng lại RequestId với nội dung khác. Phản ví dụ hết retry liên quan khả năng tự tiếp tục sau lỗi mạng. Những phát hiện này chưa được sửa trong mã sản phẩm tại thời điểm ghi mục này.

Các nguồn đã đối chiếu cho những quy tắc kiến trúc

- Đề bài HTPT 26-27 và ND7/ND11/ND12/ND14 trong bộ bài giảng local của thầy Lê Ngọc Bảo.
- [Garcia-Molina, Elections in a Distributed Computing System](https://homepage.divms.uiowa.edu/~ghosh/Bully.pdf), phần giả thiết 8-9 và tái tổ chức sau bầu chọn.
- [MIT 6.824 Primary/Backup Lab](https://pdos.csail.mit.edu/archive/6.824-2013/labs/lab-2.html), quyền primary, chống hai primary cùng hoạt động và truyền trạng thái.
- [MIT Exam 1 Solutions 2015](https://pdos.csail.mit.edu/6.824/quizzes/q1-15-ans.pdf), phản ví dụ chọn backup thiếu dữ liệu sau khi chỉ một backup nhận được cập nhật.
- [DSLabs Lab 1](https://github.com/emichael/dslabs/tree/master/labs/lab1-clientserver) và [Lab 2](https://github.com/emichael/dslabs/tree/master/labs/lab2-primarybackup), định danh lệnh, chống thực thi lặp và nhân bản primary-backup.
- [Cornell CS5414 Primary/Backup](https://www.cs.cornell.edu/courses/cs5414/2024sp/notes/DSLabs2.pdf), ACK truyền trạng thái và xử lý bản tin truyền trạng thái đến lặp/trễ.
- [Microsoft SQL transaction durability](https://learn.microsoft.com/en-us/sql/relational-databases/logs/control-transaction-durability?view=sql-server-ver17), commit bền vững trước khi công bố.

## Kết luận trong giai đoạn nghiên cứu ngày 01/12/2026

Giữ kiến trúc V12 gồm ba máy, mỗi máy một Host và một database riêng, ba quầy dùng SDK chung. Giữ loại trừ tập trung, Bully chọn ứng viên và primary-backup đồng bộ. Phạm vi nghiệp vụ vẫn là một chuyến mười ghế, HOLD/CONFIRM/CANCEL. Bốn điều chỉnh trong bảng phản ví dụ là phần cần hoàn thiện trước khi đóng phiên bản mã. Lượt nghiên cứu này chưa triển khai các điều chỉnh đó vào mã sản phẩm.

Các quyết định vận hành cần giữ rõ trong thiết kế và mã

- FINAL cần primary và ít nhất một backup ghi bền vững cùng event/result. Timeout sau khi có thể đã Apply vẫn là UNKNOWN. Giữ nguyên RequestId khi đối soát. Không tự tạo lệnh thay thế.
- Bully xác định ứng viên. Quyền phục vụ chỉ mở sau khi cách ly writer cũ, đối chiếu hai lịch sử sống sót, replay phần thiếu và xác nhận kích hoạt. Ứng viên có ID cao hơn vẫn có thể thiếu dữ liệu.
- Bằng chứng fence hiện dựa vào xác nhận của người vận hành đã xác thực. Chuỗi tham chiếu bằng chứng không tự kiểm chứng được máy cũ đã tắt. Giả thiết một người vận hành tin cậy và việc thực sự dừng/cách ly Host cũ là điều kiện của cam kết an toàn. Epoch trên ba SQL độc lập không thay thế điều kiện này.
- Khi một node không sẵn sàng, chỉ tiếp tục nếu vẫn thỏa điều kiện phục vụ và hai bản bền vững. Khi mất primary, có khoảng dừng để phục hồi có kiểm soát. Chưa cam kết chịu thêm một lỗi khi node hỏng trước đó chưa đồng bộ lại.
- Heartbeat, phát hiện lỗi và xử lý nghiệp vụ cần lịch độc lập. Timeout phải tính tới TLS, I/O và độ trễ thật. Không tăng một con số timeout để che việc một peer chậm chặn các peer khỏe.
- Retry của client và đối soát replication có trách nhiệm riêng. Mỗi trách nhiệm chỉ có một nơi điều khiển retry, có giới hạn tài nguyên và tốc độ. Đối soát nền không tạo thêm event hay mở quyền khi dữ liệu xung đột.

Những nguồn bổ sung và phạm vi áp dụng

- [AWS, Making retries safe with idempotent APIs](https://aws.amazon.com/builders-library/making-retries-safe-with-idempotent-APIs/) giải thích token gắn với caller và tham số, lưu token cùng tác động trong transaction, báo lỗi khi cùng token có ý định khác. Áp dụng để siết quan hệ RequestId/Owner/CommandHash/payload và GET_RESULT.
- [AWS, Timeouts, retries, and backoff with jitter](https://d1.awsstatic.com/builderslibrary/pdfs/timeouts-retries-and-backoff-with-jitter.pdf) nêu timeout không chứng minh tác động chưa xảy ra, retry phải giới hạn và tránh nhân tải qua nhiều tầng. Đối soát nền có kiểm soát ở đây là đề xuất cho trạng thái pending của đồ án, không phải khuyến nghị retry vô hạn từ AWS.
- [AWS, Leader election in distributed systems](https://d1.awsstatic.com/builderslibrary/pdfs/leader-election-in-distributed-systems.pdf) bàn về quyền leader, thời gian trôi cục bộ và chuyển quyền do người vận hành trong các hệ RDBMS. Điều này hỗ trợ lựa chọn chuyển quyền có kiểm soát khi phạm vi chưa có cơ chế tự cách ly writer.
- [Google, The Chubby lock service, mục 2.4](https://storage.googleapis.com/gweb-research2023-media/pubtools/4444.pdf) mô tả sequencer được phía nhận kiểm tra để từ chối yêu cầu cũ. Bài học áp dụng là quyền phải được kiểm tra tại nơi thực thi, không coi lời tự nhận leader hay số epoch ở một máy là hàng rào toàn hệ thống.
- [GitHub, October 21 post-incident analysis](https://github.blog/news-insights/company-news/oct21-post-incident-analysis/) ghi nhận lịch sử ghi khác nhau sau phân vùng và chuyển primary giữa các địa điểm. Áp dụng nguyên tắc bảo toàn lịch sử và đối soát trước khi mở lại, không suy ra rằng mọi cơ chế chuyển quyền tự động đều sai.
- [etcd, Tuning](https://etcd.io/docs/v3.6/tuning/) bàn về độ trễ mạng/đĩa và lựa chọn heartbeat/election timeout. Chỉ dùng nguyên tắc đo và dự phòng độ trễ, không chuyển công thức của Raft thành yêu cầu của Bully.

Điều kiện chốt mã bổ sung là có kiểm thử hồi quy thường trực cho cả bốn phản ví dụ, kiểm tra không còn bầu sai vì peer không liên quan bị treo, không nhận kết quả của command khác và có thể đối soát tiếp sau khi mạng phục hồi mà không tạo tác động lặp. Sau đó mới đánh giá tích hợp trên ba máy LAN thật. Các tài liệu tham khảo và kết quả local không thay thế rubric/CLO chính thức của lớp hoặc bảo đảm điểm số.

## Rà soát và sửa mã ngày 01/12/2026

Mã được kiểm tra là working tree trên `baeb87d`, nhánh `feature/huy-database`. Môi trường gồm Windows, .NET 10 trong SDK của dự án, SQL Server Express `SQLEXPRESS` và kết nối TLS loopback. Bộ kiểm thử SQL tạo database tạm có tên riêng và dọn tài nguyên của lần chạy.

| Thay đổi | Hành vi đã kiểm tra | Nội dung bài giảng |
| --- | --- | --- |
| Coordinator xử lý dừng host | Lệnh có thể đã Apply trả UNKNOWN và đóng quyền phục vụ. Lệnh chưa gọi Apply trả CLUSTER_NOT_READY. | ND11 giao tác, ND12 phục hồi |
| Kiểm tra backup | Phản hồi phải đúng nhiệm kỳ, leader và mốc nhật ký đang hỏi. | ND14 nhất quán và nhân bản |
| Pending và từ chối đầu vào | Lưu lịch sử từ chối trước khi mở thao tác ghế, đọc được file v1 cũ, giữ REQUEST_CONFLICT bền vững để điều tra. | ND2 định danh, ND12 truyền thông tin cậy |
| Hết phiên đăng nhập | Tạo kết nối và đăng nhập lại, tra kết quả bằng cùng RequestId. | ND12, ND13 |
| Script catch-up | Mặc định dùng Release, truyền đúng config/request, kiểm tra thiếu DLL trước khi đọc cấu hình admin. | Hỗ trợ quy trình phục hồi ND12 |
| Thiết kế và phân công | Ba máy, mỗi máy một Host/SQL/quầy. Bốn thành viên Huy, Gia Quân, Đức An và Văn Khoa. | ND1 kiến trúc, đối chiếu V12 mục 2 |

| Phạm vi kiểm thử | Kết quả |
| --- | --- |
| Build toàn solution Release | PASS, 0 lỗi và 0 cảnh báo |
| 11 executable harness smoke/unit | PASS, mọi harness trả mã thoát 0 |
| Domain/coordinator/replication/wire | 148/148 ca PASS, gồm các ca dừng host và backup sai authority/prefix mới bổ sung |
| K6 controller với SDK thật và cluster mô phỏng | 30/30 ca PASS, gồm mở lại pending và các nhánh bị từ chối |
| SDK K3/K4/K5 | 9/9, 12/12 và 9/9 ca PASS |
| Cluster.Control | 23/23 assertion PASS |
| TLS và TCP | 4/4 ca TLS và 30/30 assertion TCP PASS |
| SQL Apply/append/replay/oracle | PASS, gồm 27 ca nâng cao và 8 ca hồi quy SQL |
| SQL phân trang | PASS, đủ 140 reservation qua hai trang, đúng owner và mốc dữ liệu |
| Host + SQL + peer TLS | PASS, HOLD/CONFIRM/CANCEL, retry, GET_RESULT, lỗi nghiệp vụ và prefix conflict |
| Ba tiến trình Host độc lập | PASS, bootstrap, mất primary, Bully, promotion có bằng chứng fence, catch-up và restart toàn cụm |
| Bootstrap qua mạng | PASS, admin TLS audit và kích hoạt ba participant Host/SQL |
| SQL startup probe của Host | PASS, Host/persistence failures bằng 0 |
| catch-up.ps1 với fixture chỉ có Release | PASS, gọi đúng DLL và kiểm tra thiếu Debug trước khi đọc admin config |

Trong các lượt chạy đầu, sandbox chặn kho khóa Windows và SQL Authentication. Các bộ đó được chạy lại ngoài sandbox và PASS. Ca coordinator từng timeout khi gộp provision chứng thư, tìm primary và lệnh đầu tiên. Test đã được chỉnh để khởi tạo route trước khi đặt vé như luồng mở quầy, giữ deadline mỗi thao tác SDK 10 giây. Lần chạy tiếp xác nhận LOGIN/HOLD qua peer TLS và SQL backup ACK. Ca standalone phát hiện bộ test gọi `dotnet` qua PATH. Test đã dùng đường dẫn runtime đang chạy và cả hai chế độ standalone/remote-bootstrap đã chạy lại thành công.

Các nhóm SQL trước standalone đã chạy PASS trong lượt toàn bộ. Sau khi sửa cách tìm runtime của bộ test, hai chế độ standalone và remote-bootstrap được chạy riêng, tiếp theo là Host SQL probe. Chuỗi chạy này kết thúc với mã thoát 0.

Các lệnh tái lập từ thư mục gốc dự án

```powershell
./scripts/test.ps1 -Configuration Release
. ./scripts/common.ps1
& $DotnetPath run --project tests/integration/De6.Booking.Persistence.Tests -c Release --no-build
& $DotnetPath run --project tests/integration/De6.Booking.Persistence.Tests -c Release --no-build -- --coordinator
& $DotnetPath run --project tests/integration/De6.Booking.Persistence.Tests -c Release --no-build -- --standalone
& $DotnetPath run --project tests/integration/De6.Booking.Persistence.Tests -c Release --no-build -- --remote-bootstrap
& $DotnetPath run --project tests/unit/De6.Host.Persistence.Tests -c Release --no-build -- --sql
```

Log local của lượt này nằm trong `.review/architecture-fixes-final-build.log`, `.review/architecture-fixes-final-tests.log`, `.review/architecture-fixes-sql-final.log`, `.review/coordinator-diagnostic-run.log` và `.review/standalone-final.log`. Thư mục `.review` là tài nguyên kiểm tra local được Git bỏ qua.

Việc nghiệm thu ba máy vật lý tiếp tục theo [TEST_MATRIX](TEST_MATRIX.md) và [cấu hình LAN](../../config/lan/README.md). Cần record các kịch bản tranh ghế, retry, mất primary, phân vùng mạng, SQL dừng, rejoin và restart ở cùng một bản mã. IP S3 và chứng thư LAN đầy đủ được hoàn tất theo hướng dẫn cấu hình trước đợt đó.

Phạm vi học thuật được đối chiếu trong V12 mục 2 với ND1, ND2, ND7, ND11, ND12, ND13 và ND14. Ba cơ chế chính là loại trừ tương hỗ tập trung, Bully và primary-backup. Mã CLO cùng tỷ trọng chấm điểm cần lấy từ đề cương đúng lớp.

## Hồ sơ kiểm tra trước

Mốc kiểm tra: working tree trên `d637abe`, nhánh `feature/gia-quan-domain`.
Môi trường: Windows, .NET 10, SQL Server Express local, TLS loopback. Test tạo
chứng thư riêng cho từng node và ba DB seed có cùng DatasetId. Test dọn tài nguyên
tạm khi kết thúc.

```powershell
dotnet build DoAnHTPT_Nhom9_2026.sln --no-restore
dotnet run --project tests/unit/De6.Domain.UnitTests --no-build
dotnet run --project tests/unit/De6.Cluster.Control.Tests --no-build
dotnet run --project tests/De6.Template.SmokeTests --no-build
dotnet run --project tests/integration/De6.Booking.Persistence.Tests --no-restore
dotnet run --project tests/integration/De6.Booking.Persistence.Tests --no-restore -- --standalone
```

| Luồng đã kiểm tra | Bằng chứng |
| --- | --- |
| Bootstrap local | CLI ghi và đọc lại cùng manifest trên ba DB, sau đó khởi chạy ba tiến trình Host tại các cổng riêng. |
| Đặt vé qua mạng | SDK đăng nhập TLS, HOLD và CONFIRM trả FINAL. GET_RESULT trả reservation cũ và mốc AppliedIndex. SQL xác nhận primary và ít nhất một backup có cùng head hash. |
| Tranh ghế | Ba phiên quầy gửi HOLD cùng ghế. Có một OK_HELD và hai SEAT_BUSY. |
| Backup không sẵn sàng | Primary trả CLUSTER_NOT_READY, LastAppliedIndex không đổi. |
| Mất ACK sau commit | Primary trả UNKNOWN và đóng gate. Gửi lại đúng event nhận ACK, nâng Stable. Backup vẫn chỉ có một log entry. |
| Mở lại pending store | Quầy mở lại store sau khi chưa lưu kết quả, tra đúng RequestId qua TLS và xóa pending sau FINAL. |
| Primary dừng | Heartbeat hết hạn, Bully ghi nhận S2 là ứng viên. Gửi HOLD tới S2 vẫn bị từ chối. |

Kết quả này ghi nhận các ca local đã chạy. Cần kiểm thử WinForms trực tiếp, cài
quy trình fencing/promotion/rejoin và hoàn tất các record trong TEST_MATRIX.md
trước nghiệm thu cuối.
