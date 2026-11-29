# De6.Client.WinForms

Owner: Văn Khoa. Giao diện quầy K6, tông trắng và xanh da trời.

- Sơ đồ 10 ghế: nhãn AVAILABLE/HELD/SOLD cùng màu và hoa văn; nhãn cam ĐANG GỬI/UNKNOWN tách riêng khỏi trạng thái ghế đã xác nhận.
- Chỉ báo thành công khi nhận FINAL. Dữ liệu cũ được gắn nhãn "DỮ LIỆU CŨ" và khóa nút thao tác.
- Khởi động lại: khôi phục pending, tra cùng RequestId. Trace/số liệu ghi vào `data/clients/cN/evidence/`.
- Logic nằm trong `De6.Client.Sdk/Booking`; form chỉ hiển thị.

```powershell
./scripts/start-client.ps1 -ClientId 1 -Check
./scripts/start-demo-clients.ps1        # ba quầy trên cụm giả lập (FAKE)
```

`--demo` uses the simulated cluster. Real mode uses the same MainForm over TLS; set `DE6_CLIENT_TLS_PINS`. See [runbook](../../docs/operations/RECOVERY_V12.md).

Đặc tả: [V12](../../docs/De6_Thiet_Ke_Trien_Khai_V12.md) mục 15–17; T02–T09, T17, T31, T34.
