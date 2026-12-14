using De6.Desktop;

namespace De6.Demo.Dashboard;

// Embedded in each cluster page. All controls here read recordings only.
internal sealed class CaseRecordingsView : UserControl
{
    private readonly ServerStatusCard[] cards = [new(1), new(2), new(3)];
    private readonly CasePanel panel = new();
    private readonly ComboBox selector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 302, Margin = new(0, 8, 12, 0) };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Visuals.Ink };
    private readonly Label message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Visuals.Muted };
    private CaseRecording[] records = [];
    private bool binding;
    private int generation;

    internal event Action? ReturnRequested;
    internal event Action? BrowseRequested;
    internal string? SelectedFile => selector.SelectedIndex >= 0 ? records[selector.SelectedIndex].Path : null;

    internal CaseRecordingsView(string mode)
    {
        Dock = DockStyle.Fill;
        BackColor = Visuals.Surface;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, AutoScroll = true, AutoScrollMinSize = new(850,560) };
        foreach (int height in new[] { 50, 34, 148, 48 }) layout.RowStyles.Add(new(SizeType.Absolute, height));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var title = new Label { Text = $"{mode}   /   XEM LẠI KIỂM THỬ", Font = new("Segoe UI", 16, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft, Padding = new(14,0,0,0), BackColor = Visuals.Navy, ForeColor = Color.White, Dock = DockStyle.Fill };
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        foreach (var card in cards) { row.ColumnStyles.Add(new(SizeType.Percent, 33.333f)); row.Controls.Add(card); }
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, Margin = Padding.Empty };
        var browse = new ActionButton { Text = "Chọn bản ghi khác", AutoSize = true };
        var back = new ActionButton { Text = $"Về điều phối {mode}", AutoSize = true };
        Visuals.Style(browse); Visuals.Style(back, true);
        actions.Controls.AddRange([selector, browse, back]);
        var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        content.Controls.AddRange([panel, message]);
        layout.Controls.Add(title, 0, 0); layout.Controls.Add(status, 0, 1); layout.Controls.Add(row, 0, 2);
        layout.Controls.Add(actions, 0, 3); layout.Controls.Add(content, 0, 4);
        Controls.Add(layout);
        back.Click += (_, _) => ReturnRequested?.Invoke();
        browse.Click += (_, _) => BrowseRequested?.Invoke();
        selector.SelectedIndexChanged += async (_, _) =>
        {
            if (!binding && selector.SelectedIndex >= 0) await SwitchTo(records[selector.SelectedIndex]);
        };
        panel.SamplesChanged += UpdateCards;
    }

    private void UpdateCards(SqlCopy[] copies, string phase)
    {
        for (int i = 0; i < cards.Length; i++)
            cards[i].ShowRecording(copies.FirstOrDefault(copy => copy.Node == i+1), phase);
    }

    internal void LeaveRecording()
    {
        generation++;
        panel.StopPlayback();
    }

    internal void Bind(CaseRecording[] items, CaseFrame selected)
    {
        LeaveRecording();
        binding = true;
        try
        {
            records = items;
            selector.Items.Clear();
            foreach (var item in records) selector.Items.Add(DemoCase.FromTechnicalId(item.CaseId));
            selector.SelectedIndex = Array.FindIndex(items, item => item.CaseId == selected.CaseId);
        }
        finally { binding = false; }
        Display(selected, records[selector.SelectedIndex].Path);
    }

    private async Task SwitchTo(CaseRecording item)
    {
        LeaveRecording();
        int ticket = generation;
        panel.Visible = false;
        message.Visible = true;
        message.Text = "Đang đọc bản ghi…";
        status.Text = $"{DemoCase.FromTechnicalId(item.CaseId).DisplayId} · Chỉ đọc";
        UpdateCards([], "");
        try
        {
            var data = await Task.Run(item.Read);
            if (IsDisposed || ticket != generation) return;
            Display(data, item.Path);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && ticket == generation)
                message.Text = $"Không đọc được {DemoCase.FromTechnicalId(item.CaseId).DisplayId}. {ex.Message}\nChọn bản ghi khác để tiếp tục.";
        }
    }

    private void Display(CaseFrame data, string file)
    {
        var time = data.Steps.FirstOrDefault()?.Time?.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss") ?? "Chưa có mốc";
        status.Text = $"CHỈ ĐỌC   ·   {records.Length} ca   ·   {data.DisplayId}   ·   {time}   ·   Phiên {data.Profile}   ·   Dữ liệu đã lưu";
        panel.ShowFrame(data, file);
        message.Visible = false;
        panel.Visible = true;
    }
}
