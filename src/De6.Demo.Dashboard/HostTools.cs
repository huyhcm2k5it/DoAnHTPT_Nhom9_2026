using De6.Desktop;
using System.Text;
using System.Text.Json;

namespace De6.Demo.Dashboard;

internal sealed class HostTools : FlowLayoutPanel
{
    private readonly Button logs = new ActionButton { Text = "Log 3 Host", Width = 124 };
    private readonly Button failover = new ActionButton { Text = "Ngắt S3 và tự phục hồi", Width = 218 };
    private HostLogForm? viewer;
    private DemoEnvironment? current;
    public event Action? Requested;

    public HostTools()
    {
        Dock = DockStyle.Right;
        Width = 360;
        WrapContents = false;
        Margin = Padding.Empty;
        Visuals.Style(logs);
        Visuals.Style(failover, danger: true);
        Controls.AddRange([logs, failover]);
        logs.Click += (_, _) => ShowLogs();
        failover.Click += (_, _) => Requested?.Invoke();
    }

    public void ShowLogs(int? node = null)
    {
        if (current?.IsRunning != true) return;
        if (viewer is { IsDisposed: false } && viewer.Node == node) { viewer.Activate(); return; }
        CloseViewer();
        viewer = new HostLogForm(current, node);
        viewer.Show(FindForm());
    }

    public void UpdateCase(DemoEnvironment? environment, bool allowCrash, int primary = 3, bool manualSale = false)
    {
        failover.Text = manualSale ? $"Ngắt S{primary} và chuyển quyền" : $"Ngắt S{primary} và tự phục hồi";
        if (!ReferenceEquals(current, environment)) { CloseViewer(); current = environment; }
        logs.Enabled = current?.IsRunning == true;
        failover.Enabled = logs.Enabled && allowCrash;
    }

    public DemoRejoinMode? ChooseRejoinMode(DemoEnvironment environment, int primary, int candidate)
    {
        var manual = new TaskDialogCommandLinkButton("Phục hồi thủ công",
            $"Giữ S{primary} tắt để bán vé trên S1 và S{candidate}. Khi sẵn sàng, bấm Phục hồi trên thẻ S{primary} để đồng bộ.");
        var automatic = new TaskDialogCommandLinkButton("Tự động phục hồi",
            $"Mở lại S{primary} ngay sau khi chuyển quyền và đồng bộ từ S{candidate} để trở thành Backup.");
        var cancel = TaskDialogButton.Cancel;
        var page = new TaskDialogPage
        {
            Caption = $"{environment.Profile.Mode} · Bán vé thủ công · {environment.Profile.ProfileId}",
            Heading = $"Ngắt Host S{primary} và chuyển quyền Primary cho S{candidate}?",
            Text = $"Chọn một phương án để xác nhận. Chỉ cấp quyền sau khi xác minh S{primary} đã dừng và đối soát S1/S{candidate}. " +
                   "Agent và SQL vẫn chạy. Thời hạn giữ ghế vẫn tiếp tục.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { manual, automatic, cancel },
            DefaultButton = cancel,
            AllowCancel = true
        };
        var choice = TaskDialog.ShowDialog(FindForm()!, page);
        if (choice == manual) return DemoRejoinMode.Manual;
        if (choice == automatic) return DemoRejoinMode.Automatic;
        return null;
    }

    public bool Confirm(DemoEnvironment environment, DemoRejoinMode? resumeMode = null, int primary = 3)
    {
        bool resume = resumeMode.HasValue;
        int candidate = primary == 3 ? 2 : 3;
        string action = resume ? "Tiếp tục đúng lần chuyển quyền đang dở, không ngắt Host lần nữa." :
            $"Dừng Host S{primary} của ca này, giữ Agent và SQL đang chạy.";
        string scope = resume ? "Ca bán vé thủ công. Thời hạn giữ ghế vẫn tiếp tục." :
            "T10 · Sau khi S3 trở lại, tự đối chiếu kết quả và xuất bằng chứng.";
        string after = resumeMode == DemoRejoinMode.Manual
            ? $"Giữ S{primary} tắt cho đến khi bạn bấm Phục hồi trên thẻ S{primary}."
            : $"Tự mở S{primary} và cho tham gia lại làm Backup.";
        return MessageBox.Show(FindForm(),
            $"{environment.Profile.Mode} · {environment.Profile.ProfileId}\n{scope}\n\n{action}\n" +
            $"Chỉ cấp quyền S{candidate} sau khi xác minh S{primary} dừng và đối soát S1/S{candidate}. {after}\n\n" +
            "Bạn phê duyệt chuỗi thao tác này cho lần chạy hiện tại?",
            resume ? "Tiếp tục phục hồi" : $"Ngắt S{primary} và chuyển quyền sang S{candidate}",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    public void CloseViewer() { viewer?.Close(); viewer = null; }
}

internal sealed class HostLogForm : Form
{
    private readonly DemoEnvironment environment;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 2000 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Label[] labels = new Label[3];
    private readonly RichTextBox[] panes = new RichTextBox[3];
    private bool reading;

    internal int? Node { get; }
    private readonly int[] ids;
    public HostLogForm(DemoEnvironment current, int? node = null)
    {
        environment = current;
        Node = node;
        ids = node is int id ? [id] : [1, 2, 3];
        Text = $"DE6 · Log Host {(node.HasValue ? $"S{node}" : "trực tiếp")} · {current.Profile.Mode} · {current.Profile.ProfileId}";
        Size = new Size(node.HasValue ? 790 : 1160, 540);
        MinimumSize = new Size(node.HasValue ? 500 : 860, 370);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Visuals.Surface;
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = ids.Length, RowCount = 2, Padding = new(8) };
        table.RowStyles.Add(new(SizeType.Absolute, 68));
        table.RowStyles.Add(new(SizeType.Percent, 100));
        for (int column = 0; column < ids.Length; column++)
        {
            int i = ids[column] - 1;
            table.ColumnStyles.Add(new(SizeType.Percent, 100f / ids.Length));
            labels[i] = new Label { Dock = DockStyle.Fill, ForeColor = Visuals.Ink, TextAlign = ContentAlignment.MiddleLeft,
                Text = $"S{i+1} · Đang đọc…", Font = new("Segoe UI", 10, FontStyle.Bold) };
            panes[i] = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, BorderStyle = BorderStyle.None,
                Font = new("Consolas", 10), BackColor = Visuals.Navy, ForeColor = Color.White };
            table.Controls.Add(labels[i], column, 0);
            table.Controls.Add(panes[i], column, 1);
        }
        Controls.Add(table);
        Shown += async (_, _) => { refresh.Start(); await ReadAll(); };
        refresh.Tick += async (_, _) => await ReadAll();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) { refresh.Dispose(); lifetime.Cancel(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }

    private async Task ReadAll()
    {
        if (reading || IsDisposed) return;
        if (!environment.IsRunning) { Close(); return; }
        reading = true;
        try { await Task.WhenAll(ids.Select(ReadNode)); }
        finally { reading = false; }
    }

    private async Task ReadNode(int id)
    {
        int i = id - 1;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var data = await environment.Rpc.Agent(id, new { type = "LOG" }, timeout.Token);
            DemoEnvironment.Check(data);
            if (IsDisposed || timeout.IsCancellationRequested) return;
            var pid = data.GetProperty("pid");
            bool alive = data.GetProperty("hostAlive").GetBoolean();
            labels[i].ForeColor = alive ? Visuals.Teal : Color.Firebrick;
            labels[i].Text = $"S{id} · {(alive ? "Host đang chạy" : "Host đã dừng")} · PID {pid}\nAgent OK · {DateTime.Now:HH:mm:ss}";
            var text = new StringBuilder();
            foreach (var file in data.GetProperty("logs").EnumerateArray())
            {
                text.AppendLine(file.GetProperty("name").GetString());
                foreach (var line in file.GetProperty("lines").EnumerateArray()) text.AppendLine(line.GetString());
                text.AppendLine();
            }
            string output = text.Length == 0 ? "Chưa có log Host." : text.ToString().Replace("\r\n", "\n");
            if (panes[i].Text == output) return;
            panes[i].Text = output;
            panes[i].SelectionStart = output.Length;
            panes[i].ScrollToCaret();
        }
        catch (Exception ex)
        {
            if (IsDisposed || lifetime.IsCancellationRequested) return;
            labels[i].ForeColor = Color.Firebrick;
            labels[i].Text = $"S{id} · Chưa xác minh được Host\nLog cũ · {ex.GetType().Name}";
        }
    }
}
