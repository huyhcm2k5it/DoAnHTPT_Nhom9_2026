# Đồ án HTPT — Nhóm 9

Mô phỏng bán vé một chuyến tàu 10 ghế theo [đặc tả V13](docs/De6_Thiet_Ke_Trien_Khai_V13.md): coordinator tập trung, Bully chọn ứng viên và primary-backup đồng bộ. Repo: [DoAnHTPT_Nhom9_2026](https://github.com/huyhcm2k5it/DoAnHTPT_Nhom9_2026).

## Trạng thái hiện tại

Host đã ghép coordinator, transaction SQL, TCP/TLS cho quầy và peer, Bully chọn ứng viên và quy trình phục hồi bằng manifest. Quầy WinForms dùng SDK thật để đăng nhập, đọc mười ghế, HOLD/CONFIRM/CANCEL, lưu pending và tra kết quả. Mỗi Host khởi động ở RECOVERING với quyền phục vụ đóng; cần bootstrap/phục hồi đúng quy trình trước khi bán. FINAL yêu cầu primary và ít nhất một backup lưu bền vững cùng event/result. Bully không tự cấp quyền ghi.

Hướng dẫn vận hành hiện hành nằm trong [Recovery V13](docs/operations/RECOVERY_V13.md). Kết quả build, unit, SQL, TLS và ba tiến trình Host trên một máy được ghi riêng trong [bằng chứng local](docs/testing/LOCAL_INTEGRATION_EVIDENCE.md). Nghiệm thu ba máy LAN thật vẫn cần record [T01–T36](docs/testing/TEST_MATRIX.md).

Đích triển khai là ba server có ba SQL Server 2022 độc lập và ba quầy A/B/C. Máy kiểm thử Persistence hiện là SQL Server 2025 Express, chưa xác nhận riêng trên engine 2022; build và chạy kiểm tra bộ khung hiện tại không cần cơ sở dữ liệu.

Hướng dẫn phần Huy: [chạy H1–H4 và xem database trong SSMS](docs/implementation/HUY_WEEK1_RUNBOOK.md), [oracle/rebuild tuần 2](docs/implementation/HUY_WEEK2_RUNBOOK.md), và [hồ sơ hoàn tất H1–H6 kèm kết quả kiểm chứng](docs/implementation/HUY_COMPLETION_RECORD.md). SQL test riêng: `scripts/test-huy-sql.ps1`.

## Bản sửa V13 — 07/12/2026

Giữ ghế mới **60 giây**; hết hạn được primary ghi/nhân bản thành EXPIRED. CONFIRM quá hạn không phát vé; countdown client không tự giải phóng. MainForm hiển thị full TicketId, sao chép và tra lại từ server sau restart. Lỗi completion cũ phá Maintenance được chặn bằng serving generation; SQL startup có retry SELECT-only hữu hạn, không retry mutation.

**Binary mới cần schema3.** Database LAN đang dùng chưa được nâng trong lượt sửa code; thực hiện backup, dừng Host cũ và nâng đồng bộ theo [Recovery V13](docs/operations/RECOVERY_V13.md) trước khi chạy. Không reset data hoặc dùng seed Bootstrap để thay recovery. Event/result v1 và legacy holds NULL được giữ nguyên.

Kết quả cụ thể: [kiểm chứng bản sửa](docs/testing/V13_VERIFICATION.md). [Word V13](docs/De6_Thiet_Ke_Trien_Khai_V13.docx) · [PDF V13](docs/De6_Thiet_Ke_Trien_Khai_V13.pdf). Còn nghiệm thu ba laptop thật; hardening ngoài ba lỗi được ghi tại thiết kế mục15.3.

Lượt rà sâu màn giám sát và các luồng SQL/TLS/tương tranh, bán hết10ghế, HOLD qua đổi Primary, hủy/cleanup và MainForm: [kết quả và cách chạy lại](docs/testing/ALL_FLOWS_REVIEW_2026-12-07.md). Có sửa độ ổn định của harness/status observation và hiển thị bước LAN; không đổi ba thuật toán chính hoặc deadline giữ60giây.

## Chuẩn bị và kiểm tra nhanh

Dùng Windows, PowerShell và .NET SDK **10.x**. `global.json` đặt mốc `10.0.100`, `rollForward=latestFeature`, không dùng prerelease; môi trường kiểm chứng bộ khung dùng **10.0.404**. Không cần cài SDK toàn máy nếu đã có bản cục bộ tại `.tools/dotnet/dotnet.exe`. Các script tìm `dotnet` trong PATH trước, rồi dùng đường dẫn cục bộ này. Thư mục `.tools/` không đưa vào Git. Chạy từ thư mục repo:

```powershell
# Kiểm tra SDK đang có; hoặc dùng .\.tools\dotnet\dotnet.exe --info
dotnet --info
.\scripts\build.ps1
.\scripts\test.ps1

.\scripts\start-server.ps1 -NodeId 1 -Check
.\scripts\start-server.ps1 -NodeId 2 -Check
.\scripts\start-server.ps1 -NodeId 3 -Check
.\scripts\start-client.ps1 -ClientId 1 -Check
.\scripts\start-client.ps1 -ClientId 2 -Check
.\scripts\start-client.ps1 -ClientId 3 -Check
```

`test.ps1` build solution rồi chạy smoke, Control/Election và Domain harness. Đây là các executable harness, không được `dotnet test` tự khám phá. `test-huy-sql.ps1` kiểm tra Persistence/Host trên SQL Server thật bằng các database tạm. `-Check` xác minh cấu hình rồi thoát, không mở giao diện hoặc tạo dịch vụ bán vé. Mỗi script trả exit code để phát hiện lỗi. Nếu chưa có SDK ở cả PATH lẫn `.tools/dotnet/`, cài/giải nén SDK .NET 10 tương thích trước khi chạy; script không tự cài phần mềm hay đổi execution policy.

Mở từng terminal riêng để quan sát tiến trình:

```powershell
.\scripts\start-server.ps1 -NodeId 1
.\scripts\start-server.ps1 -NodeId 2
.\scripts\start-server.ps1 -NodeId 3
.\scripts\start-client.ps1 -ClientId 1
.\scripts\start-client.ps1 -ClientId 2
.\scripts\start-client.ps1 -ClientId 3
```

Chạy đúng lệnh NodeId/ClientId tương ứng trên từng máy. Script mặc định đọc config/lan và tự lấy file TLS secrets cùng thư mục. Khi đủ IP, TLS và SQL, khởi động ba Host rồi chạy recovery Bootstrap theo config/lan/README.md.

## Nếu PowerShell chặn file script

Không cần đổi chính sách bảo mật để kiểm tra bộ khung. Từ thư mục repo, có thể chạy trực tiếp CLI (cần `dotnet` trên PATH; nếu dùng SDK cục bộ thì thay `dotnet` bằng `& .\.tools\dotnet\dotnet.exe`):

```powershell
dotnet restore DoAnHTPT_Nhom9_2026.sln --configfile scripts/nuget-template.config
dotnet build DoAnHTPT_Nhom9_2026.sln --no-restore
dotnet run --project tests/De6.Template.SmokeTests --no-restore
dotnet run --project src/De6.Server.Host --no-restore -- --config config/lan/s1.json --check
dotnet run --project src/De6.Client.WinForms --no-restore -- --config config/lan/c1.json --check
```

## Cấu trúc thư mục

```text
DoAnHTPT_Nhom9_2026/
├── src/
│   ├── De6.Contracts/            # DTO, ID, cấu hình, canonical bytes dùng chung
│   ├── De6.Transport.Tcp/        # TCP/TLS, framing, kết nối và dispatcher
│   ├── De6.Booking.Domain/       # Quyết định nghiệp vụ và coordinator
│   ├── De6.Booking.Persistence/  # SQL Apply, snapshot, log và projection
│   ├── De6.Cluster.Election/     # Bully chọn ứng viên
│   ├── De6.Cluster.Replication/  # APPEND_APPLY, ACK, catch-up/replay
│   ├── De6.Cluster.Control/      # Authority gate, fencing, manifest, recovery
│   ├── De6.Server.Host/          # Composition root và vòng đời server
│   ├── De6.Client.Sdk/           # Routing, retry, pending và reconnect
│   └── De6.Client.WinForms/      # Giao diện 10 ghế và trạng thái quầy
├── tests/
│   ├── De6.Template.SmokeTests/  # Harness kiểm tra bộ khung, chạy bằng test.ps1
│   ├── unit/                    # Khu vực test đơn vị dự kiến
│   ├── integration/             # Khu vực test SQL/đa tiến trình dự kiến
│   └── fault-injection/         # Khu vực test điểm lỗi dự kiến
├── scripts/                     # Build, test, start-server, start-client
├── config/
│   └── lan/                     # Ba máy LAN, mỗi máy một server và database
├── database/
│   ├── schema/                  # Hợp đồng schema3, nâng qua migration
│   ├── migrations/              # Migration có phiên bản tương lai
│   ├── seed/                    # Seed dataset dùng chung tương lai
│   └── oracle/                  # Truy vấn chứng minh bất biến tương lai
├── docs/
│   ├── team/                    # Phân công và quy trình Git
│   ├── testing/                 # Ma trận và mẫu ghi bằng chứng
│   ├── report/                  # Năm phần lý thuyết gắn với code của từng người
│   └── validation/              # Kiểm tra mô hình thiết kế, không thay test triển khai
├── .github/workflows/           # CI Windows: build + smoke, không deploy
├── .tools/                      # SDK cục bộ, không commit
├── global.json                  # Khóa SDK .NET 10
├── Directory.Build.props        # Thuộc tính build dùng chung
└── DoAnHTPT_Nhom9_2026.sln       # Solution
```

Các thư mục module có hướng dẫn sở hữu và liên kết thiết kế V13. SQL/schema3 và các bộ kiểm thử đã triển khai có kết quả riêng trong hồ sơ kiểm chứng; sự tồn tại một thư mục hoặc CI smoke không thay cho nghiệm thu LAN. Tài liệu V11 giữ để tham khảo lịch sử; triển khai theo V13 và `APPEND_APPLY`, không ghép PREPARED/COMMITTED của V11.

## Cấu hình LAN

| Môi trường | Server | Client | Điều cần giữ |
| --- | --- | --- | --- |
| LAN | `config/lan/`; ba IP máy thật, mỗi server client 9001 và peer 9100 | Danh sách ba endpoint theo IP thật | Sửa IP mẫu trước dùng; không dùng loopback để nối máy khác |

Ba máy LAN chạy S1/de6_S1, S2/de6_S2 và S3/De6_Lan_S3. IP lần lượt là 10.251.30.123, 10.251.30.127 (Khoa) và 10.251.30.125 (Quân). Mỗi máy có thể mở quầy C1/A, C2/B hoặc C3/C tương ứng. Host kết nối SQL trên cùng máy, còn client/peer dùng TLS qua LAN. Xem config/lan/README.md để cài đặt và phân phối bộ TLS chung khớp các IP này trước khi khởi động cụm.

## Thành viên và quy tắc tích hợp

| Người | Phần chính | Nhánh |
| --- | --- | --- |
| Huy | SQL/Persistence, oracle; điều phối tích hợp | `feature/huy-database` |
| Gia Quân | Domain, coordinator và dedup | `feature/gia-quan-domain` |
| Đức An | Bully, Cluster.Control và quyền phục vụ | `feature/duc-an-election` |
| Văn Khoa | Client.Sdk, pending và WinForms | `feature/van-khoa-client` |

**Bốn thành viên hiện tại đều trực tiếp viết code, test và bàn giao phần của mình.** Không ai chỉ làm báo cáo, QA hay tích hợp. Huy phụ trách SQL/Apply và receiver; Gia Quân phụ trách Domain/Contracts và sender; Đức An phụ trách Bully, Control và xác thực peer; Văn Khoa phụ trách SDK/UI, framing TCP và kết nối client. Mỗi người bàn giao luồng chức năng, test, reviewer và phần lý thuyết gắn với code.

Mỗi người tạo PR từ nhánh feature vào `develop`, được reviewer module liên quan duyệt sau build/smoke và test có bằng chứng. `main` chỉ nhận PR phát hành từ `develop` sau các cổng nghiệm thu. Không push thẳng `main`; không tự sửa hợp đồng chung ở một module. Nếu remote chưa có `develop`, trưởng nhóm phải công bố nhánh này trước khi thành viên checkout. Xem [quy trình Git](docs/team/Git_Workflow.md) để có lệnh đầy đủ.


Mỗi người đồng thời phụ trách lý thuyết gắn với code và demo: Huy — ACID/tương tranh (ND11; sách Nguyễn Xuân Anh 2014 mục 2.5/2.5.1/2.5.3, tr. 74–77); Gia Quân — loại trừ tập trung và primary-backup (ND7/ND14; mục 2.3.3.1, tr. 56–57 và 2.8.5.2, tr. 106–107); Đức An — Bully và phục hồi (ND7/ND12; mục 2.3.5.1, tr. 59 và 2.6.6, tr. 88); Văn Khoa — RPC/định danh/khách-chủ tin cậy (ND2/ND12; mục 2.1.2, tr. 25–29; 2.2.1, tr. 34; 2.6.3, tr. 82–84). Số trang là trang in trong sách đã đối chiếu. Mỗi phần bảo vệ trình bày giả thiết, các bước, bất biến, giới hạn, trace và demo module mình code. Cả bốn cùng hiểu coordinator, Bully và primary-backup. Xem [phân công](docs/team/Phan_Cong_Nhom9.md).

## Bàn giao và nghiệm thu

[Phân công chi tiết](docs/team/Phan_Cong_Nhom9.md) nêu đầu vào/đầu ra, 6 bước mỗi người, reviewer và Definition of Done từng module. Thứ tự tích hợp là G0 hợp đồng → G1 Domain/SQL/coordinator → G2 primary+backup thật → G3 ba node → G4 recovery/client/lỗi → G5 báo cáo và demo. G1 không đủ để tuyên bố FINAL hoặc chịu lỗi.

Bản Word phân công bốn thành viên, chia theo hai tuần và ghi rõ đầu việc, file/API, cách tự kiểm, bàn giao, reviewer và lý thuyết nằm tại [Phân công nhiệm vụ nhóm 9](docs/team/Phan_Cong_Nhiem_Vu_Nhom9_4_Thanh_Vien.docx). Bản Markdown có cùng nội dung chi tiết tại [docs/team/Phan_Cong_Nhom9.md](docs/team/Phan_Cong_Nhom9.md).

Mỗi module chỉ hoàn tất khi build được, hợp đồng V13 thống nhất, có test/oracle phù hợp và được reviewer xác nhận. Từng mã [T01–T36](docs/testing/TEST_MATRIX.md) phải có [record bằng chứng](docs/testing/TEST_RECORD_TEMPLATE.md): commit SHA, dataset, cấu hình, log ba node, SQL oracle và sự khác nhau giữa LocalApplied, Stable, FINAL. Tất cả test nghiệp vụ trong ma trận bắt đầu ở trạng thái **CHƯA CHẠY**; CI smoke thành công không đổi trạng thái này.

## Báo cáo lý thuyết gắn với code

Các phần lý thuyết và phụ lục tích hợp theo ND2/ND7/ND10/ND11/ND12/ND14 nằm trong các file dưới đây. Mỗi thành viên cần phân biệt nội dung khung còn phải hoàn thiện với record thực nghiệm đã chạy trong bằng chứng local.

- Huy: [file báo cáo riêng](docs/report/01_huy_giao_tac.md).
- Gia Quân: [file báo cáo riêng](docs/report/02_gia_quan_loai_tru.md).
- Đức An: [file báo cáo riêng](docs/report/03_duc_an_bully.md).
- Huy, Gia Quân và Đức An: [khung báo cáo primary-backup và phục hồi](docs/report/04_primary_backup_phuc_hoi.md).
- Văn Khoa: [file báo cáo riêng](docs/report/05_van_khoa_truyen_thong.md).


## Nền tảng độ tin cậy ngày 01/12/2026

- Heartbeat từng peer chạy độc lập với vòng phát hiện lỗi. Peer mất mạng không chặn peer khỏe; vẫn giữ điều kiện fence/đối soát khi chuyển primary.
- BookingCommandCodec dùng chung giữa Contracts, Host và pending SDK. Identity/hash phải khớp payload cả khi lưu mới và mở lại pending v1.
- GET_RESULT gửi CommandHash, FINAL lookup phải kèm hash khớp. ID dùng lại với command khác báo REQUEST_CONFLICT và giữ pending để điều tra. Nâng Host/SDK cùng build; BusinessResult v1 và dữ liệu SQL giữ nguyên.
- Sau UNKNOWN, một worker đối soát đúng event với backoff có trần và jitter. Receipt sai không mở gate, conflict/freeze/đổi authority dừng quyền đối soát cũ. Log và status có số liệu hàng đợi/đối soát.

Bộ hồi quy L01–L06 và kiểm tra lịch sử nghiệp vụ hữu hạn bổ sung cho ma trận LAN. Xem [V13 mục 20.1](docs/De6_Thiet_Ke_Trien_Khai_V13.md#201-kiểm-thử-hồi-quy-bổ-sung-khi-rà-kiến-trúc) và [record chạy thực](docs/testing/LOCAL_INTEGRATION_EVIDENCE.md). Các điều chỉnh hỗ trợ định danh, tiến trình/luồng, giao tác, chịu lỗi và nhân bản trong môn; ba cơ chế trọng tâm giữ nguyên.
