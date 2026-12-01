# K6 — UI WinForms và demo ba quầy (Văn Khoa)

Trạng thái: **mã đã viết, bằng chứng chạy trên máy nhóm CHƯA CÓ.** Bảng record cuối trang để trống cho đến khi chạy thật.
Mọi lần chạy bằng `--demo` dùng **cụm giả lập (FAKE)**, không chứng minh FINAL bền vững, nhân bản hay chịu lỗi (V12 mục 20); không ghi PASS cho T01–T36 từ các lần chạy này.

## Phạm vi đã làm

| Yêu cầu K6 (Phan_Cong_Nhom9.md) | Nơi cài |
| --- | --- |
| Hiển thị 10 ghế AVAILABLE/HELD/SOLD (nhãn + màu + hoa văn) | `SeatTile.cs`, `MainForm.cs` |
| Trạng thái pending/UNKNOWN tách riêng khỏi ghế đã xác nhận | `SeatCell.Pending` + nhãn cam trên ô ghế, bảng "Lệnh chờ kết quả" |
| Danh sách giữ ghế của chính quầy | `BookingController.MyReservations` |
| Chỉ báo thành công khi nhận FINAL hợp lệ | `BookingController.ApplyOutcomeAsync` (chỉ `Final` đặt `Last`) |
| Restart client, khôi phục pending, tra cùng RequestId | `BookingController.StartAsync` → `ReadPendingAsync` → `ResolveAsync` |
| Mỗi quầy có config/login/pending riêng | `config/lan/cN.json`, `LoginForm`, `data/clients/cN/` + khóa file |
| Ghi trace và số liệu | `data/clients/cN/evidence/trace-*.log`, nút "Xuất số liệu" → `metrics-*.json` |

Logic nằm ở `src/De6.Client.Sdk/Booking/` (build và test được ngoài Windows); WinForms chỉ vẽ. Cụm giả lập ở `src/De6.Client.Simulation/`.

## Chạy

```powershell
./scripts/start-client.ps1 -ClientId 1 -Check          # kiểm cấu hình
./scripts/start-client.ps1 -ClientId 1 -Configuration Release -NoBuild
./scripts/start-client.ps1 -ClientId 2 -Configuration Release -NoBuild # trên máy S2
./scripts/test.ps1 -Configuration Release              # gồm bộ test K6 (De6.Client.K6.Tests)
```

Các lệnh hiện dùng LAN. Đăng nhập tài khoản A/B/C với mật khẩu đã provision; chờ đủ ba IP, TLS và bootstrap theo config/lan/README.md trước khi kiểm thử.
Cấu hình pin được script đọc từ config/lan/secrets-client-pins.json. Xem [hướng dẫn LAN](../../config/lan/README.md).

## Kịch bản demo

| Mã | Thao tác | Kết quả cần thấy |
| --- | --- | --- |
| D1 | Cả ba quầy cùng chọn ghế 5 và bấm Giữ ghế | Một quầy nhận `OK_HELD`; hai quầy `SEAT_BUSY`. Ghế hiện HELD "của tôi" ở quầy thắng, HELD sọc ở quầy kia |
| D2 | Quầy thắng bấm Xác nhận mua | `OK_SOLD`, ghế SOLD ở cả ba quầy sau lần làm mới kế tiếp |
| D3 | Thử mất response trong môi trường kiểm thử có kiểm soát khi gửi Giữ ghế | SDK tra GET_RESULT với cùng RequestId; chỉ có một event |
| D4 | Ngắt kết nối quầy trong lúc gửi, sau đó nối lại LAN và kiểm tra lệnh chờ | UNKNOWN giữ pending, tra cùng RequestId để nhận FINAL khi có kết quả |
| D5 | Lặp D4, đóng quầy khi còn UNKNOWN, mở lại | Log "Khôi phục 1 lệnh pending", rồi FINAL cùng RequestId, không tạo event thứ hai |
| D6 | Mở lần hai cùng quầy khi quầy đang chạy | Báo pending store đang được dùng (khóa file, T34) |

## Mẫu ghi record (điền khi chạy thật)

| Kịch bản | Ngày/giờ | Commit SHA | File trace | Số liệu (gửi / FINAL / UNKNOWN / p95 ms) | Kết quả thực tế |
| --- | --- | --- | --- | --- | --- |
| D1 | — | — | — | — | CHƯA CHẠY |
| D2 | — | — | — | — | CHƯA CHẠY |
| D3 | Thử mất response trong môi trường kiểm thử có kiểm soát khi gửi Giữ ghế | SDK tra GET_RESULT với cùng RequestId; chỉ có một event |
| D4 | Ngắt kết nối quầy trong lúc gửi, sau đó nối lại LAN và kiểm tra lệnh chờ | UNKNOWN giữ pending, tra cùng RequestId để nhận FINAL khi có kết quả |
| D5 | — | — | — | — | CHƯA CHẠY |
| D6 | — | — | — | — | CHƯA CHẠY |

## Giới hạn và phụ thuộc còn lại

- Host now supplies TLS client/peer listeners, same-connection login, wire protocols and certificate pins. Physical LAN and UI acceptance still require group evidence.
- Read payloads follow the direct Host snapshot shape. Seats and reservations must match DatasetId/Epoch/AppliedIndex; otherwise the client retries twice, then keeps the board stale and disables commands.
- Lệnh bị cluster trả `REJECTED` vẫn nằm trong pending store (SDK chưa có thao tác xóa); UI hiển thị "BỊ TỪ CHỐI" và không tự thử lại.
- WinForms builds on .NET 10 Windows; logic and real Host gateway tests pass. Interactive UI and physical LAN records remain separate.
