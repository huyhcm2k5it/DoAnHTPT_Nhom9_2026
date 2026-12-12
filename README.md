# 🚆 DE6 — Hệ thống bán vé tàu phân tán

**Đồ án Các hệ thống phân tán, PTIT · Nhóm 9 · Giảng viên: ThS. Lê Ngọc Bảo**

Mô phỏng **một chuyến tàu, 10 ghế, ba server và các quầy C1/A, C2/B, C3/C**, có thể thêm **C4/D trên máy chỉ chạy client**. Dự án tập trung vào xử lý tương tranh, giao tác, truyền thông tin cậy, nhân bản và phục hồi dữ liệu theo [thiết kế V13](docs/De6_Thiet_Ke_Trien_Khai_V13.md).

Máy thứ tư nhận gói C4 xuất từ Dashboard, cài .NET Desktop Runtime 10 x64 rồi mở `Run.cmd`; không cần SQL hoặc Agent. Xem [hướng dẫn S3 bàn giao và An chạy C4](docs/operations/CLIENT_C4.md). Phiên mới hỗ trợ A/B/C/D; phiên cũ A/B/C tiếp tục dùng được.

**C# / .NET 10** &nbsp; **WinForms** &nbsp; **SQL Server** &nbsp; **TCP / TLS**

[Bắt đầu](#bắt-đầu) · [Hai giao diện](#hai-giao-diện) · [Chạy ba máy](#chạy-trên-ba-máy) · [LAN nhanh, đổi IP](docs/operations/LAN_QUICKSTART.md) · [Kiểm thử](#kiểm-thử-và-bằng-chứng) · [Tài liệu](#tài-liệu) · [Thành viên](#thành-viên)

---

## Tổng quan

| Nội dung | Phạm vi triển khai |
| :--- | :--- |
| Nghiệp vụ | Chọn ghế, giữ chỗ, xác nhận mua mô phỏng, hủy giữ và tra mã vé |
| Thời hạn giữ | **60 giây** cho HOLD mới; server lưu deadline, retry/restart không gia hạn |
| Cụm dữ liệu | Ba Host; mỗi Host dùng SQL trên chính máy đó |
| Điều phối | Một Primary phục vụ ghi; các Backup nhận bản sao |
| Thành công bền vững | Chỉ công bố **FINAL** khi Primary và ít nhất một Backup cùng lưu event/result |
| Phục hồi | Bully chọn ứng viên; operator kiểm fencing, lịch sử và manifest trước khi cấp quyền |
| Giao diện | Quầy bán vé WinForms và dashboard giám sát/kiểm thử |

**Ba cơ chế trọng tâm:** điều phối tập trung, bầu chọn Bully và nhân bản Primary–Backup đồng bộ. SQL transaction, TLS, RequestId và log hỗ trợ triển khai, kiểm chứng những nội dung này.

### Luồng bán vé

```mermaid
flowchart LR
    A[Ghế AVAILABLE] -->|HOLD| H[Giữ chỗ HELD · 60 giây]
    H -->|CONFIRM trước hạn| S[Ghế SOLD · cấp TicketId]
    H -->|CANCEL| C[Lưu lịch sử CANCELLED]
    H -->|EXPIRE tại server| E[Lưu lịch sử EXPIRED]
    C --> A
    E --> A
    S --> V[Tra lại mã vé theo quầy]
```

- **Hủy giữ** giải phóng lượt giữ chưa mua. Vé đã bán được giữ nguyên.
- Countdown về 0 chờ server công bố trạng thái; client không tự mở ghế.
- Timeout hoặc mất phản hồi có thể dẫn tới **UNKNOWN**. Quầy giữ RequestId và tra lại kết quả.
- `CONFIRM` mô phỏng chốt bán tại quầy. Chuyển tiền thật, hoàn tiền, nhiều chuyến/chặng và QR soát vé nằm ngoài phạm vi hiện tại.

## Bắt đầu

### 1. Chuẩn bị môi trường

| Thành phần | Khi nào cần |
| :--- | :--- |
| Windows và PowerShell | Chạy ứng dụng WinForms và các script dự án |
| .NET SDK 10.x | Build và chạy mã nguồn; môi trường đã kiểm dùng **10.0.404** |
| SQL Server Database Engine | Mỗi máy chạy Host có một SQL local; bộ demo Agent dùng instance `SQLEXPRESS` |
| SSMS | Xem dữ liệu và kết quả SQL; SSMS là công cụ quản trị, không thay Database Engine |

Máy chỉ mở quầy bán vé kết nối tới cụm qua TCP/TLS, không cần SQL local. Bộ kiểm thử SQL đã chạy trên **SQL Server 2025 Express**; chưa xác nhận riêng trên engine 2022.

Chạy các lệnh từ thư mục gốc repository. Script tìm `dotnet` trên PATH, rồi dùng `.tools/dotnet/dotnet.exe` nếu có. `global.json` chọn .NET 10 với `rollForward=latestFeature`.

Nếu dùng SDK cục bộ, đặt môi trường cho terminal trước khi mở Dashboard/Agent:

```powershell
$env:DOTNET_ROOT = (Resolve-Path .tools/dotnet).Path
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
```

```powershell
# Build Release
./scripts/build.ps1 -Configuration Release

# Build và chạy smoke/unit; không cần SQL cho nhóm kiểm tra này
./scripts/test.ps1 -Configuration Release

# Kiểm tra cấu hình S1/C1 rồi thoát
./scripts/start-server.ps1 -NodeId 1 -Check -Configuration Release -NoBuild
./scripts/start-client.ps1 -ClientId 1 -Check -Configuration Release -NoBuild
```

> **Trước khi chạy cụm V13:** binary yêu cầu **schema3**. Sao lưu và nâng đồng bộ theo [runbook migration/recovery](docs/operations/RECOVERY_V13.md). Host startup chỉ kiểm tra SQL, không tự migration. Giữ nguyên dữ liệu và hoàn tất recovery đang dở bằng phiên bản phù hợp trước khi nâng.

### 2. Mở ứng dụng

Sau khi build Release:

```powershell
# Quầy C1, tài khoản A — mở cửa sổ đăng nhập
./scripts/start-client.ps1 -ClientId 1 -Configuration Release -NoBuild

# Màn giám sát và kiểm thử
./scripts/start-dashboard.ps1 -NoBuild
```

Mở được cửa sổ đăng nhập chưa có nghĩa cụm đã sẵn sàng bán vé. Client cần cấu hình, server pins, tài khoản quầy và Primary có quyền phục vụ. Thông tin đăng nhập được cấp qua bộ cấu hình cục bộ của nhóm.

## Hai giao diện

| Giao diện | Chức năng | Hướng dẫn |
| :--- | :--- | :--- |
| **Quầy bán vé** | Đăng nhập; sơ đồ 10 ghế; giữ/hủy/xác nhận mua; countdown; pending và tra lại TicketId | [Luồng client](src/De6.Client.WinForms/README.md) |
| **Giám sát và kiểm thử** | Vai trò/SQL/epoch/K của S1–S3; các bước kiểm thử; PASS/FAIL/BLOCKED; báo cáo bằng chứng | [Dashboard Local](docs/operations/DEMO_CONTROL_LOCAL.md), [Dashboard LAN](docs/operations/DEMO_CONTROL_LAN.md) |

Dashboard có hai tab **Local · một máy** và **LAN · ba máy**. Ở tab LAN:

- **Cụm hiện tại · chỉ theo dõi:** xem trạng thái; ngắt theo dõi giữ Host chạy.
- **Bộ demo LAN · điều khiển qua agent:** chạy ca có gây lỗi, đối soát và phục hồi. Mỗi ca tạo database thử riêng trên từng máy, giữ nguyên database trước đó.

Tra mã demo, mã kỹ thuật và kết quả cần quan sát trong [ma trận kiểm thử](docs/testing/TEST_MATRIX.md). Khi trình bày, dùng T01–T15. Script, tệp JSON và đường dẫn bằng chứng dùng mã kỹ thuật cũ. Ví dụ, T10 trên Dashboard tương ứng T16 trong log.

**Bộ demo chính thức có 15 ca** theo [ma trận kiểm thử](docs/testing/TEST_MATRIX.md):

- **10 ca Dashboard:** `T06`, `T07`, `T08`, `T09`, `T10`, `T11`, `T12`, `T13`, `T14`, `T15`.
- **5 ca thao tác tay:** `T01`, `T02`, `T03`, `T04`, `T05`; xem [hướng dẫn thực hiện](docs/testing/MANUAL_DEMO_TESTS.md). Người chạy ghi record, chế độ thủ công không tự báo PASS.

Các test unit/SQL/TLS/expiry vẫn là hồi quy kỹ thuật hỗ trợ. Kết quả fixture/loopback và nghiệm thu ba laptop được ghi riêng ở phần bằng chứng; các báo cáo cũ giữ nguyên mã và kết quả lịch sử.

Tab Hiệu năng là công cụ đo bổ trợ, không thêm mã test vào bộ 15 ca demo. Phạm vi và bằng chứng đo được ghi riêng trong [hướng dẫn benchmark](docs/testing/BENCHMARK_DASHBOARD.md).

<details>
<summary><strong>Xem ảnh giao diện đã kiểm thử</strong></summary>

**Quầy bán vé — tra lại cùng mã vé sau khi mở client mới**

![Quầy bán vé WinForms với TicketId lấy lại từ server](docs/testing/evidence/v13/05-ticket-after-client-restart.png)

**Dashboard — kết quả demo T11 (ảnh cũ ghi T17) qua ba Agent trên loopback**

![Dashboard LAN với kết quả demo T11 (mã kỹ thuật T17) và trạng thái ba node](docs/testing/evidence/v13-followup/dashboard-lan-pass.png)

Ảnh lấy từ fixture SQL/TLS thật trên một máy. Đây là bằng chứng giao diện và giao thức, chưa phải nghiệm thu ba laptop vật lý.

</details>

## Chạy trên ba máy

### Quy trình nhóm dùng Dashboard — S3 điều phối

**Cách nhóm chạy hằng ngày: [LAN nhanh, đổi IP](docs/operations/LAN_QUICKSTART.md).** S3 tạo một phiên mới bằng bản ổn định IP và gửi gói khóa nhỏ S1/S2 một lần. Mỗi máy chạy một lệnh với ba IP hiện tại. Script lấy đúng commit S3, build sạch bằng SDK 10.0.404 nếu chưa có, so hash rồi bật Agent; S3 mở Dashboard. Không chuyển ZIP DLL thủ công. Chứng chỉ gắn tên cố định S1/S2/S3, nên đổi Wi-Fi không cần tạo lại khóa cho phiên mới này.

Dashboard **Kết nối** ba Agent → **Chuẩn bị ca mới** → ba Host RECOVERING → xác nhận Bootstrap cho ca seed mới → chờ vai trò phục vụ trước khi mở quầy. Agent READY chỉ chứng minh kênh quản lý, chưa phải bán vé sẵn sàng. Ca bán vé tay và ca tự động dùng dữ liệu riêng.

Nếu nhóm chọn cách chuyển một bản Release thủ công bằng ZIP, xem [quy trình S3 chi tiết](docs/operations/README_LAN_S3.md). Không chạy Host bằng `config/lan` xen vào ca Agent đang điều khiển.

### Cụm Host trực tiếp — cách vận hành riêng

Phần sau dành cho cụm provision trực tiếp qua `config/lan`, không dùng thay bước khởi động của Dashboard/Agent ở trên. Tên DB dưới đây không phải DB của các ca Dashboard; ca Dashboard dùng `De6_DemoLan_<CaseId>_S<N>` và mỗi máy chỉ tạo DB node của mình.

| Máy | Host | SQL local theo cấu hình nhóm | Quầy |
| :--- | :--- | :--- | :--- |
| Máy 1 — Huy | S1 / NodeId 1 | `de6_S1` | C1 / A |
| Máy 2 — Văn Khoa | S2 / NodeId 2 | `de6_S2` | C2 / B |
| Máy 3 — Gia Quân | S3 / NodeId 3 | `De6_Lan_S3` | C3 / C |

Tên database được đọc từ `config/lan/s*.json`; kiểm tra file của từng máy trước khi chạy. Các IP ghi trong repository là cấu hình tại thời điểm chuẩn bị, **không phải IP cố định**. Khi đổi mạng/IP, endpoint và SAN/pin chứng thư phải được provision đồng bộ theo [hướng dẫn LAN](config/lan/README.md).

### Khởi động theo vai

Sau khi đã chuẩn bị SQL/schema3, TLS và cấu hình, mỗi máy mở terminal riêng. Ví dụ **máy S1**:

```powershell
# Terminal 1: chạy Host S1
./scripts/start-server.ps1 -NodeId 1 -ConfigPath config/lan/s1.json -Configuration Release -NoBuild

# Terminal 2: mở quầy C1
./scripts/start-client.ps1 -ClientId 1 -ConfigPath config/lan/c1.json -Configuration Release -NoBuild
```

Máy S2 dùng `NodeId 2`, `ClientId 2`, `s2.json`/`c2.json`; máy S3 dùng các giá trị tương ứng là `3`. Mỗi máy chạy đúng Host của mình.

1. Kiểm IP, firewall, SAN/pin, giờ hệ điều hành và cùng bản build.
2. Khởi động ba Host. Mọi Host boot ở **RECOVERING**, quyền bán vé đóng.
3. Chạy bootstrap/recovery phù hợp theo [runbook V13](docs/operations/RECOVERY_V13.md). Bootstrap chỉ dành cho dataset mới đã được xác minh.
4. Xác nhận một Primary READY, các Backup đủ điều kiện; sau đó đăng nhập các quầy.

| Kết nối | Cổng trong cấu hình LAN |
| :--- | :--- |
| Quầy → Host | TCP/TLS **9001** |
| Host ↔ Host và operator | TCP/TLS **9100** |
| Agent kiểm thử | TCP/TLS **9200**, khi dùng bộ demo LAN |
| Host → SQL | SQL local trên chính máy Host |

Dashboard là tiến trình độc lập với Host. Dừng Host S3 thì dashboard trên cùng laptop vẫn chạy; tắt cả laptop S3 thì dashboard đó cũng tắt. Khi thử tắt máy 3, đặt dashboard trên máy còn hoạt động hoặc máy thứ tư. Primary hiện hành có thể thay đổi sau phục hồi.

## Kiểm thử và bằng chứng

### Trình bày và xem lại 10 ca trên Dashboard LAN

Trong **LAN · ba máy → Cụm & kiểm thử**, chọn ca rồi bấm **Chuẩn bị ca** để chạy mới. Sau khi chuẩn bị, tab **Luồng** giải thích tình huống, kết quả mong đợi và quan sát từng bước. Các thao tác cấp quyền vẫn cần người điều phối xác nhận.

| Ca | Điều cần chỉ ra khi trình bày |
| --- | --- |
| T06 | Hai lần gửi cùng mã, cùng nội dung. Đối chiếu mã lượt giữ từ GET_RESULT và ba bản SQL. UNKNOWN vẫn cần tra cứu. |
| T07 | Đổi ghế hoặc đổi quầy nhưng dùng lại mã. Kiểm tra hai phản hồi REQUEST_CONFLICT. |
| T08 | Đã ghi cục bộ nhưng chưa nhân bản. So sánh K với Stable và kết quả sau khi gỡ chặn. |
| T09 | S1 đã ghi nhưng thiếu ACK. Đối chiếu kết quả trước và sau khi gửi lại. |
| T10 | S3 dừng trước phản hồi. Xem bằng chứng dừng, quyền ghi của S2 và lượt giữ cũ. |
| T11 | Quầy khởi động lại. Đối chiếu yêu cầu chờ đã lưu và kết quả SDK tìm lại. |
| T12 | S2 được đề cử khi chậm hơn S1. Theo dõi đối soát, cấp quyền và S3 tham gia lại. |
| T13 | S1 dừng rồi trở lại. Kiểm tra S3/S2 vẫn phục vụ và dữ liệu cuối ca trên S1. |
| T14 | S3 vẫn chạy khi mất heartbeat. S2 bị từ chối cấp quyền, không phát sinh giao dịch. |
| T15 | Đọc trước và sau Stable. Nếu hết thời gian chờ, xem bằng chứng Host đã nhận yêu cầu đọc. |

- **Đối soát SQL** hiển thị các ảnh chụp dữ liệu đã ghi trong ca. K là chỉ số đã áp dụng cục bộ. So sánh cả HeadHash, Digest và kết quả đối chiếu lịch sử trên ba máy. Lượt giữ có thể đã hết hạn sau 60 giây.
- **Bằng chứng** cho biết mã ca, mã yêu cầu và các giá trị đầy đủ. **Các bước và log** giữ nhật ký vận hành. Mốc DONE xác nhận một bước đã xong. PASS là kết luận của bộ chạy sau khi đối soát cuối ca.
- Vào **LAN · ba máy → Cụm & kiểm thử → Xem lại ca**, chọn một tệp `controller/cases/<profile>/<mã-kỹ-thuật>/<runId>/observations.jsonl`. Có thể xem khi chưa kết nối. Dùng danh sách thả xuống để đổi ca ngay trong màn hình LAN. Dashboard giữ bản bạn chọn và tìm bản ghi có thời gian sửa gần nhất của từng ca khác trong cùng thư mục `cases`. Các ca có thể thuộc các lượt chạy khác nhau. Nếu chỉ có một tệp rời thì danh sách chỉ hiện ca đó.
- **Trước**, **Sau** và **Phát lại** di chuyển giữa các mốc đã ghi. Ba thẻ **BẢN GHI SQL** hiển thị ảnh ban đầu hoặc ảnh SQL đã có ở mốc tương ứng, theo giờ máy xem. Màn hình này chỉ đọc tệp. Chọn **Về điều phối LAN** để xem trạng thái trực tiếp. Chuyển chế độ xem không dừng ca đang chạy.

### Giữ ca cũ khi sửa code

Build trong thư mục làm việc bằng `./scripts/build.ps1 -Configuration Release`. Giữ nguyên thư mục phiên của S3, các gói riêng, `.tools/lan-releases` và database trên từng máy. Các lệnh Run-S1/S2/S3 dùng commit đã ghi trong manifest của gói. Build thường không nâng cấp phiên đã phát cho nhóm.

Để dùng bản mới cho một lần chạy LAN mới, S3 chuẩn bị phiên từ cùng một commit đã chia sẻ và phát lại các gói đúng máy. Muốn trình bày kết quả cũ thì chọn **Xem lại ca**. Nút **Chuẩn bị ca** luôn tạo ca mới.

| Phạm vi | Lệnh hoặc tài liệu |
| :--- | :--- |
| Build, smoke và unit | `./scripts/test.ps1 -Configuration Release` |
| SQL thật, expiry, migration, Host probes | `./scripts/test-huy-sql.ps1 -Configuration Release` |
| Giám sát/điều khiển qua ba Agent | [Kịch bản dashboard LAN](docs/operations/DEMO_CONTROL_LAN.md) |
| Bản sửa V13 ban đầu | [V13 verification](docs/testing/V13_VERIFICATION.md) |
| Rà toàn bộ luồng và hai giao diện | [Báo cáo ngày 07/12/2026](docs/testing/ALL_FLOWS_REVIEW_2026-12-07.md) |
| Nghiệm thu ba laptop | [Ma trận kiểm thử](docs/testing/TEST_MATRIX.md), [mẫu ghi kết quả](docs/testing/TEST_RECORD_TEMPLATE.md) |

Các test là **executable harness**, chạy bằng script/`dotnet run`; `dotnet test` không tự khám phá các harness này. SQL integration cần quyền tạo database fixture trên instance phát triển. Kết quả test trả exit code và được lưu theo đúng phạm vi.

### Kết quả đã ghi nhận

Theo [hồ sơ rà ngày 07/12/2026](docs/testing/ALL_FLOWS_REVIEW_2026-12-07.md):

| Nhóm | Kết quả |
| :--- | :--- |
| Release và smoke/unit | Build 0 warning/error; **12/12 harness PASS** |
| SQL và truyền thông | Full SQL, migration, expiry races PASS; framing **30/30**, TLS K2 **4/4** |
| Quầy bán vé | **45 kiểm tra PASS** với SDK/TLS/SQL thật |
| Dashboard | Local **8/8**, LAN **8/8** kiểm tra PASS |
| Tương tranh/nghiệp vụ | Ba quầy tranh một ghế, CONFIRM/CANCEL tranh nhau, bán hết đúng 10 vé đã kiểm chứng |
| Phục hồi | **4/4 regression PASS**; HOLD qua đổi Primary giữ nguyên deadline và identity |
| Ba laptop LAN thực | **Còn nghiệm thu riêng**, không suy ra từ ba process hoặc ba IP loopback |

Chi tiết từng lượt FAIL/BLOCKED, sửa lỗi harness và kiểm tra cleanup được giữ trong báo cáo; số lượng assertion không thay thế số ca nghiệp vụ đã nghiệm thu. Các hạn chế hardening còn lại được ghi tại mục 15.3 của [thiết kế V13](docs/De6_Thiet_Ke_Trien_Khai_V13.md).

## Kiến trúc và mã nguồn

```text
Quầy WinForms
  └─ Client.Sdk: đăng nhập, routing, pending, retry cùng RequestId
       └─ TCP/TLS → Primary hiện hành
            └─ Coordinator → SQL Apply cục bộ → Replication → Backup SQL
                 └─ Công bố Stable / FINAL sau đủ điều kiện bền vững

Bully + Cluster.Control + operator recovery
  └─ Chọn ứng viên, fencing, đối soát lịch sử, manifest và rejoin
```

| Thư mục | Nội dung |
| :--- | :--- |
| `src/De6.Contracts` | DTO, canonical bytes/hash, định danh và schema version |
| `src/De6.Booking.Domain` | Nghiệp vụ, coordinator, dedup và quy tắc hết hạn |
| `src/De6.Booking.Persistence` | SQL transaction, log/result, snapshot, migration, oracle/replay |
| `src/De6.Cluster.*` | Bully, replication và authority/recovery |
| `src/De6.Transport.Tcp` | Framing, TCP/TLS và xác thực kết nối |
| `src/De6.Server.Host` | Ghép module và vòng đời server |
| `src/De6.Client.*` | SDK, giao diện WinForms và mô phỏng client |
| `src/De6.Demo.*` | Dashboard, Agent, Worker và kịch bản kiểm thử |
| `database/` | Migration, seed, schema và oracle |
| `tests/` | Smoke, unit, integration và bằng chứng kiểm thử |
| `scripts/`, `config/lan/` | Build, chạy/test và cấu hình ba máy |
| `docs/` | Thiết kế, vận hành, kiểm thử, phân công và báo cáo |

Seed, event/result và hash lịch sử được bảo toàn khi nâng V13. FINAL khác LocalApplied; Bully chọn ứng viên khác với cấp quyền Primary. Các ranh giới này được giải thích trong thiết kế và kiểm tra bằng log/SQL.

## Tài liệu

| Bạn cần | Đọc tại đây |
| :--- | :--- |
| Thiết kế hiện hành | [Markdown V13](docs/De6_Thiet_Ke_Trien_Khai_V13.md), [Word](docs/De6_Thiet_Ke_Trien_Khai_V13.docx), [PDF](docs/De6_Thiet_Ke_Trien_Khai_V13.pdf) |
| Cài đặt và chạy LAN | [Cấu hình LAN](config/lan/README.md), [migration/recovery V13](docs/operations/RECOVERY_V13.md) |
| SQL của Huy | [Tuần 1](docs/implementation/HUY_WEEK1_RUNBOOK.md), [tuần 2](docs/implementation/HUY_WEEK2_RUNBOOK.md), [hồ sơ H1–H6](docs/implementation/HUY_COMPLETION_RECORD.md) |
| Phân công nhóm | [Chi tiết bốn thành viên](docs/team/Phan_Cong_Nhom9.md), [bản Word](docs/team/Phan_Cong_Nhiem_Vu_Nhom9_4_Thanh_Vien.docx) |
| Quy trình tích hợp | [Git workflow](docs/team/Git_Workflow.md) |
| Lý thuyết gắn với code | [Huy](docs/report/01_huy_giao_tac.md), [Gia Quân](docs/report/02_gia_quan_loai_tru.md), [Đức An](docs/report/03_duc_an_bully.md), [Văn Khoa](docs/report/05_van_khoa_truyen_thong.md) |
| Biên bản chốt kiểm thử | [Kết quả và giới hạn ngày 11/12](docs/testing/FINAL_DEMO_REVIEW_20261211.md) |
| Benchmark trên Dashboard | [Cách chạy và đọc số đo thật](docs/testing/BENCHMARK_DASHBOARD.md) |
| Nhân bản và phục hồi | [Phần báo cáo chung](docs/report/04_primary_backup_phuc_hoi.md) |

## Thành viên

| Thành viên | Phần phụ trách | Nội dung học gắn với phần làm |
| :--- | :--- | :--- |
| **Hoàng Phú Huy** | SQL/Persistence, Apply, receiver, oracle và tích hợp | Giao tác, tương tranh, lưu bền vững |
| **Nguyễn Gia Quân** | Domain/Contracts, coordinator, dedup và replication sender | Loại trừ tập trung, nhất quán và nhân bản |
| **Nguyễn Kì Đức An** | Bully, Cluster.Control, recovery và peer identity | Bầu cử, quyền phục vụ và chịu lỗi |
| **Đào Văn Khoa** | SDK, pending/reconnect, WinForms và framing TCP | Truyền thông, định danh và client tin cậy |

Mỗi thành viên có phần code, kiểm thử và lý thuyết để trình bày. Cả nhóm cùng nắm luồng coordinator, Bully và Primary–Backup. Đối chiếu bài giảng thầy Bảo và phạm vi PTIT trong thiết kế; CLO/rubric đúng lớp cần lấy từ đề cương chính thức.

## Quy tắc làm việc

- Nhánh chức năng → PR vào **`develop`**; phát hành từ `develop` sang `main` sau nghiệm thu.
- Thay đổi DTO/canonical bytes/schema đi cùng thiết kế, test và review liên quan.
- Giữ `.tools/`, `data/`, `.review/`, file secrets và private key ngoài Git. Chia sẻ bằng chứng đã lọc.
- Khi có lỗi, lưu FAIL/BLOCKED cùng log/checkpoint; chỉ công bố kết quả theo bằng chứng thực chạy.

---

**Mục tiêu của đồ án:** giải thích được vì sao không bán trùng, khi nào được trả FINAL và cách phục hồi dữ liệu sau lỗi, bằng mã nguồn cùng bằng chứng kiểm thử.
