# Vận hành sau bản sửa deadline, secret và đổi ca

Quy trình bàn giao và trách nhiệm S1/S2/S3: [README S3 điều phối](README_LAN_S3.md). Đây là đầu mối hướng dẫn chạy cùng bundle bằng `-NoBuild` và xử lý lệch nguồn/binary.

HOLD mới giữ hạn 60 giây qua event EXPIRE; hold lịch sử có hạn null giữ cách xử lý cũ; SOLD không hủy.

## Bàn giao LAN

Build Release một lần và dùng cùng bản binary/nguồn cho cả ba máy. Manifest v2 kiểm cả nguồn, SQL và các DLL/EXE/JSON runtime trong src/bin/Release. Các máy phải cùng bundle; không chỉ cùng commit. Dừng Host/Agent thuộc phiên trước khi thay bản build; không ghi đè binary trong lúc chạy. Agent kiểm lại nguồn/binary trước PREPARE_CASE và START_HOST; thay đổi giữa phiên yêu cầu khởi động lại Agent. BLOCKED phải giữ bằng chứng, không sửa hash.

Dashboard tạo bộ LAN sẽ hỏi mật khẩu bàn giao tối thiểu 12 ký tự, nhập hai lần. Gửi riêng mật khẩu đó cho người nhận. Mỗi gói S1/S2/S3 có secrets-transfer.json mã hóa, không có operator.pfx. Mật khẩu/account trong profile.json được thay bằng kho DPAPI riêng của tài khoản Windows; profile cũ được chuyển khi đọc, giữ nguyên identity/TLS/DB. Không chia sẻ file *.secrets.dpapi như cách thay thế bước import.

Máy nhận chạy scripts/start-lan-agent.ps1 như cũ: lần đầu script hỏi mật khẩu để import transfer, những lần sau dùng DPAPI local. Chạy bằng cùng tài khoản Windows đã import. Không đưa mật khẩu vào command line hoặc report. Nếu đổi tài khoản/máy thì import lại transfer. Phiên cũ không có transfer: trên máy tạo gói chạy:

```powershell
dotnet tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll secrets-export '<node-package>/profile.json' '<node-package>/secrets-transfer.json'
```

Lệnh hỏi mật khẩu không echo. Máy nhận có thể import thủ công bằng secrets-import với hai đường dẫn tương tự. Sai mật khẩu không thay kho đang dùng. Không đổi session, DatasetId, account, pin hoặc reset DB để xử lý lỗi secret.

## Client máy thứ tư và đổi ca

Trong tab LAN, menu Mở quầy có mục xuất gói C2 cho máy thứ tư. Gửi thư mục C2-<ca> và chạy Run.cmd; cần .NET Desktop Runtime 10, không cần SQL/Agent/PFX. Tài khoản B được người điều phối cung cấp riêng. Ba Host phải mở TCP client và firewall cho IP máy thứ tư như trước.

Trong client chọn Đổi ca, chọn c2.json của ca mới (client-pins.json nằm cạnh), xác nhận giữ pending ca cũ rồi đăng nhập lại. Dataset hiển thị trên title. Khi đang xử lý lệnh phải chờ; pending UNKNOWN không bị xóa hoặc gửi sang ca mới. Quay lại cấu hình ca cũ để tiếp tục tra cùng RequestId. Không tự đổi ca theo dataset mà một endpoint tự báo.

## Deadline và chẩn đoán

Host giới hạn 128 kết nối/listener và 32 kết nối chưa đăng nhập. TLS 10 giây; LOGIN 10 giây tuyệt đối; idle client đã đăng nhập 30 giây; frame 10 giây từ byte đầu; write response 10 giây. SDK tự reconnect khi idle đóng phiên. Deadline nhận/gửi không hủy coordinator operation đã admitted.

Lỗi đăng nhập có mã theo từng S1/S2/S3: AUTH_REJECTED_OR_OWNER_MISMATCH, TLS_VALIDATION_FAILED, CONNECT_FAILED, TIMEOUT, DATASET_OR_PROTOCOL_ERROR, NOT_PRIMARY_READY. Dựa theo mã và trạng thái từng máy; không giải quyết bằng bỏ xác thực TLS. Giữ log đã lọc secret khi báo lỗi.

## Kiểm chứng

T54/T55/T56 chỉ ghi đạt theo đúng log fixture/LAN thực tế. Unit/loopback cùng một máy không thay cho nghiệm thu ba laptop. Xem báo cáo local ngoài repo của lượt triển khai để biết những ca đã chạy và giới hạn còn lại.

Có thể tạo bundle nguồn/binary sạch bằng `scripts/export-demo-bundle.ps1 -Destination <thư-mục-mới-ngoài-repo>`. Gửi cùng bundle này tới ba máy, giữ gói TLS node riêng. Chạy start-lan-agent.ps1 với `-NoBuild` từ bundle. Không build/ghi đè bundle khi Agent/Host đang giữ bản chạy; stop Host/worker và Agent trước. PathMap giúp build có cùng đường dẫn nguồn chuẩn, nhưng vẫn phải kiểm manifest thực tế.

Peer/admin đã mTLS cũng có idle read 30 giây, frame 10 giây từ byte đầu và write 10 giây. Deadline chỉ chạy khi nhận/gửi frame; không cắt pha xử lý replication/recovery đã admitted.
