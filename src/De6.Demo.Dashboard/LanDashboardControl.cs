using System.Diagnostics;
using System.Text.Json;
using De6.Contracts;
using De6.Demo;

namespace De6.Demo.Dashboard;

public sealed class LanDashboardControl : UserControl
{
    private readonly string repository;
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 };
    private readonly ComboBox cases = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
    private readonly TextBox[] ips = Enumerable.Range(1, 3).Select(_ => new TextBox { Width = 132 }).ToArray();
    private readonly TextBox path = new() { Width = 450, ReadOnly = true };
    private readonly Button export = new() { Text = "Tạo bộ demo LAN", AutoSize = true }, load = new() { Text = "Chọn profile", AutoSize = true }, connect = new() { Text = "Kết nối", AutoSize = true }, prepare = new() { Text = "Chuẩn bị ca mới", AutoSize = true }, next = new() { Text = "Chạy bước kế tiếp", AutoSize = true }, stop = new() { Text = "Ngắt theo dõi", AutoSize = true }, accounts = new() { Text = "Tài khoản / Copy", AutoSize = true }, client = new() { Text = "Mở quầy", AutoSize = true }, report = new() { Text = "Báo cáo", AutoSize = true }, resume = new() { Text = "Tiếp tục phục hồi", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, Text = "LAN · Chọn theo dõi cụm hiện tại hoặc nạp profile controller của bộ demo.", Padding = new(8) };
    private readonly DataGridView nodes = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White };
    private readonly DataGridView steps = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White };
    private readonly RichTextBox log = new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.FromArgb(17, 31, 57), ForeColor = Color.White, Font = new("Consolas", 10) };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1500 };
    private DemoProfile? session, view;
    private DemoEnvironment? environment;
    private DemoScenario? scenario;
    private bool busy, polling, stopping;
    private Task running = Task.CompletedTask, stopTask = Task.CompletedTask;
    private CancellationTokenSource? operation;
    private readonly Dictionary<int, string> observations = [];
    public LanDashboardControl(string repo)
    {
        repository = repo; Dock = DockStyle.Fill; Font = new("Segoe UI", 10); Padding = new(16);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8 };
        layout.RowStyles.Add(new(SizeType.Absolute, 55)); layout.RowStyles.Add(new(SizeType.Absolute, 55)); layout.RowStyles.Add(new(SizeType.Absolute, 55)); layout.RowStyles.Add(new(SizeType.Absolute, 54));
        layout.RowStyles.Add(new(SizeType.Absolute, 160)); layout.RowStyles.Add(new(SizeType.Absolute, 60)); layout.RowStyles.Add(new(SizeType.Percent, 55)); layout.RowStyles.Add(new(SizeType.Percent, 45));
        var title = new Label { Text = "LAN  /  THEO DÕI & ĐIỀU KHIỂN 3 MÁY", Dock = DockStyle.Fill, BackColor = Color.FromArgb(17, 31, 57), ForeColor = Color.White, Font = new("Segoe UI", 18, FontStyle.Bold), Padding = new(10) };
        var addresses = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, Padding = new(0, 10, 0, 0) };
        NodeEndpoint[] endpoints = [];
        try { endpoints = ConfigurationFile.ReadServer(Path.Combine(repo, "config", "lan", "s3.json")).Nodes; } catch (Exception e) { Log("Chưa đọc được membership LAN: " + e.Message); }
        for (int i = 0; i < 3; i++) { addresses.Controls.Add(new Label { Text = "S" + (i + 1), AutoSize = true, Padding = new(0, 5, 0, 0) }); ips[i].Text = endpoints.FirstOrDefault(n => n.NodeId == i + 1)?.Host ?? ""; addresses.Controls.Add(ips[i]); }
        addresses.Controls.Add(export);
        mode.Items.AddRange(["Cụm hiện tại · chỉ theo dõi", "Bộ demo LAN · điều khiển qua agent"]); mode.SelectedIndex = 0;
        var connection = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, Padding = new(0, 8, 0, 0) }; connection.Controls.AddRange([mode, path, load, connect]);
        foreach (string key in new[] { "Node", "Địa chỉ client / peer / agent", "Trạng thái Host", "SQL / Epoch / Leader", "Local / Stable / Lag", "Agent / nhận lúc" }) nodes.Columns.Add(key, key);
        nodes.Columns[0].FillWeight = 25; nodes.Columns[1].FillWeight = 145; nodes.Columns[2].FillWeight = 135; nodes.Columns[5].FillWeight = 155;
        nodes.DefaultCellStyle.WrapMode = DataGridViewTriState.True; nodes.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        for (int i = 1; i <= 3; i++) nodes.Rows.Add("S" + i, "—", "CHƯA KẾT NỐI", "—", "—", "—");
        foreach (string key in new[] { "#", "Bước", "Kết quả cần thấy", "Trạng thái" }) steps.Columns.Add(key, key);
        steps.Columns[0].FillWeight = 10; steps.Columns[1].FillWeight = 90; steps.Columns[2].FillWeight = 100; steps.Columns[3].FillWeight = 25;
        steps.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        steps.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        cases.Items.AddRange(DemoScenario.CaseIds.Select(c => (object)(c + " · " + DemoScenario.Names[c])).ToArray()); cases.SelectedIndex = 0;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, Padding = new(0, 10, 0, 0) }; actions.Controls.AddRange([cases, prepare, next, stop, accounts, client, report, resume]);
        layout.Controls.Add(title); layout.Controls.Add(addresses); layout.Controls.Add(connection); layout.Controls.Add(status); layout.Controls.Add(nodes); layout.Controls.Add(actions); layout.Controls.Add(steps); layout.Controls.Add(log); Controls.Add(layout);
        export.Click += async (_, _) => await Do(Export);
        load.Click += (_, _) => { using var picker = new OpenFileDialog { Filter = "Controller profile (profile.json)|profile.json", Title = "Chọn controller/profile.json · giữ khóa operator trên máy điều phối" }; if (picker.ShowDialog(this) == DialogResult.OK) path.Text = picker.FileName; };
        connect.Click += async (_, _) => await Do(Connect);
        prepare.Click += async (_, _) => await Do(Prepare);
        next.Click += async (_, _) => await Do(Advance);
        stop.Click += async (_, _) => { try { await Shutdown(); } catch (Exception e) { Log("DỪNG CHƯA XÁC MINH · " + e.Message); MessageBox.Show(this, e.Message, "LAN chưa dừng sạch"); } };
        accounts.Click += (_, _) => { if (view is not null) { using var dialog = new AccountsDialog(view.Accounts); dialog.ShowDialog(this); } };
        client.Click += async (_, _) => await Do(async () =>
        {
            if (environment is null) return;
            var menu = new ContextMenuStrip(); for (int i = 1; i <= 3; i++) { int id = i; menu.Items.Add("Quầy C" + id, null, async (_, _) => await Do(() => environment.OpenClient(id, operation?.Token ?? default))); }
            menu.Items.Add("Xuất gói client C2 cho máy thứ tư", null, (_, _) =>
            {
                using var folder = new FolderBrowserDialog { Description = "Chọn thư mục nhận gói client ca hiện tại" };
                if (folder.ShowDialog(this) == DialogResult.OK)
                {
                    try { var package = DemoClientPackage.Export(environment.Profile, 2, folder.SelectedPath); MessageBox.Show(this, package, "Gói client ca hiện tại"); }
                    catch (Exception error) { MessageBox.Show(this,error.Message,"Không xuất được gói"); }
                }
            });
            menu.Show(client, new Point(0, client.Height)); await Task.CompletedTask;
        });
        report.Click += (_, _) => { if (scenario is not null) Process.Start(new ProcessStartInfo(Path.Combine(scenario.Folder, "report.html")) { UseShellExecute = true }); };
        resume.Click += async (_, _) => await Do(async () =>
        {
            if (scenario is null) return;
            if (!scenario.RecoveryNeedsAuthority || MessageBox.Show(this, "Tiếp tục request/RunId/checkpoint hiện tại và cấp quyền trên cụm demo LAN?", "LAN recovery", MessageBoxButtons.YesNo) == DialogResult.Yes) await scenario.ResumeRecovery(true);
        });
        timer.Tick += async (_, _) => await Poll(); timer.Start(); Buttons();
    }
    private void Log(string text)
    {
        log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + "\n");
        if (log.Lines.Length > 400) log.Lines = log.Lines.TakeLast(300).ToArray(); log.SelectionStart = log.TextLength; log.ScrollToCaret();
    }
    private async Task Export()
    {
        Directory.CreateDirectory(DemoLan.EvidenceRoot);
        using var picker = new FolderBrowserDialog { Description = "Lưu bộ demo LAN (controller và S1/S2/S3)", SelectedPath = DemoLan.EvidenceRoot };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        using var secretDialog = new TransferPasswordDialog();
        if (secretDialog.ShowDialog(this) != DialogResult.OK) return;
        var endpoints = ips.Select((ip, i) => new NodeEndpoint(i + 1, ip.Text.Trim(), 9001, 9100)).ToArray();
        var profile = await Task.Run(() => DemoLan.Export(repository, picker.SelectedPath, endpoints));
        foreach (var node in profile.Nodes)
        {
            var folder = Path.Combine(Directory.GetParent(profile.Root)!.FullName, $"S{node.Id}");
            DemoSecrets.Export(Path.Combine(folder, "profile.json"), Path.Combine(folder, "secrets-transfer.json"), secretDialog.Password);
        }
        path.Text = profile.Path; mode.SelectedIndex = 1;
        Log("Đã tạo bộ LAN tại " + Directory.GetParent(profile.Root)!.FullName + ". Chưa tạo DB hay bật server.");
        MessageBox.Show(this, "Copy riêng thư mục S1 cho Huy, S2 cho Khoa, S3 cho máy bạn.\nMỗi máy chạy scripts/start-lan-agent.ps1 theo README trong gói.\nGiữ controller/operator.pfx trên máy điều phối.\nSau khi ba agent sẵn sàng, bấm Kết nối rồi Chuẩn bị ca mới.", "Bộ demo LAN đã tạo");
        Process.Start(new ProcessStartInfo(Directory.GetParent(profile.Root)!.FullName) { UseShellExecute = true });
    }
    private async Task Connect()
    {
        if (scenario is not null && environment?.IsRunning == true) throw new InvalidOperationException("Dừng ca demo đang có trước khi đổi kết nối.");
        scenario = null; steps.Rows.Clear();
        if (environment is not null) await environment.Stop(); environment = null; session = null; view = null; observations.Clear();
        if (mode.SelectedIndex == 0)
        {
            view = DemoLan.Existing(repository); environment = new(view); await environment.Start(operation?.Token ?? default);
            Log("Theo dõi membership/pin trong config/lan; không bật/tắt server, không thay đổi DB.");
        }
        else
        {
            var selected = DemoProfile.Load(path.Text);
            if (selected.Mode != "LAN" || selected.ProfileId != selected.LanSessionId) throw new InvalidDataException("Chọn profile gốc trong thư mục controller, không chọn S1/S2/S3 hoặc case cũ.");
            if (!File.Exists(selected.AdminCertificate)) throw new InvalidDataException("Không tìm thấy khóa operator của controller.");
            foreach (var n in selected.Nodes)
            {
                var agent = await new DemoRpc(selected).Agent(n.Id, new { type = "STATUS" }, operation?.Token ?? default); DemoEnvironment.Check(agent);
                if (agent.GetProperty("lanSessionId").GetString() != selected.LanSessionId) throw new InvalidDataException("Agent S" + n.Id + " thuộc bộ LAN khác.");
                Log("READY · Agent S" + n.Id + " tại " + n.Host + ":" + n.AgentPort);
            }
            session = selected; view = session;
            Log("Ba agent đã kết nối. Chuẩn bị ca mới sẽ tạo ba DB riêng trên từng máy.");
        }
        if (view is not null) foreach (var n in view.Nodes) ips[n.Id - 1].Text = n.Host;
        await Poll(); Render();
    }
    private async Task Prepare()
    {
        if (session is null) throw new InvalidOperationException("Kết nối bộ demo LAN trước.");
        if (scenario is not null && scenario.Verdict != "PASS" && MessageBox.Show(this, "Dừng ca dang dở, giữ bằng chứng và tạo dữ liệu demo mới trên ba máy?", "Ca LAN mới", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        await StopCase(); scenario = null;
        var p = DemoLan.CreateCase(session); view = p; environment = new(p);
        Log("Chuẩn bị profile " + p.ProfileId + " trên ba agent; giữ nguyên DB trước đó.");
        await environment.Start(operation?.Token ?? default);
        scenario = new(environment, cases.Text[..3]);
        scenario.Changed += message => { if (!IsDisposed) BeginInvoke(() => { Log(message); Render(); }); };
        Log("READY · Host đã bật ở RECOVERING. Bước bootstrap cần xác nhận người vận hành."); await Poll(); Render();
    }
    private async Task Advance()
    {
        if (scenario is null || scenario.NextStep >= scenario.Steps.Count) return;
        var step = scenario.Steps[scenario.NextStep]; bool approved = !step.RequiresAuthority;
        if (step.RequiresAuthority) approved = MessageBox.Show(this, step.Title + "\n" + step.Expected + "\n\nXác nhận cấp quyền trên bộ demo LAN này?", "LAN authority", MessageBoxButtons.YesNo) == DialogResult.Yes;
        if (approved) await scenario.Advance(true); Render();
    }
    private async Task StopCase()
    {
        if (scenario is not null) await scenario.DisposeAsync();
        if (environment is not null)
        {
            try { await environment.Stop(); scenario?.MarkCleanup("STOPPED_VERIFIED"); }
            catch (Exception e) { scenario?.MarkCleanup("STOP_FAILED: " + e.Message); throw; }
        }
    }
    public Task Shutdown()
    {
        if (!stopTask.IsCompleted) return stopTask;
        return stopTask = StopRequested();
    }
    private async Task StopRequested()
    {
        stopping = true; operation?.Cancel(); scenario?.CancelActiveStep(); Buttons();
        try
        {
            await running; await StopCase();
            Log(scenario is null ? "Đã ngắt theo dõi; server từ xa giữ nguyên." : "Đã xác minh dừng Host/worker của ca trên ba máy. Agent và DB được giữ lại.");
            if (scenario is not null) foreach (DataGridViewRow row in nodes.Rows) { row.Cells[2].Value = "ĐÃ DỪNG · đã xác minh"; row.Cells[5].Value = "Agent giữ chạy · số liệu trước khi dừng"; }
            if (scenario is null) { view = null; environment = null; session = null; }
        }
        finally { stopping = false; Render(); }
    }
    private async Task Do(Func<Task> action)
    {
        if (busy || stopping) return; busy = true; operation = new(); Buttons(); running = Execute(action); await running;
    }
    private async Task Execute(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) when (operation?.IsCancellationRequested == true) { Log("Đã hủy; giữ request/checkpoint. " + e.GetType().Name); }
        catch (OperationCanceledException) { Log("Đã hủy; giữ request/checkpoint và bằng chứng."); }
        catch (Exception e) { Log("BLOCKED · " + e.Message); MessageBox.Show(this, e.Message, "Thao tác LAN chưa hoàn tất"); }
        finally { operation?.Dispose(); operation = null; busy = false; Render(); }
    }
    private async Task Poll()
    {
        if (polling || stopping || view is null || IsDisposed || scenario is not null && environment?.IsRunning != true) return; polling = true; var current = view;
        try
        {
            var rpc = new DemoRpc(current);
            await Task.WhenAll(current.Nodes.Select(async n =>
            {
                JsonElement? host = null; string agentText = current.Mode == "LAN_MONITOR" ? "Theo dõi" : "Chưa liên lạc", error = "";
                try { host = await rpc.Status(n.Id); } catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
                if (current.Mode == "LAN")
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try { var a = await rpc.Agent(n.Id, new { type = "STATUS" }, deadline.Token); DemoEnvironment.Check(a); agentText = "Agent OK · " + (a.GetProperty("hostAlive").GetBoolean() ? "Host sống" : "Host dừng"); }
                    catch (Exception) { agentText = "Agent mất liên lạc"; }
                }
                if (IsDisposed || stopping || !ReferenceEquals(view, current)) return;
                var row = nodes.Rows[n.Id - 1]; row.Cells[1].Value = $"{n.Host} · {n.ClientPort} / {n.PeerPort} / {n.AgentPort}";
                if (host is { } h)
                {
                    string Value(string key) => h.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "?";
                    row.Cells[2].Value = Value("role"); row.Cells[3].Value = $"{(h.GetProperty("sqlHealthy").GetBoolean() ? "OK" : "LỖI")} / {Value("epoch")} / S{Value("acceptedLeaderId")}";
                    row.Cells[4].Value = $"{Value("localAppliedIndex")} / {Value("stableIndex")} / {Value("followerLag")}";
                }
                else row.Cells[2].Value = "KHÔNG LIÊN LẠC · số liệu cũ";
                row.Cells[5].Value = agentText + " · " + DateTime.Now.ToString("HH:mm:ss");
                var observation = JsonSerializer.Serialize(new { node = n.Id, host, error, agent = agentText });
                if (!observations.TryGetValue(n.Id, out var old) || old != observation)
                {
                    observations[n.Id] = observation;
                    File.AppendAllText(Path.Combine(current.Root, "lan-observations.jsonl"), JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, node = n.Id, host, error, agent = agentText }) + "\n");
                }
            }));
        }
        catch (Exception e) { Log("Chưa lưu/đọc được trạng thái LAN: " + e.GetType().Name); }
        finally { polling = false; }
    }
    private void Render()
    {
        if (scenario is null) status.Text = view is null ? "LAN · Chưa kết nối." : $"{view.Mode} · Dataset {view.DatasetId} · {view.Root}";
        else
        {
            status.Text = $"LAN · {scenario.CaseId} · {scenario.Verdict} · " + (scenario.Error ?? "Profile " + view?.ProfileId);
            steps.Rows.Clear(); for (int i = 0; i < scenario.Steps.Count; i++) { var s = scenario.Steps[i]; steps.Rows.Add(i + 1, s.Title, s.Expected, i < scenario.NextStep ? "DONE" : i == scenario.NextStep ? scenario.Verdict : "WAIT"); }
        }
        Buttons();
    }
    private void Buttons()
    {
        connect.Enabled = mode.Enabled = load.Enabled = export.Enabled = !busy && !stopping && (scenario is null || environment?.IsRunning != true);
        foreach (var ip in ips) ip.Enabled = export.Enabled;
        prepare.Enabled = cases.Enabled = !busy && !stopping && session is not null;
        next.Enabled = !busy && !stopping && scenario?.Verdict == "READY";
        if (scenario?.NextStep < scenario?.Steps.Count) next.Text = scenario!.Steps[scenario.NextStep].RequiresAuthority ? "Xác nhận & cấp quyền" : "Chạy bước kế tiếp";
        stop.Enabled = !stopping && (busy || view is not null); stop.Text = busy ? "Hủy và dừng" : scenario is null ? "Ngắt theo dõi" : "Dừng ca LAN";
        accounts.Enabled = !stopping && view?.Accounts.Count > 0; client.Enabled = !busy && !stopping && environment?.IsRunning == true;
        report.Enabled = scenario is not null; resume.Enabled = !busy && !stopping && environment?.IsRunning == true && scenario?.CanResumeRecovery == true;
    }
    public async Task RunSmoke(string controllerPath, string directory)
    {
        Directory.CreateDirectory(directory); timer.Stop();
        var checks = new List<string>();
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks.Add(name); }
        void Capture(string name) { using var bitmap = new Bitmap(Width, Height); DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size)); bitmap.Save(Path.Combine(directory, name + ".png")); }
        mode.SelectedIndex = 1; path.Text = controllerPath; await Connect(); await Poll(); Capture("00-agents-connected");
        Check(session is not null && prepare.Enabled, "Three remote agents connected before preparing SQL");
        cases.SelectedIndex = Array.IndexOf(DemoScenario.CaseIds, "T17"); await Prepare();
        while (scenario!.NextStep < scenario.Steps.Count) await scenario.Advance(true);
        Render(); await Poll(); Capture("01-t17-pass"); Check(scenario.Verdict == "PASS", "T17 reads remote worker evidence and completes final SQL audits");
        var completed = scenario.Folder;
        cases.SelectedIndex = Array.IndexOf(DemoScenario.CaseIds, "T29"); await Prepare();
        while (scenario!.NextStep < scenario.Steps.Count - 1) await scenario.Advance(true);
        await environment!.Rpc.Arm(2, scenario.RunId, "AfterRecoveryStage", mode: "Pause");
        var action = Do(() => scenario.Advance());
        await DemoEnvironment.Wait(async () =>
        {
            var hooks = await environment.Rpc.Admin(2, new { type = "ADMIN_DEMO_STATUS", runId = scenario.RunId });
            return hooks.GetProperty("rules").EnumerateArray().Any(r => r.GetProperty("rule").GetProperty("point").GetString() == "AfterRecoveryStage" && r.GetProperty("hits").GetInt64() > 0);
        }, "LAN recovery paused", seconds: 60);
        Check(busy && stop.Enabled, "LAN cancel remains enabled during recovery"); Render(); await Poll(); Capture("02-recovery-running");
        await Shutdown(); await action; Render(); Capture("03-cancelled-stopped");
        Check(scenario.Verdict == "BLOCKED" && !environment.IsRunning, "LAN cancellation never reports PASS");
        Check(File.Exists(Path.Combine(view!.Root, "recovery", "pending.json")), "Original recovery checkpoint is retained");
        foreach (var node in view.Nodes)
        {
            var state = await environment.Rpc.Agent(node.Id, new { type = "STATUS" });
            Check(!state.GetProperty("hostAlive").GetBoolean() && !state.GetProperty("workerAlive").GetBoolean(), "Owned remote processes stopped S" + node.Id);
        }
        DemoJson.Save(Path.Combine(directory, "lan-ui-smoke.json"), new { mode = "LAN_PROTOCOL", method = "Application-owned real WinForms handlers, polling and DrawToBitmap; physical topology is recorded by test runner", checks, completed, cancelled = scenario.Folder });
    }
    protected override void Dispose(bool disposing) { if (disposing) { timer.Stop(); timer.Dispose(); } base.Dispose(disposing); }
}
