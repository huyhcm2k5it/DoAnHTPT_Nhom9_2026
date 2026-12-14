using De6.Desktop;
using System.Diagnostics;
using System.Text.Json;
using De6.Demo;

namespace De6.Demo.Dashboard;

public sealed class DashboardForm : Form
{
    private static readonly Color Navy = Color.FromArgb(17, 31, 57), Ink = Color.FromArgb(30, 44, 66), Muted = Color.FromArgb(95, 111, 134), Blue = Color.FromArgb(37, 99, 235);
    private readonly string repository;
    private readonly LanDashboardControl lan;
    private readonly HostTools hostTools = new();
    private readonly string evidenceRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChatGPT", "Phân tán", "LocalDemo");
    private readonly ComboBox cases = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
    private readonly Button prepare = new ActionButton() { Text = "Chuẩn bị ca mới", Width = 145 }, next = new ActionButton() { Text = "Chạy bước kế tiếp", Width = 190 }, stop = new ActionButton() { Text = "Dừng cụm", Width = 110 }, report = new ActionButton() { Text = "Xem báo cáo", Width = 120 }, accounts = new ActionButton() { Text = "Tài khoản demo", Width = 130 }, resume = new ActionButton() { Text = "Tiếp tục phục hồi", Width = 150 };
    private readonly Label profile = new() { AutoSize = true, Text = "Chưa khởi tạo · dữ liệu LAN và DB cũ được giữ nguyên", ForeColor = Muted };
    private readonly Label verdict = new() { AutoSize = true, Text = "CHỌN CA ĐỂ BẮT ĐẦU", ForeColor = Blue, Font = new Font("Segoe UI", 12, FontStyle.Bold) };
    private readonly Label expectation = new() { Dock = DockStyle.Fill, ForeColor = Ink, Padding = new Padding(14), Font = new Font("Segoe UI", 11) };
    private readonly DataGridView steps = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Color.White,
        BorderStyle = BorderStyle.None
    };
    private readonly RichTextBox timeline = new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Navy, ForeColor = Color.FromArgb(205, 222, 245), Font = new Font("Consolas", 10), BorderStyle = BorderStyle.None };
    private readonly NodeCard[] cards = Enumerable.Range(1, 3).Select(i => new NodeCard(i)).ToArray();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private DemoEnvironment? environment;
    private DemoScenario? scenario;
    private bool busy, polling, closing, stopping, closePending;
    private CancellationTokenSource? operation;
    private Task runningAction = Task.CompletedTask;
    private Task? stoppingTask;
    public DashboardForm(string repo, string? lanProfile = null, bool openLan = false, string? recording = null)
    {
        repository = repo; Text = "DE6 · Theo dõi cụm & kiểm thử"; Size = new(1320, 760); MinimumSize = new(1100, 680); StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(241, 245, 250); Font = new("Segoe UI", 10); ForeColor = Ink;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(22) };
        layout.RowStyles.Add(new(SizeType.Absolute, 90)); layout.RowStyles.Add(new(SizeType.Absolute, 60)); layout.RowStyles.Add(new(SizeType.Absolute, 212));
        layout.RowStyles.Add(new(SizeType.Absolute, 60)); layout.RowStyles.Add(new(SizeType.Absolute, 66)); layout.RowStyles.Add(new(SizeType.Percent, 58)); layout.RowStyles.Add(new(SizeType.Percent, 42));
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Navy, Padding = new Padding(18) };
        header.Controls.Add(new Label { Text = "DE6  /  GIÁM SÁT & KIỂM THỬ", ForeColor = Color.White, Font = new Font("Segoe UI", 21, FontStyle.Bold), AutoSize = true, Location = new(18, 10) });
        header.Controls.Add(new Label { Text = "LOCAL   ·   T06–T15   ·   3 server trên một máy   ·   TCP/TLS và SQL thật", ForeColor = Color.FromArgb(173, 197, 231), AutoSize = true, Location = new(21, 55) });
        var info = new Panel { Dock = DockStyle.Fill, Padding = new(0, 5, 0, 0) };
        profile.AutoSize = false; profile.AutoEllipsis = true; profile.Dock = DockStyle.Fill; profile.TextAlign = ContentAlignment.MiddleLeft;
        info.Controls.Add(profile); info.Controls.Add(hostTools);
        hostTools.Requested += async () => await Do(async () =>
        {
            if (scenario is { CanRunT10Handover: true } current && hostTools.Confirm(current.Environment, false))
                await current.RunT10Handover(true);
        });
        var nodes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
        foreach (var c in cards) { nodes.ColumnStyles.Add(new(SizeType.Percent, 33.333f)); nodes.Controls.Add(c); }
        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 12, 0, 0), WrapContents = false, AutoScroll = true };
        cases.Items.AddRange(DemoCase.Automated.ToArray());
        cases.DropDownWidth = 365;
        cases.SelectedIndex = 0;
        foreach (var b in new[] { prepare, next, stop, report, accounts, resume }) { b.Height = 36; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderColor = Color.FromArgb(207, 218, 232); b.BackColor = Color.White; }
        prepare.BackColor = Blue; prepare.ForeColor = Color.White; next.BackColor = Color.FromArgb(225, 237, 255);
        controls.Controls.AddRange([cases, prepare, next, stop, report, accounts, resume]);
        var state = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Color.FromArgb(225, 237, 255) };
        state.ColumnStyles.Add(new(SizeType.Absolute, 215)); state.ColumnStyles.Add(new(SizeType.Percent, 100)); verdict.Margin = new Padding(14, 20, 0, 0); state.Controls.Add(verdict); state.Controls.Add(expectation);
        steps.Columns.Add(new DataGridViewTextBoxColumn { Name = "number", HeaderText = "#", Width = 42 });
        steps.Columns.Add(new DataGridViewTextBoxColumn { Name = "step", HeaderText = "Bước thực hiện", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 43 });
        steps.Columns.Add(new DataGridViewTextBoxColumn { Name = "expected", HeaderText = "Bằng chứng / kết quả cần thấy", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 45 });
        steps.Columns.Add(new DataGridViewTextBoxColumn { Name = "status", HeaderText = "Trạng thái", Width = 115 });
        steps.DefaultCellStyle.WrapMode = DataGridViewTriState.True; steps.DefaultCellStyle.Padding = new Padding(6); steps.ColumnHeadersHeight = 36;
        steps.EnableHeadersVisualStyles = false; steps.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(230, 237, 247); steps.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        layout.Controls.Add(header); layout.Controls.Add(info); layout.Controls.Add(nodes); layout.Controls.Add(controls); layout.Controls.Add(state); layout.Controls.Add(steps); layout.Controls.Add(timeline);
        var tabs = new TabControl { Dock = DockStyle.Fill }; var localPage = new TabPage("Local · một máy"); localPage.Controls.Add(layout); var lanPage = new TabPage("LAN · ba máy"); lan = new LanDashboardControl(repo); lanPage.Controls.Add(lan); tabs.TabPages.Add(localPage); tabs.TabPages.Add(lanPage);
        Controls.Add(tabs);
        if(openLan || lanProfile is not null || recording != null) tabs.SelectedTab=lanPage;
        if (recording != null) Shown += async (_,_) => await lan.OpenRecording(recording);
        else if(lanProfile is not null) Shown += async (_,_) => await lan.ConnectFromLauncher(lanProfile);
        var area=Screen.FromControl(this).WorkingArea;Size=new(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
        foreach(var button in new[]{prepare,next,stop,report,accounts,resume}) Visuals.Style(button,button==prepare || button==next,button==stop);
        var menu = new ContextMenuStrip(); foreach (int id in new[] { 1, 2, 3 }) { int selected = id; menu.Items.Add("Mở quầy C" + id, null, async (_, _) => await Do(async () => await environment!.OpenClient(selected, operation?.Token ?? default))); }
        foreach (var c in cards) c.OpenClient += id => { if (environment?.IsRunning == true) menu.Show(Cursor.Position); };
        prepare.Click += async (_, _) => await Do(Prepare);
        next.Click += async (_, _) => await Do(Advance);
        stop.Click += async (_, _) =>
        {
            try { await RequestStop(); }
            catch (Exception e) { Log("DỪNG CHƯA XONG · " + e.Message); MessageBox.Show(this, e.Message, "Kiểm tra tiến trình còn lại"); }
        };
        resume.Click += async (_, _) => await Do(async () =>
        {
            if (scenario is null) return;
            bool approved = !scenario.RecoveryNeedsAuthority || MessageBox.Show(this, "Tiếp tục đúng request/RunId/checkpoint hiện tại và cấp quyền sau khi kiểm chứng?", "Tiếp tục phục hồi", MessageBoxButtons.YesNo) == DialogResult.Yes;
            if (approved) await scenario.ResumeRecovery(approved);
        });
        report.Click += (_, _) => { if (scenario is not null) Process.Start(new ProcessStartInfo(Path.Combine(scenario.Folder, "report.html")) { UseShellExecute = true }); };
        accounts.Click += (_, _) => { if (environment is not null) { using var dialog = new AccountsDialog(environment.Profile.Accounts); dialog.ShowDialog(this); } };
        timer.Tick += async (_, _) => await Poll(); timer.Start(); FormClosing += OnClosingAsync;
        Buttons(); Log("Sẵn sàng. Chọn ca rồi Chuẩn bị ca mới. Mỗi ca dùng ba database riêng; không reset dữ liệu đang có.");
    }
    private async Task Prepare()
    {
        if (scenario is not null && scenario.Verdict != "PASS" && MessageBox.Show(this, "Ca hiện tại chưa hoàn tất. Dừng ca và giữ bằng chứng để chuẩn bị profile mới?", "Đổi ca", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        if (cases.SelectedItem is not DemoCase selected) return;
        await Stop();
        Log($"Đang tạo profile và ba database riêng cho {selected.DisplayId}…");
        DemoEnvironment.EnsurePortsFree();
        var token = operation?.Token ?? default;
        var p = await Task.Run(() => DemoProfile.CreateAsync(repository, evidenceRoot, token), token);
        token.ThrowIfCancellationRequested();
        environment = new(p); await environment.Start(token); token.ThrowIfCancellationRequested(); scenario = new(environment, selected.TechnicalId);
        scenario.Changed += message => { if (!IsDisposed) BeginInvoke(() => { Log(message); Render(); }); };
        profile.Text = $"{p.ProfileId}  ·  Dataset {p.DatasetId}  ·  SQL local  ·  Chưa cấp Primary"; Render(); await Poll();
    }
    private async Task Advance()
    {
        if (scenario is null || scenario.NextStep >= scenario.Steps.Count) return;
        var step = scenario.Steps[scenario.NextStep]; bool approved = false;
        if (step.RequiresAuthority)
        {
            approved = MessageBox.Show(this, step.Title + "\n\n" + step.Expected + "\n\nXác nhận thao tác cấp quyền trên profile LOCAL này?", "Xác nhận người vận hành", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            if (!approved) return;
        }
        await scenario.Advance(approved); Render();
    }
    private async Task Stop()
    {
        hostTools.CloseViewer();
        if (scenario is not null) { await scenario.DisposeAsync(); Log("Đã lưu bằng chứng và gỡ các hook còn truy cập được."); }
        if (environment is not null) { await environment.Stop(); scenario?.MarkCleanup("STOPPED_VERIFIED"); Log("Đã dừng các tiến trình thuộc profile; dữ liệu SQL được giữ."); }
        foreach (var c in cards) c.Clear();
    }
    private async Task Do(Func<Task> action)
    {
        if (busy || stopping) return;
        busy = true; var cancel = new CancellationTokenSource(); operation = cancel; Buttons();
        runningAction = ExecuteAction(action, cancel);
        await runningAction;
    }
    private async Task ExecuteAction(Func<Task> action, CancellationTokenSource cancel)
    {
        try { await action(); }
        catch (Exception e) when (cancel.IsCancellationRequested) { Log("Đã hủy bước; giữ nguyên request, checkpoint và bằng chứng. " + e.GetType().Name); }
        catch (Exception e) { Log("LỖI · " + e.Message); MessageBox.Show(this, e.Message, "Thao tác chưa hoàn tất", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally
        {
            if (ReferenceEquals(operation, cancel)) operation = null;
            cancel.Dispose(); busy = false; Render(); Buttons();
        }
    }
    private Task RequestStop()
    {
        if (stoppingTask is { IsCompleted: false }) return stoppingTask;
        return stoppingTask = StopRequested();
    }
    private async Task StopRequested()
    {
        stopping = true; operation?.Cancel(); scenario?.CancelActiveStep(); Buttons();
        Log("Đang hủy bước và dừng các tiến trình của profile…");
        try { await runningAction; await Stop(); }
        finally { stopping = false; Render(); Buttons(); }
    }
    private async Task Poll()
    {
        if (polling || environment?.IsRunning != true || closing || closePending || stopping) return; polling = true;
        var current = environment;
        try
        {
            await Task.WhenAll(cards.Select(async card =>
        {
            try { var status = await current.Rpc.Status(card.Id); if (!closing && !stopping && ReferenceEquals(environment, current) && current.IsRunning) card.Update(status); }
            catch (Exception) { if (!closing && !stopping && ReferenceEquals(environment, current) && current.IsRunning) card.Unreachable(); }
        }));
        }
        finally { polling = false; }
    }
    private void Render()
    {
        if (scenario is null) return;
        if (environment is not null) profile.Text = $"LOCAL · {scenario.DisplayId} · {environment.Profile.ProfileId} · Dataset {environment.Profile.DatasetId}";
        steps.Rows.Clear(); for (int i = 0; i < scenario.Steps.Count; i++) { var s = scenario.Steps[i]; int row = steps.Rows.Add(i + 1, s.Title, s.Expected, i < scenario.NextStep ? "DONE" : i == scenario.NextStep ? scenario.Verdict : "WAIT"); if (i < scenario.NextStep) steps.Rows[row].DefaultCellStyle.ForeColor = Color.FromArgb(18, 126, 81); }
        verdict.Text = scenario.Verdict; verdict.ForeColor = scenario.Verdict == "PASS" ? Color.FromArgb(18, 126, 81) : scenario.Verdict is "FAIL" or "BLOCKED" ? Color.Firebrick : Blue;
        expectation.Text = scenario.Error ?? (scenario.NextStep < scenario.Steps.Count ? scenario.Steps[scenario.NextStep].Expected : "Đã đối chiếu bằng chứng. Báo cáo LOCAL đã được lưu.");
        steps.ClearSelection(); if (scenario.NextStep < steps.Rows.Count) steps.Rows[scenario.NextStep].Selected = true; Buttons();
    }
    private void Buttons()
    {
        hostTools.UpdateCase(stopping ? null : environment, !busy && scenario?.CanRunT10Handover == true);
        prepare.Enabled = cases.Enabled = !busy && !stopping; next.Enabled = !busy && !stopping && scenario is not null && scenario.NextStep < scenario.Steps.Count && scenario.Verdict == "READY";
        stop.Enabled = !stopping && (busy || environment?.IsRunning == true); stop.Text = busy ? "Hủy & dừng" : "Dừng cụm"; report.Enabled = scenario is not null; accounts.Enabled = !stopping && environment is not null;
        resume.Enabled = !busy && !stopping && environment?.IsRunning == true && scenario?.CanResumeRecovery == true;
        next.Text = scenario is not null && scenario.NextStep < scenario.Steps.Count && scenario.Steps[scenario.NextStep].RequiresAuthority ? "Xác nhận & cấp quyền" : "Chạy bước kế tiếp";
    }
    private void Log(string message) { timeline.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + message + "\n"); if (timeline.Lines.Length > 400) timeline.Lines = timeline.Lines.TakeLast(300).ToArray(); timeline.SelectionStart = timeline.TextLength; timeline.ScrollToCaret(); }
    public async Task RunLanBenchmarkSmoke(string controllerPath, string directory)
    {
        if(Controls[0] is TabControl tabs) tabs.SelectedIndex=1;
        await lan.RunBenchmarkSmoke(controllerPath,directory);
    }
    public async Task RunLanSmoke(string controllerPath, string directory)
    {
        if (Controls[0] is TabControl tabs) tabs.SelectedIndex = 1;
        await lan.RunSmoke(controllerPath, directory);
    }
    public async Task RunSmoke(string directory)
    {
        directory = Path.GetFullPath(directory); Directory.CreateDirectory(directory); timer.Stop();
        var checks = new List<string>();
        void Capture(string name) { using var bitmap = new Bitmap(Width, Height); DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size)); bitmap.Save(Path.Combine(directory, name + ".png")); }
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException("UI smoke: " + name); checks.Add(name); }
        try
        {
            Capture("00-dashboard-ready"); Check(!next.Enabled && prepare.Enabled, "No step can run before a profile exists");
            cases.SelectedIndex = Array.IndexOf(DemoScenario.CaseIds, "T10"); await Prepare(); Render(); await Poll(); Capture("01-three-hosts-recovering");
            Check(next.Enabled && steps.Rows.Count == scenario!.Steps.Count, "Steps and action are bound to the actual scenario");
            await scenario!.Advance(true); Render(); await Poll(); Capture("02-bootstrap-ready");
            await scenario.Advance(); Render(); await Poll(); Capture("03-local-applied-not-stable");
            await scenario.Advance(); Render(); await Poll(); Capture("04-missing-replication");
            await scenario.Advance(); await scenario.Advance(); Render(); await Poll(); Capture("05-pass");
            Check(scenario.Verdict == "PASS" && !next.Enabled, "PASS only after all real T10 assertions and final SQL comparison");
            Check(report.Enabled && stop.Enabled, "Report and stop remain available at completion");
            string completedFolder = scenario.Folder;
            // Exercise the same Do/RequestStop handlers as the buttons, while a real recovery is paused.
            cases.SelectedIndex = Array.IndexOf(DemoScenario.CaseIds, "T29"); await Prepare();
            while (scenario!.NextStep < scenario.Steps.Count - 1) await scenario.Advance(true);
            scenario.Steps.Insert(scenario.NextStep, new DemoStep("Explicit recovery cancellation regression",
                "Pause a real Rejoin outside the normal read-only final audit",
                () => environment!.Recover("ui-cancel-rejoin", "Rejoin", 3, 2, token: scenario.Cancellation)));
            await environment!.Rpc.Arm(2, scenario.RunId, "AfterRecoveryStage", mode: "Pause");
            var running = Do(() => scenario.Advance());
            await DemoEnvironment.Wait(async () =>
            {
                var hooks = await environment.Rpc.Admin(2, new { type = "ADMIN_DEMO_STATUS", runId = scenario.RunId });
                return hooks.GetProperty("rules").EnumerateArray().Any(r => r.GetProperty("rule").GetProperty("point").GetString() == "AfterRecoveryStage" && r.GetProperty("hits").GetInt64() > 0);
            }, "UI recovery paused", seconds: 60);
            Check(busy && stop.Enabled, "Stop remains enabled during an active recovery");
            Render(); await Poll(); Capture("06-stop-enabled-during-recovery");
            var watch = Stopwatch.StartNew(); await RequestStop(); await running;
            Check(watch.Elapsed < TimeSpan.FromSeconds(10), "Stop cancels the active recovery and cleans up within ten seconds");
            Check(!busy && !environment.IsRunning && scenario.Verdict == "BLOCKED", "Cancelled UI scenario is BLOCKED, not PASS");
            Check(File.Exists(Path.Combine(environment.Profile.Root, "recovery", "pending.json")), "Cancelled UI retains pending recovery request");
            Capture("07-cancelled-and-stopped");
            DemoJson.Save(Path.Combine(directory, "ui-smoke.json"), new { mode = "LOCAL", method = "Application-owned WinForms smoke; actual handlers, live polling and native DrawToBitmap; no external desktop clicks", checks, completedFolder, cancelledFolder = scenario.Folder });
        }
        finally { await RequestStop(); }
    }
    private async void OnClosingAsync(object? sender, FormClosingEventArgs e)
    {
        if (closing) return; e.Cancel = true;
        if (closePending) return;
        closePending = true; timer.Stop();
        try { await Task.WhenAll(RequestStop(), lan.Shutdown()); closing = true; Close(); }
        catch (Exception ex) { closePending = false; timer.Start(); MessageBox.Show(ex.Message, "Chưa dừng sạch; kiểm tra tiến trình còn lại"); }
    }
    private sealed class NodeCard : Panel
    {
        public int Id { get; }
        public event Action<int>? OpenClient;
        private readonly Label role = new() { AutoSize = true, Font = new Font("Segoe UI", 16, FontStyle.Bold), Text = "CHƯA KHỞI TẠO", ForeColor = Muted };
        private readonly Label details = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f), ForeColor = Ink };
        private DateTime? lastSeen;
        public NodeCard(int id)
        {
            Id = id; Dock = DockStyle.Fill; BackColor = Color.White; Margin = new Padding(0, 0, 12, 10); Padding = new Padding(16);
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 }; table.RowStyles.Add(new(SizeType.Absolute, 32)); table.RowStyles.Add(new(SizeType.Absolute, 36)); table.RowStyles.Add(new(SizeType.Percent, 100));
            var title = new LinkLabel { Text = $"S{id}    ·    Mở quầy", AutoSize = true, Font = new Font("Segoe UI", 12, FontStyle.Bold), LinkColor = Blue }; title.LinkClicked += (_, _) => OpenClient?.Invoke(id);
            table.Controls.Add(title); table.Controls.Add(role); table.Controls.Add(details); Controls.Add(table); Clear();
        }
        public void Clear() { role.Text = "CHƯA KHỞI TẠO"; role.ForeColor = Muted; details.Text = $"127.0.0.1    Client {9000 + Id} / Peer {9100 + Id}\nĐang chờ profile local."; lastSeen = null; }
        public void Update(JsonElement s)
        {
            lastSeen = DateTime.Now; role.Text = s.GetProperty("role").GetString(); role.ForeColor = s.GetProperty("sqlHealthy").GetBoolean() ? Color.FromArgb(18, 126, 81) : Color.Firebrick;
            string optional(string key) => s.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "?";
            details.Text = $"127.0.0.1 · Client {9000 + Id} / Peer {9100 + Id} / Agent {9200 + Id}\n" +
                $"SQL: {(s.GetProperty("sqlHealthy").GetBoolean() ? "OK" : "LỖI")}    Epoch {optional("epoch")}    Leader S{optional("acceptedLeaderId")}\n" +
                $"Local {optional("localAppliedIndex")}   /   Stable {optional("stableIndex")}   /   Lag {optional("followerLag")}\n" +
                $"Retry {optional("replicationRetryCount")} · Queue {optional("queueDepth")} · Pending {optional("pendingReplication")}\n" +
                $"Candidate {optional("electionCandidateId")} · " +
                $"{(optional("blockReason") == "?" ? "Đã nhận trạng thái lúc " + lastSeen.Value.ToString("HH:mm:ss") : optional("blockReason"))}";
        }
        public void Unreachable() { role.Text = "KHÔNG LIÊN LẠC ĐƯỢC"; role.ForeColor = Color.FromArgb(190, 111, 12); if (lastSeen is null) details.Text = "Chưa nhận được trạng thái.\nKhông suy luận server crash từ timeout."; }
    }
}
