# 🚆 DE6 — Hệ thống bán vé tàu phân tán

**Đồ án Các hệ thống phân tán, PTIT · Nhóm 9 · Giảng viên: ThS. Lê Ngọc Bảo**

Mô phỏng **một chuyến tàu, 10 ghế, ba quầy bán vé và ba server**. Dự án tập trung vào xử lý tương tranh, giao tác, truyền thông tin cậy, nhân bản và phục hồi dữ liệu theo [thiết kế V13](docs/De6_Thiet_Ke_Trien_Khai_V13.md).

**C# / .NET 10** &nbsp; **WinForms** &nbsp; **SQL Server** &nbsp; **TCP / TLS**

[Bắt đầu](#bắt-đầu) · [Hai giao diện](#hai-giao-diện) · [Chạy ba máy](#chạy-trên-ba-máy) · [S3 điều phối LAN](docs/operations/README_LAN_S3.md) · [Kiểm thử](#kiểm-thử-và-bằng-chứng) · [Tài liệu](#tài-liệu) · [Thành viên](#thành-viên)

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

**10 ca được hỗ trợ tự động:** `T07`, `T08`, `T10`, `T11`, `T16`, `T17`, `T18`, `T20`, `T22`, `T29`. Kết quả fixture/loopback và nghiệm thu ba laptop được ghi riêng ở phần bằng chứng.

Phần đo hiệu năng/P01 đang phát triển và đã tạm dừng theo yêu cầu; chưa được nghiệm thu, commit hoặc đưa vào các kết quả kiểm chứng bên dưới.

<details>
<summary><strong>Xem ảnh giao diện đã kiểm thử</strong></summary>

**Quầy bán vé — tra lại cùng mã vé sau khi mở client mới**

![Quầy bán vé WinForms với TicketId lấy lại từ server](docs/testing/evidence/v13/05-ticket-after-client-restart.png)

**Dashboard — kết quả T17 qua ba Agent trên loopback**

![Dashboard LAN với kết quả T17 và trạng thái ba node](docs/testing/evidence/v13-followup/dashboard-lan-pass.png)

Ảnh lấy từ fixture SQL/TLS thật trên một máy. Đây là bằng chứng giao diện và giao thức, chưa phải nghiệm thu ba laptop vật lý.

</details>

## Chạy trên ba máy

### Quy trình nhóm dùng Dashboard — S3 điều phối

**Đọc [quy định LAN theo vai trò S3](docs/operations/README_LAN_S3.md) trước khi bàn giao hoặc chạy demo.** S3 build/xuất một bộ nguồn và Release duy nhất; S1/S2 nhận cùng ZIP, đối chiếu SHA256 và giải nén vào thư mục mới. Cả ba máy chạy từ bộ phát hành bằng **`-NoBuild`**, kể cả S3. Cùng commit chưa bảo đảm cùng nguồn/DLL.

1. S3 dùng `scripts/export-demo-bundle.ps1` để build và xuất thư mục mới ngoài repository, rồi phát hành cùng ZIP cho cả nhóm.
2. S3 mở Dashboard từ bộ vừa xuất bằng `./scripts/start-dashboard.ps1 -NoBuild`, nhập IP thực tế và tạo một phiên LAN chung. Giữ controller/operator trên S3; bàn giao riêng các gói S1/S2/S3 và mật khẩu transfer.
3. Từng máy chạy `./scripts/start-lan-agent.ps1 -NodeId N -PackagePath '<gói node tương ứng>' -NoBuild`. Agent READY mới là kết nối quản lý, chưa bán vé được.
4. S3 Kết nối controller → Chuẩn bị ca mới → kiểm tra ba Host RECOVERING → xác nhận Bootstrap cho ca seed mới → chờ một PrimaryReady và hai BackupReady.
5. Nhóm mở quầy với config/pin/tài khoản của **đúng ca đang chạy**. Ca bán vé tay và ca tự động dùng dữ liệu riêng; không phát sinh giao dịch ngoài kịch bản tự động.

Nếu Dashboard báo khác `.cs/.ps1/.sln` hoặc DLL/EXE/JSON runtime, giữ bằng chứng và dùng lại nguyên bộ phát hành; không đổi hash hoặc tự build trên từng máy. Nếu đổi IP, phải kiểm tra membership, SAN và pin đồng bộ. Không chạy Host bằng `config/lan` xen vào ca Agent đang điều khiển.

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
