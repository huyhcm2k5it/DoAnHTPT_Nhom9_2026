# Vận hành LAN, migration và recovery V13

Ba máy chạy S1/S2/S3 với một SQL cục bộ mỗi máy. Cấu hình hiện hành dùng `de6_S1`, `de6_S2`, `De6_Lan_S3`; luôn đọc lại file cấu hình của từng máy trước thao tác. IP không cố định: endpoint trong config, SAN chứng thư và pin phải được provision đồng bộ khi đổi mạng.

Thiết kế đầy đủ: [V13](../De6_Thiet_Ke_Trien_Khai_V13.md). Kết quả đã chạy và giới hạn: [kiểm chứng V13](../testing/V13_VERIFICATION.md). Cài TLS/firewall: [config LAN](../../config/lan/README.md).

## Nâng database hiện có

Binary V13 yêu cầu schema3. Host startup chỉ kiểm tra, không tự migration. Trong lượt sửa code này chưa nâng database S1/S2/S3 đang dùng.

1. Đóng nhận lệnh, resolve/ghi nhận pending và sao lưu database cùng cấu hình, mốc DatasetId/NodeId/authority/K/hash. Dừng toàn bộ Host cũ trước khi nâng đồng bộ.
2. Nếu RecoveryManifest cũ còn active: tiếp tục đúng request/RunId/checkpoint bằng binary cũ phù hợp cho đến khi hoàn tất. Công cụ nâng cấp từ chối run đang active.
3. Chạy init/migrate trên chính máy chứa database, đúng NodeId và ConfigPath đã xác minh. `SqlDatabaseBootstrap.InitializeAsync` kiểm version/checksum/identity rồi nâng trong transaction; không seed lại dữ liệu đã nhận diện.

```powershell
# Trên S1; hai máy kia dùng NodeId/ConfigPath tương ứng.
.\scripts\init-huy-sql.ps1 -NodeId 1 -ConfigPath config/lan/s1.json
```

4. Khởi động cả ba Host cùng build schema3 ở RECOVERING. Audit và chạy recovery mới phù hợp lịch sử. Bootstrap chỉ dùng dataset seed mới, không dùng thay recovery cho database có giao dịch.
5. Giữ nguyên dữ liệu/pending/chứng chỉ. Completed manifest schema2 vẫn đọc/hash được để đối chiếu nhưng không cấp activation schema3. Checksum/identity/schema sai phải dừng điều tra, không reset/repair âm thầm.

Migration 003 thêm expiry nullable và trạng thái EXPIRED; legacy holds nhận NULL, không tự hủy. Event/result/hash/authority cũ giữ nguyên. HOLD mới có hạn cố định 60 giây. Không chạy binary cũ trên schema3 hoặc lịch sử có event2.

## Khởi động và cấp quyền

```powershell
.\scripts\start-server.ps1 -NodeId 1 -ConfigPath config/lan/s1.json
.\scripts\start-client.ps1 -ClientId 1 -ConfigPath config/lan/c1.json
```

Mỗi máy dùng lệnh đúng vai của mình. Host boot luôn đóng quyền. Người vận hành có chứng thư operator mTLS riêng, pin ba node và mật khẩu cấp qua môi trường cục bộ chạy `--recover <request.json>` trên Host CLI. Dùng request của bộ TLS hiện hành, không copy đường dẫn/password từ log của người khác.

## Promotion, rejoin và tiếp tục run

Promotion cần dừng/cách ly primary cũ thật, ghi `fenceEvidenceReference`, chờ Bully chọn ứng viên đủ điều kiện, rồi audit hai survivor. Timeout/ping/Bully không tự chứng minh đã fence. Quy trình stage/readback/complete/activate backup trước primary; cùng prefix/hash/digest/manifest/schema3 mới mở ghi.

Rejoin dùng primary theo accepted authority làm source, returning node khởi động RECOVERING. Catch-up đóng gate ngắn, replay nguyên event bytes, audit và readback; không tự giành lại Primary khi S3 trở về.

```powershell
.\scripts\catch-up.ps1 -SourceNodeId 3 -TargetNodeId 2 -RequestPath data/catch-up-s3-s2-run-new.json -Configuration Release
```

Điền source theo primary thực. Nếu ngắt, tiếp tục cùng RequestPath/RunId/checkpoint, không tạo run mới để vượt manifest dở dang. Lịch sử phân kỳ phải có RepairPlan rõ ràng, archive/readback trước thay nhánh; không sửa OperationLog trực tiếp.

## Giữ 60 giây, mã vé và UNKNOWN

- Primary lưu ExpiresAtUtc và ExpiryRequestId cùng HOLD. Worker mỗi giây gửi EXPIRE nội bộ qua coordinator/SQL/replication; không dùng timer UI UPDATE database.
- CONFIRM chỉ chuyển HELD thành SOLD nếu DecisionUtc sau lock nhỏ hơn deadline. CANCEL của HELD có thể thắng EXPIRE; SOLD không hết hạn/hủy trong phạm vi đồ án.
- Countdown về 0 ghi chờ server, không tự báo AVAILABLE. Restart/chuyển Primary không gia hạn. Đồng bộ giờ UTC/NTP các máy trước demo; khi cụm đóng quyền expiry có thể được công bố muộn.
- SQL và SDK trả TicketId theo owner qua GET_MY_RESERVATIONS; MainForm hiện full mã vé, cho chọn/copy và tra lại sau mở client mới.
- Timeout/UNKNOWN giữ RequestId/hash/payload, tra GET_RESULT hoặc retry cùng identity. Kết quả HOLD lịch sử vẫn OK_HELD sau khi trạng thái hiện tại đã EXPIRED; không sửa result cũ.

## SQL startup và lỗi

Startup retry tối đa ba lượt/60 giây, chỉ SELECT probe và nhóm lỗi transient. Không retry mutation hoặc tự nâng schema. Demo readiness tối đa75 giây và báo node/exit code. Mất SQL thật khi đang chạy vẫn đóng gate; sửa kết nối không tự cấp lại Primary.

## Bảo vệ bằng chứng

Không đưa account.json/PFX/password/session hoặc profile gốc vào Git/report. Chỉ dùng secret giả trong fixture ACL riêng. Công cụ demo còn hạn chế về plaintext profile, deadline idle và binding SQL/DLL; xem thiết kế mục15.3. Loopback trên một máy không phải chứng nhận ba laptop LAN.
