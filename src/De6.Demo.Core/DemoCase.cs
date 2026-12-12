namespace De6.Demo;

// Display IDs are for presentation only. Evidence, scripts and the runner use TechnicalId.
public sealed record DemoCase(string DisplayId, string TechnicalId, string Title, bool Manual)
{
    public static IReadOnlyList<DemoCase> All { get; } = Array.AsReadOnly<DemoCase>(
    [
        new("T01", "T01", "Khởi tạo cụm ba máy", Manual: true),
        new("T02", "T02", "Ba quầy tranh một ghế", Manual: true),
        new("T03", "T03", "Giữ ghế và mua vé", Manual: true),
        new("T04", "T04", "Giữ, hủy rồi giữ lại", Manual: true),
        new("T05", "T09", "Bán hết 10 ghế", Manual: true),
        new("T06", "T07", "Gửi lại cùng RequestId", Manual: false),
        new("T07", "T08", "Xung đột RequestId", Manual: false),
        new("T08", "T10", "Mất nhân bản sau khi ghi SQL", Manual: false),
        new("T09", "T11", "Backup ghi xong, mất ACK", Manual: false),
        new("T10", "T16", "Primary dừng trước phản hồi", Manual: false),
        new("T11", "T17", "Khởi động lại quầy", Manual: false),
        new("T12", "T18", "Ứng viên thiếu dữ liệu", Manual: false),
        new("T13", "T20", "Backup dừng và tham gia lại", Manual: false),
        new("T14", "T22", "Mất heartbeat, S3 vẫn chạy", Manual: false),
        new("T15", "T29", "Đọc trước và sau Stable", Manual: false),
    ]);

    public static IReadOnlyList<DemoCase> Automated { get; } =
        Array.AsReadOnly(All.Where(item => !item.Manual).ToArray());

    public static DemoCase FromTechnicalId(string id) => All.Single(item => item.TechnicalId == id);

    public override string ToString() => $"{DisplayId} · {Title}";
}
