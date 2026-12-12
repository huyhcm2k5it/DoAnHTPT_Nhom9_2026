using De6.Desktop;
using System.Text;

namespace De6.Demo.Dashboard;

internal sealed class CasePanel : UserControl
{
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly Label headline = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = new("Segoe UI", 11, FontStyle.Bold) };
    private readonly FlowDiagram diagram = new() { Dock = DockStyle.Fill };
    private readonly DataGridView checks = Grid("Kiểm tra", "Mong đợi", "Thực tế", "Kết luận");
    private readonly DataGridView sql = Grid("Ảnh chụp SQL", "S1", "S2", "S3");
    private readonly RichTextBox details = new() { ReadOnly = true, Dock = DockStyle.Fill, BackColor = Color.White, ForeColor = Visuals.Ink, BorderStyle = BorderStyle.None, DetectUrls = false, Font = new("Consolas", 10) };
    private readonly RichTextBox timeline = new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Visuals.Navy, ForeColor = Color.White, BorderStyle = BorderStyle.None, DetectUrls = false };
    private readonly Button previous = new ActionButton { Text = "Trước" }, play = new ActionButton { Text = "Phát lại" }, next = new ActionButton { Text = "Sau" };
    private readonly System.Windows.Forms.Timer playback = new() { Interval = 2300 }, refresh = new() { Interval = 600 };
    private CaseFrame? frame;
    private DemoScenario? active;
    private int stage;
    private bool reading;
    private long lastSize = -1;
    private string source = "";
    internal event Action<SqlCopy[], string>? SamplesChanged;

    internal void StopPlayback() => playback.Stop();

    internal CasePanel()
    {
        Dock = DockStyle.Fill; BackColor = Visuals.Surface; Font = new("Segoe UI", 9.5f);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new(SizeType.Percent, 70)); layout.ColumnStyles.Add(new(SizeType.Percent, 30));
        var flow = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new(6, 0, 6, 0), BackColor = Color.White, AutoScroll = true, AutoScrollMinSize = new(550, 260) };
        flow.RowStyles.Add(new(SizeType.Absolute, 29)); flow.RowStyles.Add(new(SizeType.Percent, 50)); flow.RowStyles.Add(new(SizeType.Percent, 50));
        flow.Controls.Add(headline, 0, 0); flow.Controls.Add(diagram, 0, 1); flow.Controls.Add(checks, 0, 2);
        checks.Columns[0].FillWeight = 74; checks.Columns[1].FillWeight = 109; checks.Columns[2].FillWeight = 150; checks.Columns[3].FillWeight = 61;
        checks.RowTemplate.Height = 22; checks.ColumnHeadersHeight = 25;
        sql.DefaultCellStyle.WrapMode = DataGridViewTriState.True; sql.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        AddTab("Luồng kiểm thử", flow); AddTab("Đối soát SQL", sql); AddTab("Bằng chứng", details);
        var side = new Panel { Dock = DockStyle.Fill, BackColor = Visuals.Navy, Padding = new(11, 9, 9, 4) };
        var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 43, ColumnCount = 3, RowCount = 1 };
        foreach (var button in new[] { previous, play, next })
        {
            Visuals.Style(button, button == play); button.Dock = DockStyle.Fill; button.Padding = Padding.Empty; button.Margin = new(2, 4, 2, 3);
            bar.ColumnStyles.Add(new(SizeType.Percent, button == play ? 40 : 30)); bar.Controls.Add(button);
        }
        side.Controls.Add(timeline); side.Controls.Add(bar);
        layout.Controls.Add(tabs, 0, 0); layout.Controls.Add(side, 1, 0);
        Controls.Add(layout);
        previous.Click += (_, _) => ChangeStage(-1);
        next.Click += (_, _) => ChangeStage(1);
        play.Click += (_, _) =>
        {
            if (frame is null) return;
            if (playback.Enabled) playback.Stop();
            else { if (stage >= frame.Stage) stage = 1; playback.Start(); }
            DrawFrame();
        };
        playback.Tick += (_, _) => { stage++; DrawFrame(); };
        refresh.Tick += async (_, _) => await ReadLive();
        Clear("Đang chờ nhật ký kiểm thử…");
    }

    internal void AddTab(string title, Control control)
    {
        var page = new TabPage(title); page.Controls.Add(control); tabs.TabPages.Add(page);
    }

    private static DataGridView Grid(params string[] headers)
    {
        var table = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White, Margin = Padding.Empty };
        Visuals.Grid(table); table.DefaultCellStyle.Padding = new(4, 1, 4, 1); table.RowTemplate.Height = 25; table.ColumnHeadersHeight = 28;
        foreach (string header in headers) table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = header, SortMode = DataGridViewColumnSortMode.NotSortable });
        return table;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { refresh.Dispose(); playback.Dispose(); }
        base.Dispose(disposing);
    }

    internal void Follow(DemoScenario? scenario)
    {
        if (!ReferenceEquals(active, scenario))
        {
            active = scenario; lastSize = -1; tabs.SelectedIndex = 0;
            Clear("Đang chờ nhật ký kiểm thử…");
            source = scenario is null ? "" : Path.Combine(scenario.Folder, "observations.jsonl");
        }
        refresh.Enabled = scenario != null;
        if (active != null) _ = ReadLive();
    }

    private async Task ReadLive()
    {
        var current = active;
        if (current == null || reading || IsDisposed) return;
        reading = true;
        string path = source;
        try
        {
            long size = new FileInfo(path).Length;
            if (lastSize == size) return;
            var data = await Task.Run(() => CaseReplay.Read(path, current.RunId));
            if (IsDisposed || active != current) return;
            lastSize = size;
            ShowFrame(data, path);
            if (data.Verdict is "PASS" or "FAIL" or "BLOCKED") refresh.Stop();
        }
        catch (Exception ex)
        {
            if (!IsDisposed && active == current) Clear("Chưa xác minh được bằng chứng · " + ex.Message);
        }
        finally { reading = false; }
    }

    private void Clear(string message)
    {
        playback.Stop(); frame = null;
        headline.Text = message; headline.ForeColor = Color.Firebrick;
        timeline.Text = message; checks.Rows.Clear(); sql.Rows.Clear(); details.Clear();
        diagram.UpdateView(null, 0); previous.Enabled = play.Enabled = next.Enabled = false;
    }

    internal void ShowFrame(CaseFrame data, string path)
    {
        playback.Stop(); frame = data; source = path; stage = data.Stage; DrawFrame();
    }

    private void ChangeStage(int delta) { playback.Stop(); stage += delta; DrawFrame(); }

    private static string Short(Guid? id) => id?.ToString("N")[..8] ?? "—";
    private static string Reply(T07Reply r) => r.Code ?? r.Status;
    private static string Time(DateTimeOffset? t) => t?.ToLocalTime().ToString("HH:mm:ss.fff") ?? "—";

    private void DrawFrame()
    {
        if (frame is not { } f) return;
        stage = Math.Clamp(stage, Math.Min(1, f.Stage), f.Stage);
        bool latest = stage == f.Stage;
        if (latest) playback.Stop();
        bool reviewable = active == null || f.Verdict is "PASS" or "FAIL" or "BLOCKED";
        previous.Enabled = reviewable && stage > 1; next.Enabled = reviewable && !latest;
        play.Enabled = reviewable && f.Stage > 1; play.Text = playback.Enabled ? "Tạm dừng" : latest ? "Phát lại" : "Tiếp tục";
        tabs.TabPages[0].Text = "Luồng " + f.DisplayId;
        if (f.CaseId != "T07") { DrawScenario(f, latest); return; }
        bool done = latest && f.Verified;
        string caption = done ? "Hai lần gửi, chỉ một lượt giữ" : "Gửi lại cùng mã yêu cầu";
        headline.Text = $"{caption}   ·   {(latest ? f.Verdict : "XEM LẠI")}   ·   {Short(f.Request)}";
        headline.ForeColor = done ? Visuals.Teal : latest && f.Verdict is "FAIL" or "BLOCKED" ? Color.Firebrick : Visuals.Navy;
        diagram.UpdateView(f, stage);
        var copies = stage >= 5 || (stage == 4 && f.SqlStage == "Sau HOLD") ? f.Copies : [];
        checks.Rows.Clear();
        void Check(string title, string expected, string observed, string conclusion)
        {
            var row = checks.Rows[checks.Rows.Add(title, expected, observed, conclusion)];
            if (conclusion == "Đạt") row.Cells[3].Style.ForeColor = Visuals.Teal;
        }
        int unknown = f.Replies.Count(r => r.Status == "UNKNOWN");
        string replies = string.Join(" · ", f.Replies.Select(Reply));
        string lookup = f.Lookup is { } r ? $"{Reply(r)} · {Short(r.Reservation)}" : "—";
        string counts = string.Join("   ", copies.Select(c => $"S{c.Node} = {c.Holds}"));
        string outcome = done ? "Đạt" : latest && f.Verdict is "FAIL" or "BLOCKED" ? "Xem log" : "Chờ";
        Check("Yêu cầu", "Cùng mã và nội dung", stage >= 2 ? $"{f.Sends.Length} lần · 1 RequestId" : "—", stage >= 2 && f.Sends.Length == 2 ? "Đạt" : "Chờ");
        Check("Phản hồi", "FINAL khớp tra cứu", stage >= 3 ? replies : "—", stage >= 3 && unknown > 0 ? "Tra lại" : outcome);
        Check("Tra cứu", "Kết quả gốc", stage >= 4 ? lookup : "—", outcome);
        Check("Ba bản SQL", "1 lượt giữ mỗi bản", copies.Length == 0 ? "—" : counts, outcome);
        checks.ClearSelection();

        timeline.Clear();
        void Line(string text, Color color)
        {
            timeline.SelectionColor = color; timeline.AppendText(text + "\n");
        }
        Line($"{(active == null ? "BẢN GHI" : latest ? "NHẬT KÝ" : "XEM LẠI")}  ·  {stage}/5  ·  Giờ máy xem", Color.LightSkyBlue);
        string[] names = ["Ban đầu", "Gửi lệnh", "Phản hồi", "Tra lại", "Đối soát SQL"];
        string[] messages = [
            $"{f.Seed.Count(c => c.Seat == "AVAILABLE")}/3 bản ghi ghế 01 trống.",
            $"Quầy C gửi {f.Sends.Length} lệnh HOLD · {Short(f.Request)}.",
            unknown > 0 ? $"{unknown} UNKNOWN · cần tra lại." : replies,
            "GET_RESULT · " + lookup,
            done ? "Ba bản khớp · 1 lượt giữ · 0 vé." : $"{copies.Length}/3 ảnh SQL · {f.Verdict}"];
        for (int i = 0; i < 5; i++)
        {
            bool seen = i < stage && f.Times[i] != null;
            Line($"{i+1}. {names[i]}   {(seen ? Time(f.Times[i]) : "—")}", seen ? Color.Aquamarine : Color.LightSlateGray);
            if (seen) Line(messages[i], Color.White);
        }
        if (latest && f.Error != null) Line(f.Error, Color.LightSalmon);
        timeline.Select(0, 0); timeline.ScrollToCaret();
        ShowSql(f, copies);
        var text = new StringBuilder().AppendLine($"{f.DisplayId} · Nhật ký đã ghi · chỉ đọc").AppendLine($"Mã kỹ thuật  {f.CaseId}").AppendLine(source)
            .AppendLine($"Mode         {f.Mode}      Profile  {f.Profile}").AppendLine($"RunId        {f.Run}")
            .AppendLine($"DatasetId    {f.Dataset}").AppendLine($"RequestId    {f.Request}");
        if (stage >= 2)
        {
            text.AppendLine($"CommandHash  {f.Hash}");
            foreach (var t in f.Sends) text.AppendLine($"HOLD         {t:O}   C · chuyến 1 · ghế 01");
        }
        if (stage >= 3) foreach (var reply in f.Replies) text.AppendLine($"Phản hồi     {reply.Status}  {reply.Code}  {reply.Reservation}");
        if (stage >= 4) text.AppendLine($"GET_RESULT   {f.Lookup?.Status}  {f.Lookup?.Code}  {f.Lookup?.Reservation}");
        if (stage >= 5) text.AppendLine("Cuối ca      " + f.Authority);
        foreach (var c in copies) text.AppendLine($"S{c.Node}           {c.Database} · {c.Time:O}\nHeadHash     {c.Hash}\nDigest       {c.Digest}");
        if (latest) text.AppendLine($"Báo cáo      {f.Verdict}  {f.Error}");
        details.Text = text.ToString();
    }

    private static string Question(string id) => id switch
    {
        "T08" => "Đổi ghế hoặc quầy có dùng lại được cùng mã yêu cầu?",
        "T10" => "Chỉ S3 ghi thành công, có thể trả FINAL chưa?",
        "T11" => "S1 đã ghi nhưng mất ACK, thử lại có ghi trùng?",
        "T16" => "S3 dừng trước phản hồi, S2 có tìm lại đúng kết quả?",
        "T17" => "Quầy khởi động lại có giải quyết được yêu cầu cũ?",
        "T18" => "S2 thiếu dữ liệu, khi nào được phép ghi?",
        "T20" => "S1 dừng rồi tham gia lại, dữ liệu có khớp?",
        "T22" => "Mất heartbeat có đủ để thay Primary?",
        "T29" => "Quầy có thấy ghế vừa giữ khi chưa Stable?",
        _ => DemoScenario.Names[id]
    };

    private void DrawScenario(CaseFrame f, bool latest)
    {
        var copies = stage == f.Steps.Length ? f.Copies : [];
        string state = latest ? f.Verdict : "XEM LẠI";
        headline.Text = $"{state}   ·   {Question(f.CaseId)}";
        headline.ForeColor = latest && f.Verified ? Visuals.Teal : state is "FAIL" or "BLOCKED" ? Color.Firebrick : Visuals.Navy;
        diagram.UpdateView(f, stage);
        checks.Rows.Clear(); timeline.Clear();
        var text = new StringBuilder().AppendLine($"{f.DisplayId} · {f.Mode} · {f.Profile} · Chỉ đọc").AppendLine($"Mã kỹ thuật  {f.CaseId}").AppendLine(source)
            .AppendLine($"RunId      {f.Run}").AppendLine($"DatasetId  {f.Dataset}").AppendLine($"RequestId  {f.Request}");
        timeline.SelectionColor = Color.LightSkyBlue;
        timeline.AppendText($"{(active == null || !latest ? "XEM LẠI" : "NHẬT KÝ")} · {stage}/{f.Steps.Length} · Giờ máy xem\n");
        for (int i = 0; i < f.Steps.Length; i++)
        {
            var step = f.Steps[i];
            bool seen = i < stage;
            string status = !seen ? "Chờ" : step.Done ? "DONE" : state;
            string observed = !seen ? "—" : step.Facts.Length > 0 ? string.Join("  ·  ", step.Facts) :
                step.Done ? "Có mốc DONE trong báo cáo" : "Đang chờ bằng chứng";
            var row = checks.Rows[checks.Rows.Add($"{i+1}. {step.Title}", step.Expected, observed, status)];
            if (step.Done && seen) row.Cells[3].Style.ForeColor = Visuals.Teal;
            timeline.SelectionColor = !seen ? Color.LightSlateGray : step.Done ? Color.Aquamarine : Color.LightSkyBlue;
            timeline.AppendText($"{i+1}   {(seen ? Time(step.Time) : "—")}   {status}\n");
            timeline.SelectionColor = seen ? Color.White : Color.LightSlateGray;
            timeline.AppendText(step.Title + "\n");
            if (!seen) continue;
            text.AppendLine($"\n{i+1}. {step.Title}   {step.Time:O} · {status}").AppendLine("Mong đợi · " + step.Expected);
            foreach (string fact in step.Facts) text.AppendLine("  " + fact);
        }
        if (latest && f.Error != null) { timeline.AppendText(f.Error); text.AppendLine(f.Error); }
        if (stage == f.Steps.Length)
        {
            text.AppendLine(f.Authority);
            foreach (var c in copies) text.AppendLine($"S{c.Node} · {c.Database} · {c.Time:O}\nHeadHash  {c.Hash}\nDigest    {c.Digest}");
        }
        details.Text = text.ToString();
        checks.ClearSelection();
        if (checks.Visible && checks.IsHandleCreated)
            checks.FirstDisplayedScrollingRowIndex = Math.Max(0, stage - Math.Max(1, checks.DisplayedRowCount(false)));
        timeline.Select(0, 0); timeline.ScrollToCaret();
        ShowSql(f, copies);
    }

    private void ShowSql(CaseFrame f, SqlCopy[] copies)
    {
        SamplesChanged?.Invoke(copies.Length == 0 ? f.Seed : copies, copies.Length == 0 ? "Ảnh ban đầu" : f.SqlStage);
        sql.Rows.Clear();
        void Row(string label, SqlCopy[] sample, Func<SqlCopy, string> value)
        {
            string Cell(int node) => sample.FirstOrDefault(c => c.Node == node) is { } c ? value(c) : "—";
            sql.Rows.Add(label, Cell(1), Cell(2), Cell(3));
        }
        Row("Ban đầu · ghế 01", f.Seed, c => c.Seat);
        Row("Thời điểm lấy mẫu", copies, c => f.SqlStage + " · " + Time(c.Time));
        Row("Database", copies, c => c.Database.Replace("De6_DemoLan_", "De6_DemoLan_\n"));
        Row("Epoch / Leader", copies, c => $"{c.Epoch} / S{c.Leader}");
        Row("K · chỉ số áp dụng", copies, c => c.Index.ToString());
        Row("Log / kết quả theo mã", copies, c => $"{c.Events} / {c.Results}");
        Row("Lượt giữ / vé", copies, c => $"{c.Holds} / {c.Tickets}");
        Row("Ghế 01 / lượt giữ", copies, c => $"{c.Seat} / {c.Status}");
        Row("ReservationId", copies, c => c.Reservation?.ToString().Replace("-", "-\n") ?? "—");
        Row("Khớp lịch sử", copies, c => c.History ? "Có" : "Không");
        static string Wrap(string s) => string.Join("\n", s.Chunk(16).Select(chunk => new string(chunk)));
        Row("HeadHash", copies, c => Wrap(c.Hash));
        Row("Digest", copies, c => Wrap(c.Digest));
        sql.ClearSelection();
    }

    private sealed class FlowDiagram : Panel
    {
        private CaseFrame? data;
        private int stage;
        internal FlowDiagram() { DoubleBuffered = true; ResizeRedraw = true; }
        internal void UpdateView(CaseFrame? value, int step) { data = value; stage = step; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (data is not { } f || Width < 100 || Height < 60) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int w = Width * 29 / 100, mid = (Width - w) / 2, last = Width - w - 2, h = Math.Min(174, Height - 4), top = (Height - h) / 2;
            using var pen = new Pen(Color.SteelBlue, 2) { EndCap = System.Drawing.Drawing2D.LineCap.ArrowAnchor };
            using var bold = new Font(Font, FontStyle.Bold);
            void Box(Rectangle bounds, string[] lines, Color bg, Color ink)
            {
                using var path = Visuals.Round(bounds, 9);
                using var brush = new SolidBrush(bg);
                e.Graphics.FillPath(brush, path);
                int line = Math.Min(bounds.Height / lines.Length, Font.Height + 6);
                for (int i = 0; i < lines.Length; i++)
                    TextRenderer.DrawText(e.Graphics, lines[i], i == 0 ? bold : Font,
                        new Rectangle(bounds.X + 2, bounds.Y + (bounds.Height - line * lines.Length) / 2 + i * line, w - 4, line), ink,
                        TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            if (f.CaseId != "T07")
            {
                var step = f.Steps[Math.Max(0, stage - 1)];
                string observed = stage == 0 ? "Chưa chạy" : step.Facts.Length != 0 ? string.Join(" • ", step.Facts)
                    : step.Done ? "Có mốc DONE trong báo cáo" : "Chờ bằng chứng";
                void Card(int x, string label, string body, Color background, Color ink)
                {
                    var bounds = new Rectangle(x, top, w, h);
                    using var path = Visuals.Round(bounds);
                    using var brush = new SolidBrush(background);
                    e.Graphics.FillPath(brush, path);
                    TextRenderer.DrawText(e.Graphics, label, bold, new Rectangle(x+6, top+4, w-12, Font.Height+5), ink,
                        TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(e.Graphics, body, Font, new Rectangle(x+6, top+Font.Height+8, w-12, Math.Max(5, h-Font.Height-12)), ink,
                        TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
                bool summary = f.Verified && stage == f.Steps.Length;
                var (problem, outcome) = f.CaseId switch
                {
                    "T08" => ("Đổi ghế rồi đổi quầy, cùng RequestId", "Cả hai bị từ chối · REQUEST_CONFLICT"),
                    "T10" => ("S3 đã ghi, hai đường nhân bản bị chặn", "Stable = 0 · chưa FINAL. Gỡ chặn rồi tra lại."),
                    "T11" => ("S1 đã ghi, S3 thiếu ACK", "S3 chờ xác nhận. Gửi lại vẫn cùng lượt giữ."),
                    "T16" => ("S3 dừng trước phản hồi", "Xác minh S3 đã dừng, cấp quyền S2 và tra lại."),
                    "T17" => ("Quầy dừng khi còn yêu cầu chờ", "SDK dùng lại mã đã lưu và tìm được lượt giữ cũ."),
                    "T18" => ("S2 được đề cử khi còn thiếu dữ liệu", "Đối soát với S1 trước khi S2 nhận quyền ghi."),
                    "T20" => ("S1 dừng, S3 và S2 phục vụ", "S1 tham gia lại và bắt kịp lịch sử."),
                    "T22" => ("S3 mất heartbeat nhưng còn chạy", "Từ chối cấp quyền S2. S3 vẫn là Primary."),
                    "T29" => ("Đọc ghế khi lệnh giữ chưa Stable", "Chưa công bố lượt giữ. Đọc lại sau khi ổn định."),
                    _ => (step.Title, step.Expected)
                };
                if (summary)
                {
                    var c = f.Copies[0];
                    observed = $"3/3 bản khớp · K = {c.Index}\nLeader S{c.Leader} · {c.Holds} lượt giữ · {c.Tickets} vé";
                }
                Card(1, summary ? "Tình huống" : $"Bước {Math.Max(stage,1)} / {f.Steps.Length}", summary ? problem : step.Title, Color.AliceBlue, Visuals.Ink);
                e.Graphics.DrawLine(pen, w+1, Height/2, mid, Height/2);
                Card(mid, summary ? "Kết luận từ ca đạt" : "Mong đợi", summary ? outcome : step.Expected, Visuals.Navy, Color.White);
                e.Graphics.DrawLine(pen, mid+w, Height/2, last, Height/2);
                Card(last, step.Done ? "Thực tế · DONE" : "Thực tế", observed, step.Done ? Color.Honeydew : Visuals.Surface, step.Done ? Visuals.Teal : Visuals.Ink);
                return;
            }
            for (int i = 0; i < 2; i++)
            {
                bool sent = stage >= 2 && i < f.Sends.Length;
                string reply = stage >= 3 && i < f.Replies.Length ? Reply(f.Replies[i]) + " · " + Short(f.Replies[i].Reservation) : "Chờ phản hồi";
                Box(new(1, top + i * (h / 2 + 2), w, h / 2 - 3),
                    [$"HOLD {i+1}  ·  {(sent ? Time(f.Sends[i]) : "Chưa gửi")}", sent ? reply : "Quầy C · ghế 01"],
                    Color.AliceBlue, Visuals.Ink);
                if (sent) e.Graphics.DrawLine(pen, w + 1, top + h * (1 + 2 * i) / 4, mid, Height / 2);
            }
            var leaders = f.Seed.Select(c => c.Leader).Distinct().ToArray();
            string leader = f.Seed.Length == 3 && leaders.Length == 1 ? $"S{leaders[0]} · Leader ban đầu" : "Đang chờ SQL";
            var writer = stage == 5 ? f.Copies.FirstOrDefault(c => c.Node == c.Leader) : null;
            Box(new(mid, top, w, h), [leader, "Cùng RequestId", stage >= 2 ? Short(f.Request) : "—",
                writer == null ? "Chờ đối soát" : $"{writer.Events} lệnh gốc · K = {writer.Index}"], Visuals.Navy, Color.White);
            if (stage >= 4) e.Graphics.DrawLine(pen, mid + w, Height / 2, last, Height / 2);
            bool ok = stage == 5 && f.Verified;
            Box(new(last, top, w, h), [ok ? "1 lượt giữ · 0 vé" : "GET_RESULT",
                stage >= 4 && f.Lookup != null ? Reply(f.Lookup) : "Chưa tra cứu",
                stage >= 4 ? Short(f.Lookup?.Reservation) : "—",
                ok ? f.Copies[0].Status ?? "" : "Chờ xác minh"], ok ? Color.Honeydew : Visuals.Surface, ok ? Visuals.Teal : Visuals.Ink);
        }
    }
}
