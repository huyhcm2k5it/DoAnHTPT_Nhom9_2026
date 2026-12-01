# De6.Client.WinForms

Owner: Văn Khoa. Giao diện quầy K6, tông trắng và xanh da trời.

- Sơ đồ 10 ghế: nhãn AVAILABLE/HELD/SOLD cùng màu và hoa văn; nhãn cam ĐANG GỬI/UNKNOWN tách riêng khỏi trạng thái ghế đã xác nhận.
- Chỉ báo thành công khi nhận FINAL. Dữ liệu cũ được gắn nhãn "DỮ LIỆU CŨ" và khóa nút thao tác.
- Khởi động lại: khôi phục pending, tra cùng RequestId. Trace/số liệu ghi vào `data/clients/cN/evidence/`.
- Logic nằm trong `De6.Client.Sdk/Booking`; form chỉ hiển thị.

```powershell
./scripts/start-client.ps1 -ClientId 1 -Check
./scripts/start-client.ps1 -ClientId 1 -Configuration Release -NoBuild
```

Script mặc định dùng config/lan và pin trong config/lan/secrets-client-pins.json. Trên ba máy, mở C1/A, C2/B và C3/C tương ứng sau khi cụm đã được kích hoạt. Xem [hướng dẫn LAN](../../config/lan/README.md).

Đặc tả: [V12](../../docs/De6_Thiet_Ke_Trien_Khai_V12.md) mục 15–17; T02–T09, T17, T31, T34.
