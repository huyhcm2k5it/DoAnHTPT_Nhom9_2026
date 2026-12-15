using De6.Desktop;
using System.Diagnostics;
using System.Text.Json;
using De6.Contracts;
using De6.Demo;

namespace De6.Demo.Dashboard;

internal sealed class ClusterDashboardControl : UserControl
{
    private readonly string repository;
    private readonly BenchmarkPanel benchmarkPanel;
    private readonly bool local;
    private string ModeName => local ? "LOCAL" : "LAN";
    private bool CanPrepare => local || session != null;
    private static readonly string LocalRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChatGPT", "Phân tán", "LocalDemo");
    private readonly HostTools hostTools = new();
    private DemoManualHosts? manualHosts;
    private readonly long?[] readyEpochs = new long?[3];
    private readonly bool[] stoppedHosts = new bool[3];
    private bool isolatedPrimary;
    private readonly CasePanel replay = new() { Visible = false, Margin = Padding.Empty };
    private readonly Button archive = new ActionButton { Text = "Xem lại ca", AutoSize = true };
    private readonly Action<DemoScenario?> showFlow;
    private readonly CaseRecordingsView recordings;
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Margin = Padding.Empty };
    private int recordingRequest;
    private BenchmarkRun? benchmark;
    private bool benchmarkMode, benchmarkReady;
    private readonly ServerStatusCard[] serverCards=Enumerable.Range(1,3).Select(i=>new ServerStatusCard(i)).ToArray();
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 };
    private readonly ComboBox cases = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
    private readonly TextBox[] ips = Enumerable.Range(1, 3).Select(_ => new TextBox { Width = 132 }).ToArray();
    private readonly TextBox path = new() { Width = 450, ReadOnly = true };
    private readonly Button export = new ActionButton() { Text = "Tạo bộ demo LAN", AutoSize = true }, load = new ActionButton() { Text = "Chọn bộ kết nối", AutoSize = true }, connect = new ActionButton() { Text = "Kết nối", AutoSize = true }, prepare = new ActionButton() { Text = "Chuẩn bị ca mới", AutoSize = true }, next = new ActionButton() { Text = "Chạy bước kế tiếp", AutoSize = true }, stop = new ActionButton() { Text = "Ngắt theo dõi", AutoSize = true }, accounts = new ActionButton() { Text = "Tài khoản quầy", AutoSize = true }, client = new ActionButton() { Text = "Mở quầy bán vé", AutoSize = true }, report = new ActionButton() { Text = "Báo cáo", AutoSize = true }, resume = new ActionButton() { Text = "Tiếp tục phục hồi", AutoSize = true };
    private readonly Button manual = new ActionButton { Text="Bán vé thủ công · T01–T05",AutoSize=true };
    private readonly Label status = new() { AutoSize = true, Text = "LAN · Chọn theo dõi cụm hiện tại hoặc nạp profile controller của bộ demo.", Padding = new(8) };
    private readonly DataGridView nodes = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White };
    private readonly DataGridView steps = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White };
    private readonly RichTextBox log = new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.FromArgb(17, 31, 57), ForeColor = Color.White, Font = new("Consolas", 10) };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1500 };
    private DemoProfile? session, view;
    private DemoEnvironment? environment;
    private DemoScenario? scenario;
    private bool busy, polling, stopping, manualCase, manualReady;
    private Task running = Task.CompletedTask, stopTask = Task.CompletedTask;
    private CancellationTokenSource? operation;
    private readonly Dictionary<int, string> observations = [];
    public ClusterDashboardControl(string repo, bool local)
    {
        this.local = local;
        recordings = new(ModeName) { Visible = false };
        benchmarkPanel = new(local);
        repository = repo; Dock = DockStyle.Fill; Font = new("Segoe UI", 10); Padding = new(16);
        BackColor=Visuals.Surface;
        foreach(int h in new[]{66,50,50,42,150,94}) layout.RowStyles.Add(new(SizeType.Absolute,h));
        layout.RowStyles.Add(new(SizeType.Percent,100));
        var title = new Label { Text=local ? "ĐIỀU PHỐI DEMO  /  LOCAL · BA HOST TRÊN MỘT MÁY" : "ĐIỀU PHỐI DEMO  /  CỤM BA SERVER", Dock=DockStyle.Fill, BackColor=Visuals.Navy, ForeColor=Color.White, Font=new("Segoe UI",19,FontStyle.Bold), Padding=new(16,14,0,0), Margin=new(0,0,10,6) };
        var addresses=new FlowLayoutPanel { Dock=DockStyle.Fill,Margin=Padding.Empty,AutoScroll=true,WrapContents=false,Padding=new(0,4,0,0) };
        NodeEndpoint[] endpoints = [];
        if (!local)
        {
            try { endpoints = ConfigurationFile.ReadServer(Path.Combine(repo, "config", "lan", "s3.json")).Nodes; }
            catch (Exception e) { Log("Chưa đọc được membership LAN · " + e.Message); }
        }
        for (int i = 0; i < 3; i++) { addresses.Controls.Add(new Label { Text = "S" + (i + 1), AutoSize = true, Padding = new(0, 5, 0, 0) }); ips[i].Text = endpoints.FirstOrDefault(n => n.NodeId == i + 1)?.Host ?? ""; addresses.Controls.Add(ips[i]); }
        addresses.Controls.Add(export);
        mode.Items.AddRange(["Cụm hiện tại · chỉ theo dõi", "Bộ demo LAN · điều khiển qua agent"]); mode.SelectedIndex = 0;
        var connection = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoScroll = true, WrapContents = false, Padding = new(0, 8, 0, 0) }; connection.Controls.AddRange([mode, path, load, connect]);
        foreach (string key in new[] { "Node", "Địa chỉ client / peer / agent", "Trạng thái Host", "SQL / Epoch / Leader", "Local / Stable / Lag", "Agent / nhận lúc" }) nodes.Columns.Add(key, key);
        nodes.Columns[0].FillWeight = 25; nodes.Columns[1].FillWeight = 145; nodes.Columns[2].FillWeight = 135; nodes.Columns[5].FillWeight = 155;
        nodes.DefaultCellStyle.WrapMode = DataGridViewTriState.True; nodes.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        for (int i = 1; i <= 3; i++) nodes.Rows.Add("S" + i, "—", "CHƯA KẾT NỐI", "—", "—", "—");
        foreach (string key in new[] { "#", "Bước", "Kết quả cần thấy", "Trạng thái" }) steps.Columns.Add(key, key);
        steps.Columns[0].FillWeight = 10; steps.Columns[1].FillWeight = 90; steps.Columns[2].FillWeight = 100; steps.Columns[3].FillWeight = 25;
        steps.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        steps.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        cases.Items.AddRange(DemoCase.Automated.ToArray());
        cases.DropDownWidth = 365;
        cases.SelectedIndex = local ? Array.IndexOf(DemoScenario.CaseIds, "T16") : 0;
        if (local) cases.Width = 310;
        var actions = new FlowLayoutPanel { Dock=DockStyle.Fill,Margin=Padding.Empty,AutoScroll=true,WrapContents=true,Padding=new(0,3,0,0) };
        cases.Margin=new(0,7,8,3);
        actions.Controls.AddRange([cases,prepare,next,stop,archive,manual,accounts,client,report,resume]);
        actions.SetFlowBreak(archive,true);
        Visuals.Style(archive);
        archive.Click += async (_, _) => await OpenRecording();
        foreach(var button in new[]{export,load,connect,prepare,next,stop,manual,accounts,client,report,resume}) Visuals.Style(button,button==next || button==connect,button==stop);
        prepare.Text="1. Chuẩn bị ca";next.Text="2. Chạy bước tiếp";client.Text="Mở quầy bán vé";
        accounts.Text="Tài khoản quầy";report.Text="Xem bằng chứng";export.Text="Tạo phiên LAN mới";load.Text="Chọn phiên";
        var cardRow=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=3,Margin=Padding.Empty };
        foreach(var card in serverCards){cardRow.ColumnStyles.Add(new(SizeType.Percent,33.333f));cardRow.Controls.Add(card);}
        foreach (var card in serverCards)
        {
            card.LogsRequested += id => hostTools.ShowLogs(id);
            card.StopRequested += async id => await Do(() => ChangeHost(id, restore: false));
            card.RestoreRequested += async id => await Do(() => ChangeHost(id, restore: true));
        }
        var bottom=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,Margin=Padding.Empty };
        bottom.ColumnStyles.Add(new(SizeType.Percent,64));bottom.ColumnStyles.Add(new(SizeType.Percent,36));
        var stepPanel=new SurfacePanel { Dock=DockStyle.Fill,Margin=new(0,0,10,0),Padding=new(8) };
        var stepTitle=new Label {Text="KỊCH BẢN VÀ KẾT QUẢ",Dock=DockStyle.Top,Height=28,ForeColor=Visuals.Ink,Font=new("Segoe UI",10,FontStyle.Bold)};
        stepPanel.Controls.Add(steps);stepPanel.Controls.Add(stepTitle);
        var logPanel=new Panel { Dock=DockStyle.Fill,BackColor=Visuals.Navy,Padding=new(10) };
        var logTitle=new Label {Text="NHẬT KÝ THỰC TẾ",Dock=DockStyle.Top,Height=28,ForeColor=Color.White,Font=new("Segoe UI",10,FontStyle.Bold)};
        log.Font=new("Consolas",9);log.BorderStyle=BorderStyle.None;logPanel.Controls.Add(log);logPanel.Controls.Add(logTitle);
        bottom.Controls.Add(stepPanel,0,0);bottom.Controls.Add(logPanel,1,0);
        status.AutoSize=false;status.Dock=DockStyle.Fill;status.AutoEllipsis=true;status.ForeColor=Visuals.Muted;status.Padding=new(0,6,0,0);
        path.Width=390;mode.Width=270;Visuals.Grid(steps);Visuals.Grid(nodes);
        var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        content.Controls.AddRange([bottom, replay]);
        var original = new Panel { Dock = DockStyle.Fill };
        replay.AddTab("Các bước và log", original);
        var config = new ActionButton { Text = "Cấu hình LAN", Dock = DockStyle.Right, Width = 160 };
        Visuals.Style(config); title.Controls.Add(config); config.Visible = false;
        void ConfigRows(bool expanded)
        {
            addresses.Visible = connection.Visible = expanded;
            layout.RowStyles[1].Height = layout.RowStyles[2].Height = expanded ? 50 : 0;
            config.Text = expanded ? "Thu gọn" : "Cấu hình LAN";
        }
        config.Click += (_, _) => ConfigRows(layout.RowStyles[1].Height == 0);
        if (local)
        {
            ConfigRows(false);
            foreach (var card in serverCards) card.ResetState(true);
            Log("Chọn một ca rồi bấm Chuẩn bị ca để khởi động ba Host. Mỗi ca dùng ba DB mới trên SQL Express.");
            Log("Chọn Bán vé thủ công để xem log, ngắt và phục hồi từng Host trên ba thẻ server.");
            Log("Xem lại ca mở bản ghi Local đã lưu, không chạy lại giao dịch.");
        }
        bool showing = false, compact = false;
        showFlow = current =>
        {
            bool enabled = current != null;
            bool collapse = enabled || manualCase;
            if (showing != enabled || compact != collapse)
            {
                showing = enabled;
                compact = collapse;
                layout.SuspendLayout();
                bottom.Parent = enabled ? original : content;
                replay.Visible = enabled;
                config.Visible = !local && compact;
                ConfigRows(!local && !compact);
                layout.RowStyles[0].Height = compact ? 48 : 66;
                title.Padding = new(16, compact ? 3 : 14, 0, 0);
                layout.ResumeLayout(true);
            }
            replay.Follow(enabled ? current : null);
        };
        var statusRow = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        statusRow.Controls.Add(status);
        statusRow.Controls.Add(hostTools);
        hostTools.Requested += async () => await Do(() => Handover(false));
        layout.Controls.Add(title,0,0);layout.Controls.Add(addresses,0,1);layout.Controls.Add(connection,0,2);layout.Controls.Add(statusRow,0,3);layout.Controls.Add(cardRow,0,4);layout.Controls.Add(actions,0,5);layout.Controls.Add(content,0,6);var sections = new TabControl { Dock=DockStyle.Fill };
        var clusterPage = new TabPage("Cụm & kiểm thử");
        clusterPage.Controls.AddRange([layout, recordings]);
        recordings.BrowseRequested += async () => await OpenRecording();
        recordings.ReturnRequested += () =>
        {
            recordingRequest++;
            recordings.LeaveRecording();
            recordings.Visible = false;
            layout.Visible = true;
            layout.BringToFront();
        };
        var performancePage = new TabPage("Hiệu năng");performancePage.Controls.Add(benchmarkPanel);
        sections.TabPages.AddRange([clusterPage,performancePage]);Controls.Add(sections);
        benchmarkPanel.PrepareRequested += ()=>Do(()=>PrepareBenchmark());
        benchmarkPanel.RunRequested += ()=>Do(RunBenchmark);
        benchmarkPanel.StopRequested += ()=>operation?.Cancel();
        export.Click += async (_, _) => await Do(Export);
        load.Click += (_, _) => { using var picker = new OpenFileDialog { Filter = "Controller profile (profile.json)|profile.json", Title = "Chọn controller/profile.json · giữ khóa operator trên máy điều phối" }; if (picker.ShowDialog(this) == DialogResult.OK) path.Text = picker.FileName; };
        connect.Click += async (_, _) => await Do(Connect);
        prepare.Click += async (_, _) => await Do(Prepare);
        manual.Click += async (_,_)=>await Do(()=>PrepareCase(true));
        next.Click += async (_, _) => await Do(Advance);
        stop.Click += async (_, _) => { try { await Shutdown(); } catch (Exception e) { Log("DỪNG CHƯA XÁC MINH · " + e.Message); MessageBox.Show(this, e.Message, $"{ModeName} chưa dừng sạch"); } };
        accounts.Click += (_, _) => { if (view is not null) { using var dialog = new AccountsDialog(view.Accounts); dialog.ShowDialog(this); } };
        client.Click += (_, _) =>
        {
            if (environment?.IsRunning != true) return;
            var active = environment;
            var menu = new ContextMenuStrip();
            menu.Closed += (_, _) => { if (IsHandleCreated) BeginInvoke(() => menu.Dispose()); };
            for (int id = 1; id <= 3; id++)
            {
                int counter = id;
                string label = local ? $"Mở quầy C{counter} · tài khoản {(char)('A' + counter - 1)}" : $"Mở quầy C{counter} trên máy S{counter}";
                menu.Items.Add(label, null, async (_, _) =>
                {
                    if (ReferenceEquals(environment, active) && active.IsRunning)
                        await Do(() => active.OpenClient(counter, operation?.Token ?? default));
                });
            }
            if (!local) foreach (int counter in new[] { 4, 2 })
            {
                int id = counter;
                var item = menu.Items.Add(id == 4 ? "Xuất gói C4 / D cho máy thứ tư" : "Xuất gói C2 / B (quầy hiện có)", null, (_, _) =>
                {
                    using var folder = new FolderBrowserDialog { Description = "Chọn thư mục nhận gói client ca hiện tại" };
                    if (folder.ShowDialog(this) == DialogResult.OK)
                    {
                        try { var package = DemoClientPackage.Export(active.Profile, id, folder.SelectedPath); MessageBox.Show(this, package + "\nGửi mật khẩu quầy riêng qua mục Tài khoản quầy.", "Gói client ca hiện tại"); }
                        catch (Exception error) { MessageBox.Show(this,error.Message,"Không xuất được gói"); }
                    }
                });
                if (id == 4 && !active.Profile.Accounts.ContainsKey("D"))
                    item.ToolTipText = "Phiên cũ chưa có D. Tạo phiên LAN mới từ bản cập nhật trên cả ba máy.";
            }
            menu.Show(client, new Point(0, client.Height));
        };
        report.Click += (_, _) => { if (scenario is not null) Process.Start(new ProcessStartInfo(Path.Combine(scenario.Folder, "report.html")) { UseShellExecute = true }); };
        resume.Click += async (_, _) => await Do(async () =>
        {
            if (manualCase && manualHosts?.CanResume == true)
            {
                await Handover(true);
                return;
            }
            if(manualCase && !manualReady && environment?.HasPendingRecovery==true)
            {
                if(MessageBox.Show(this,"Tiếp tục đúng yêu cầu bootstrap đang dở của phiên bán vé này?","Tiếp tục mở bán vé",MessageBoxButtons.YesNo)==DialogResult.Yes) await OpenManual();
                return;
            }
            if (scenario is null) return;
            if (!scenario.RecoveryNeedsAuthority || MessageBox.Show(this, $"Tiếp tục đúng yêu cầu đang dở và cấp quyền trên cụm {ModeName}?", "Tiếp tục phục hồi", MessageBoxButtons.YesNo) == DialogResult.Yes) await scenario.ResumeRecovery(true);
        });
        timer.Tick += async (_, _) => await Poll(); timer.Start(); Render();
    }
    private async Task OpenRecording()
    {
        if (local && !recordings.Visible)
        {
            int ticket = ++recordingRequest;
            string? selectedId = (cases.SelectedItem as DemoCase)?.TechnicalId;
            try
            {
                var saved = await Task.Run(() => CaseRecording.LatestLocal(LocalRoot));
                if (IsDisposed || ticket != recordingRequest || busy || stopping) return;
                var match = saved.FirstOrDefault(item => item.CaseId == selectedId) ??
                    saved.MaxBy(item => File.GetLastWriteTimeUtc(item.Path));
                if (match != null) { await OpenRecording(match.Path); return; }
            }
            catch (Exception ex) { Log("Chưa đọc được danh sách ca Local · " + ex.Message); }
        }
        using var picker = new OpenFileDialog { Title = "Chọn observations.jsonl của ca cũ", Filter = "Nhật ký kiểm thử|observations.jsonl" };
        if (recordings.Visible && recordings.SelectedFile is string previous) picker.InitialDirectory = Path.GetDirectoryName(previous);
        else if (scenario != null) picker.InitialDirectory = scenario.Folder;
        else if (local && Directory.Exists(LocalRoot)) picker.InitialDirectory = LocalRoot;
        else if (session != null) picker.InitialDirectory = Path.Combine(session.Root, "cases");
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        await OpenRecording(picker.FileName);
    }
    internal async Task OpenRecording(string file)
    {
        int ticket = ++recordingRequest;
        try
        {
            var (data, items) = await Task.Run(() =>
            {
                var frame = CaseReplay.Read(file);
                if (frame.Mode != ModeName) throw new InvalidDataException($"Đây là bản ghi {frame.Mode}. Hãy mở từ đúng tab.");
                return (frame, CaseRecording.Find(file, frame));
            });
            if (IsDisposed || Disposing || ticket != recordingRequest || busy || stopping) return;
            replay.StopPlayback();
            recordings.Bind(items, data);
            layout.Visible = false;
            recordings.Visible = true;
            recordings.BringToFront();
        }
        catch (Exception e) { if (!IsDisposed && ticket == recordingRequest) MessageBox.Show(this, e.Message, "Chưa xác minh được bản ghi kiểm thử"); }
    }
    public async Task ConnectFromLauncher(string controllerPath)
    {
        path.Text=Path.GetFullPath(controllerPath);mode.SelectedIndex=1;
        Log("Đã nạp phiên từ Run-S3. Đang chờ ba Agent; chưa tạo database hay cấp Primary.");
        await Do(async () =>
        {
            var until=DateTime.UtcNow.AddSeconds(45);
            while(true)
            {
                try { await Connect();return; }
                catch(IOException) when(DateTime.UtcNow<until && operation?.IsCancellationRequested!=true)
                { await Task.Delay(1500,operation?.Token ?? default); }
            }
        });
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
        MessageBox.Show(this, "Gửi riêng thư mục S1 cho Huy, S2 cho Khoa, S3 cho máy bạn.\nMỗi máy mở Run-S1/Run-S2/Run-S3 theo README trong gói.\nGiữ controller/operator.pfx trên máy điều phối.\nSau khi ba agent sẵn sàng, bấm Kết nối rồi Chuẩn bị ca mới.", "Bộ demo LAN đã tạo");
        Process.Start(new ProcessStartInfo(Directory.GetParent(profile.Root)!.FullName) { UseShellExecute = true });
    }
    private async Task Connect()
    {
        if (environment?.Profile.Mode=="LAN" && environment.IsRunning) throw new InvalidOperationException("Dừng ca demo đang có trước khi đổi kết nối.");
        scenario = null;manualCase=manualReady=false; benchmarkMode=benchmarkReady=false;benchmark=null;benchmarkPanel.Reset();benchmarkPanel.ClearNodes(); steps.Rows.Clear();
        showFlow(null);
        if (environment is not null) await environment.Stop(); environment = null; session = null; view = null; observations.Clear();
        foreach(var card in serverCards) card.ResetState();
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
            var manifest=DemoJson.Read<JsonElement>(Path.Combine(selected.Root,"source-manifest.json"));
            var probes=await Task.WhenAll(selected.Nodes.Select(async n =>
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(operation?.Token ?? default);timeout.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    var agent=await new DemoRpc(selected).Agent(n.Id,new {type="STATUS"},timeout.Token);DemoEnvironment.Check(agent);
                    DemoLan.RequireAgentMatch(selected,n.Id,agent);
                    if(agent.GetProperty("sourceSha256").GetString()!=manifest.GetProperty("sourceSha256").GetString())
                        throw new InvalidDataException($"S{n.Id} khác bản chạy. Dừng Agent và mở lại đúng Run-S{n.Id} cùng gói của phiên này.");
                    return (Id:n.Id,Error:(Exception?)null);
                }
                catch(Exception e) when(operation?.IsCancellationRequested!=true) { return (Id:n.Id,Error:(Exception?)e); }
            }));
            foreach(var probe in probes.Where(p=>p.Error is InvalidDataException or System.Security.Authentication.AuthenticationException))
                throw new InvalidDataException($"S{probe.Id}: {probe.Error!.Message}",probe.Error);
            var unavailable=probes.Where(p=>p.Error is not null).ToArray();
            if(unavailable.Length>0) throw new IOException("Chưa kết nối được "+string.Join(", ",unavailable.Select(p=>$"S{p.Id} ({selected.Nodes[p.Id-1].Host})"))+". Kiểm tra Run-S, IP, cổng Agent và mạng Wi-Fi rồi bấm Kết nối lại.");
            foreach(var n in selected.Nodes) Log($"READY · S{n.Id} {n.Host}:{n.AgentPort} · cùng phiên, bản chạy và bảng IP");
            session = selected; view = session;
            Log("Ba agent đã kết nối. Chuẩn bị ca mới sẽ tạo ba DB riêng trên từng máy.");
        }
        if (view is not null) foreach (var n in view.Nodes) ips[n.Id - 1].Text = n.Host;
        await Poll(); Render();
    }
    private async Task<DemoProfile> CreateCase(CancellationToken token)
    {
        observations.Clear();
        ClearHostSamples();
        view = null;
        environment = null;
        if (!local) return DemoLan.CreateCase(session ?? throw new InvalidOperationException("Kết nối phiên LAN trước."));
        status.Text = "LOCAL · Đang tạo ba DB và khởi động cụm…";
        DemoEnvironment.EnsurePortsFree();
        var profile = await Task.Run(() => DemoProfile.CreateAsync(repository, LocalRoot, token), token);
        token.ThrowIfCancellationRequested();
        return profile;
    }

    private Task Prepare() => PrepareCase(false);
    private async Task PrepareCase(bool forManual)
    {
        if (!CanPrepare) throw new InvalidOperationException("Kết nối bộ demo LAN trước.");
        var selected = cases.SelectedItem as DemoCase;
        if (!forManual && selected is null) return;
        if (scenario is not null && environment?.IsRunning == true && scenario.Verdict != "PASS" && MessageBox.Show(this, "Dừng ca dang dở, giữ bằng chứng và tạo dữ liệu mới cho ba Host?", $"Ca {ModeName} mới", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        if(manualCase && environment?.IsRunning==true && MessageBox.Show(this,"Dừng phiên bán vé hiện tại và chuẩn bị dữ liệu demo mới? Dữ liệu cũ được giữ lại.","Đổi phiên demo",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
        await StopCase();
        scenario = null;
        manualCase = manualReady = benchmarkMode = benchmarkReady = false;
        benchmark = null;
        benchmarkPanel.Reset();
        showFlow(null); log.Clear(); steps.Rows.Clear();
        foreach(var card in serverCards) card.ResetState(local);
        var p = await CreateCase(operation?.Token ?? default);
        view = p; environment = new(p);
        Log("Chuẩn bị profile " + p.ProfileId + " trên ba agent; giữ nguyên DB trước đó.");
        await environment.Start(operation?.Token ?? default);
        operation?.Token.ThrowIfCancellationRequested();
        if (forManual)
        {
            manualCase = true;
            steps.Rows.Clear();steps.Rows.Add("1","Mở bán vé","Xác nhận bootstrap trên ba server mới; chưa có giao dịch","CHỜ XÁC NHẬN");
            steps.Rows.Add("2","Thao tác ở các quầy","Giữ ghế / xác nhận mua / hủy giữ; giao dịch đi qua TCP/TLS thật","CHƯA MỞ");
            Log("Bấm Mở bán vé để xác nhận. Sau đó dùng Ngắt Host và Phục hồi trên từng thẻ server.");await Poll();Buttons();return;
        }
        scenario = new(environment, selected!.TechnicalId);
        var current = scenario;
        scenario.Changed += message => { if (!IsDisposed) BeginInvoke(() => { if (scenario == current) { Log(message); Render(); } }); };
        Log("READY · Host đã bật ở RECOVERING. Bước bootstrap cần xác nhận người vận hành."); await Poll(); Render();
    }
    private async Task Advance()
    {
        if(manualCase && !manualReady && environment?.IsRunning==true)
        {
            if(MessageBox.Show(this,"Mở bán vé trên ba server của phiên mới này? Thao tác xác nhận cấp quyền Primary qua quy trình bootstrap.","Mở bán vé thủ công",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes) return;
            await OpenManual();return;
        }
        if (scenario is null || scenario.NextStep >= scenario.Steps.Count) return;
        var step = scenario.Steps[scenario.NextStep]; bool approved = !step.RequiresAuthority;
        if (step.RequiresAuthority) approved = MessageBox.Show(this, step.Title + "\n" + step.Expected + $"\n\nXác nhận cấp quyền trên bộ demo {ModeName} này?", "Xác nhận người vận hành", MessageBoxButtons.YesNo) == DialogResult.Yes;
        if (approved) await scenario.Advance(true); Render();
    }
    private void ClearHostSamples()
    {
        Array.Clear(readyEpochs);
        Array.Clear(stoppedHosts);
        isolatedPrimary = false;
    }

    private bool AllReady => readyEpochs[0] > 0 && readyEpochs.All(epoch => epoch == readyEpochs[0]);

    private void UpdateManualControls()
    {
        bool running = manualCase && environment?.IsRunning == true && !stopping;
        bool enabled = running && !busy && manualReady;
        var hosts = manualHosts;
        layout.RowStyles[4].Height = running ? 180 : 150;
        for (int i = 0; i < serverCards.Length; i++)
        {
            int id = i + 1;
            bool canStop = hosts != null && (id == hosts.Primary
                ? AllReady && hosts.CanTransfer
                : hosts.CanStop(id) && readyEpochs[i] > 0 && readyEpochs[i] == readyEpochs[hosts.Primary - 1]);
            serverCards[i].SetActions(running, running, enabled && canStop, enabled && hosts?.CanRestore(id) == true);
        }
        hostTools.UpdateCase(stopping || benchmarkMode ? null : environment, !busy &&
            (scenario?.CanRunT10Handover == true || enabled && AllReady && hosts?.CanTransfer == true), hosts?.Primary ?? 3, manualCase);
        if (!running || !manualReady || hosts == null) return;
        int count = readyEpochs[hosts.Primary - 1] is long leaderEpoch ? readyEpochs.Count(value => value == leaderEpoch) : 0;
        bool lost = (isolatedPrimary || count == 1) && stoppedHosts.Count(stopped => stopped) == 2;
        string message = hosts.TransferBlocked && !busy ? "Chưa xác minh dừng Primary · Xem log" :
            hosts.CanResume && !busy ? "Cần tiếp tục phục hồi" :
            lost ? "1/3 · Mất quorum, chưa thể ghi mới" :
            isolatedPrimary ? $"Primary S{hosts.Primary} chưa có Backup đủ điều kiện · Tạm dừng ghi" :
            count >= 2 ? $"{count}/3 Host sẵn sàng · Primary S{hosts.Primary}" : "Đang xác minh trạng thái cụm";
        if (!busy && count == 2 && hosts.DeferredNode is int offline && stoppedHosts[offline - 1])
            message += $" · S{offline} đang dừng, bấm Phục hồi trên thẻ S{offline} để đồng bộ";
        status.Text = $"{ModeName} · BÁN VÉ THỦ CÔNG · {message} · {view?.ProfileId}";
        status.ForeColor = lost || isolatedPrimary || hosts.CanResume || hosts.TransferBlocked ? Color.Firebrick : Visuals.Muted;
    }

    private async Task ChangeHost(int id, bool restore)
    {
        if (!manualCase || !manualReady || stopping || environment?.IsRunning != true || manualHosts is not { } hosts) return;
        if (!restore && id == hosts.Primary) { await Handover(false); return; }
        if (restore ? !hosts.CanRestore(id) : !hosts.CanStop(id)) return;
        string action = restore ? $"Phục hồi S{id}" : $"Ngắt Host S{id}";
        bool loseQuorum = !restore && hosts.StoppedCount > 0;
        string detail = restore ? $"Mở lại S{id}, đồng bộ từ Primary S{hosts.Primary} và kiểm tra BackupReady." :
            loseQuorum ? "Đây là Backup cuối cùng. Chỉ còn 1/3 Host. Giao dịch mới sẽ không đủ quorum để xác nhận." :
            $"Dừng riêng Host S{id}. Agent, SQL và quầy vẫn chạy. Hai Host còn lại cần đồng bộ để xác nhận giao dịch.";
        if (MessageBox.Show(this, $"{ModeName} · {environment.Profile.ProfileId}\n{detail}\n\n{action}?",
            action, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await RecordHostAction(action, restore ? $"S{id} đồng bộ từ S{hosts.Primary} và trở lại Backup" :
            loseQuorum ? "Chỉ còn 1/3 Host, không đủ quorum ghi mới" : $"S{id} dừng, Agent xác minh đúng PID",
            () => restore ? hosts.RestoreBackup(id, true, operation!.Token) : hosts.StopBackup(id, true, loseQuorum, operation!.Token));
    }

    private async Task RecordHostAction(string action, string expected, Func<Task> execute)
    {
        int row = steps.Rows.Add(steps.Rows.Count + 1, action, expected, "ĐANG CHẠY");
        if (steps.Rows[row].Visible && steps.DisplayedRowCount(false) > 0) steps.FirstDisplayedScrollingRowIndex = row;
        Log("GO · " + action);
        try { await execute(); steps.Rows[row].Cells[3].Value = "HOÀN TẤT"; }
        catch { steps.Rows[row].Cells[3].Value = "BLOCKED"; throw; }
        finally { ClearHostSamples(); await Poll(); }
    }

    private async Task Handover(bool resumeTransfer)
    {
        if (environment?.IsRunning != true || stopping || benchmarkMode) return;
        if (manualCase && manualReady && manualHosts is { } hosts)
        {
            if (resumeTransfer ? !hosts.CanResume : !hosts.CanTransfer || !AllReady) return;
            var mode = resumeTransfer ? hosts.PendingRejoinMode :
                hostTools.ChooseRejoinMode(environment, hosts.Primary, hosts.Candidate);
            if (mode == null || resumeTransfer && !hostTools.Confirm(environment, mode, hosts.Primary)) return;
            string expected = mode == DemoRejoinMode.Manual
                ? $"S{hosts.Candidate} Primary, S1 Backup, S{hosts.Primary} chờ phục hồi thủ công"
                : $"S{hosts.Candidate} Primary, S1 và S{hosts.Primary} Backup";
            await RecordHostAction(resumeTransfer ? "Tiếp tục chuyển quyền" : $"Ngắt Primary S{hosts.Primary}",
                expected, () => hosts.Transfer(true, resumeTransfer, operation!.Token, mode.Value));
            return;
        }
        if (!resumeTransfer && scenario is { CanRunT10Handover: true } current && hostTools.Confirm(environment))
            await current.RunT10Handover(true);
        await Poll();
    }

    private async Task OpenManual()
    {
        if(environment is null) return;
        await environment.Recover("manual-bootstrap","Bootstrap",token:operation?.Token ?? default);
        await DemoEnvironment.Wait(async()=>
        {
            var states=await Task.WhenAll(new[]{1,2,3}.Select(i=>environment.Rpc.Status(i,operation?.Token ?? default)));
            return states.All(h=>h.GetProperty("sqlHealthy").GetBoolean() && h.GetProperty("acceptedLeaderId").GetInt32()==3 &&
                h.GetProperty("role").GetString()==(h.GetProperty("nodeId").GetInt32()==3?"PRIMARYREADY":"BACKUPREADY"));
        },"Ba server sẵn sàng bán vé",40,operation?.Token ?? default);
        DemoJson.Save(Path.Combine(environment.Profile.Root,"manual-sale.json"),new{mode=$"MANUAL_{ModeName}",utc=DateTimeOffset.UtcNow,environment.Profile.DatasetId,note="Manual transactions; not an automatic test PASS"});
        manualHosts = new(environment, Log);
        manualReady = true;
        steps.Rows[0].Cells[3].Value = "ĐÃ XÁC NHẬN";
        steps.Rows[1].Cells[3].Value = "ĐANG MỞ";
        Log("Đã mở bán vé. Chọn Mở quầy bán vé và Tài khoản quầy. Không có tiền thật được chuyển.");await Poll();Buttons();
    }
    private async Task PrepareBenchmark(bool testApproved = false)
    {
        if(!CanPrepare) throw new InvalidOperationException("Kết nối phiên LAN ở tab Cụm trước.");
        if(!testApproved && MessageBox.Show(this,$"Chuẩn bị ca đo {ModeName} trên ba Host, dừng ca hiện tại và xác nhận bootstrap Primary? Dữ liệu cũ giữ nguyên. Không mở quầy tay trong lúc đo.",
            "Chuẩn bị hiệu năng",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        await StopCase();scenario=null;manualCase=manualReady=false;benchmarkMode=true;benchmarkReady=false;benchmark=null;
        showFlow(null); log.Clear(); steps.Rows.Clear();
        benchmarkPanel.Reset();benchmarkPanel.ClearNodes();steps.Rows.Clear();foreach(var card in serverCards)card.ResetState(local);
        var p = await CreateCase(operation?.Token ?? default);
        view = p; environment = new(p);
        await environment.Start(operation?.Token??default);
        await environment.Recover("benchmark-bootstrap","Bootstrap",token:operation?.Token??default);
        await DemoEnvironment.Wait(async()=>
        {
            var states=await Task.WhenAll(p.Nodes.Select(n=>environment.Rpc.Status(n.Id,operation?.Token??default)));
            return states.All(s=>s.GetProperty("sqlHealthy").GetBoolean()&&s.GetProperty("acceptedLeaderId").GetInt32()==3&&
                s.GetProperty("role").GetString()==(s.GetProperty("nodeId").GetInt32()==3?"PRIMARYREADY":"BACKUPREADY"));
        },"Benchmark servers READY",40,operation?.Token??default);
        benchmarkReady=true;benchmarkPanel.Prepared();await Poll();Log("Bài đo sẵn sàng trên ca riêng; chưa gửi mẫu đo.");
    }
    private async Task RunBenchmark()
    {
        if(!benchmarkReady || environment is null) throw new InvalidOperationException("Chuẩn bị bài đo mới trước.");
        benchmarkReady=false;
        benchmark=new(environment.Profile,benchmarkPanel.Workload,benchmarkPanel.Clients,benchmarkPanel.Requests);
        var current=benchmark;
        await current.Run(new Progress<BenchmarkRun>(value=>
        {
            if(!IsDisposed && ReferenceEquals(benchmark,current)) benchmarkPanel.Render(value);
        }),operation?.Token??default);
        benchmarkPanel.Render(current);Log("Hiệu năng · "+current.Phase+" · "+(current.Error??current.Folder));
    }
    private async Task StopCase()
    {
        hostTools.CloseViewer();
        if (scenario is not null) await scenario.DisposeAsync();
        if (environment is not null)
        {
            try { await environment.Stop(); manualHosts = null; ClearHostSamples(); scenario?.MarkCleanup("STOPPED_VERIFIED"); }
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
            await running; benchmarkReady=false; bool ownedCase=environment?.Profile.Mode=="LAN"; await StopCase();
            if(manualCase && steps.Rows.Count>1) steps.Rows[1].Cells[3].Value="ĐÃ DỪNG";
            if(ownedCase && view is not null)
                foreach(var node in view.Nodes) {serverCards[node.Id-1].UpdateState(node,null,"Agent OK · Host dừng");benchmarkPanel.Node(node,null,"Agent OK · Host dừng");}
            else foreach(var card in serverCards) card.ResetState(local);
            if (local)
            {
                benchmarkPanel.ClearNodes();
                if (view != null) Log("Đã dừng Host, Agent và quầy của ca Local. Giữ nguyên DB và bằng chứng.");
            }
            else Log(!ownedCase ? "Đã ngắt theo dõi; server từ xa giữ nguyên." : "Đã xác minh dừng Host/worker của ca trên ba máy. Agent và DB được giữ lại.");
            if (scenario is not null) foreach (DataGridViewRow row in nodes.Rows) { row.Cells[2].Value = "ĐÃ DỪNG · đã xác minh"; row.Cells[5].Value = local ? "Agent đã dừng" : "Agent giữ chạy · số liệu trước khi dừng"; }
            if (scenario is null) { manualCase=manualReady=false;view = null; environment = null; session = null; }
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
        catch (Exception e) { Log("BLOCKED · " + e.Message); MessageBox.Show(this, e.Message, $"Thao tác {ModeName} chưa hoàn tất"); }
        finally { operation?.Dispose(); operation = null; busy = false; Render(); }
    }
    private async Task Poll()
    {
        if (polling || stopping || view is null || IsDisposed || (local || scenario != null) && environment?.IsRunning != true) return; polling = true; var current = view;
        try
        {
            var rpc = new DemoRpc(current);
            var hosts = manualHosts;
            await Task.WhenAll(current.Nodes.Select(async n =>
            {
                bool verified = false, alive = false;
                JsonElement? host = null; string agentText = current.Mode == "LAN_MONITOR" ? "Theo dõi" : "Chưa liên lạc", error = "";
                try { host = await rpc.Status(n.Id); } catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
                if (current.Mode is "LAN" or "LOCAL")
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        var a = await rpc.Agent(n.Id, new { type = "STATUS" }, deadline.Token);
                        DemoEnvironment.Check(a);
                        if (current.Mode == "LAN") DemoLan.RequireAgentMatch(current, n.Id, a);
                        alive = a.GetProperty("hostAlive").GetBoolean();
                        verified = a.GetProperty("nodeId").GetInt32() == n.Id && a.GetProperty("activeProfileId").GetString() == current.ProfileId;
                        agentText = hosts != null && !verified ? "Agent đang ở ca khác" : "Agent OK · " + (alive ? "Host sống" : "Host dừng");
                    }
                    catch (Exception) { agentText = "Agent mất liên lạc"; }
                }
                if (IsDisposed || stopping || !ReferenceEquals(view, current) || local && environment?.IsRunning != true) return;
                if (hosts != null && ReferenceEquals(manualHosts, hosts))
                {
                    if (n.Id == hosts.Primary)
                        isolatedPrimary = verified && alive && host is { } source &&
                            DemoManualHosts.IsIsolatedPrimary(source, current.DatasetId, hosts.Primary);
                    stoppedHosts[n.Id - 1] = verified && !alive && host == null;
                    readyEpochs[n.Id - 1] = verified && alive && host is { } state &&
                        DemoManualHosts.IsReady(state, current.DatasetId, n.Id, hosts.Primary) ? state.GetProperty("epoch").GetInt64() : null;
                }
                var row = nodes.Rows[n.Id - 1]; row.Cells[1].Value = $"{n.Host} · {n.ClientPort} / {n.PeerPort} / {n.AgentPort}";
                if (host is { } h)
                {
                    string Value(string key) => h.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "?";
                    row.Cells[2].Value = Value("role"); row.Cells[3].Value = $"{(h.GetProperty("sqlHealthy").GetBoolean() ? "OK" : "LỖI")} / {Value("epoch")} / S{Value("acceptedLeaderId")}";
                    row.Cells[4].Value = $"{Value("localAppliedIndex")} / {Value("stableIndex")} / {Value("followerLag")}";
                }
                else row.Cells[2].Value = "KHÔNG LIÊN LẠC · số liệu cũ";
                row.Cells[5].Value = agentText + " · " + DateTime.Now.ToString("HH:mm:ss");
                serverCards[n.Id-1].UpdateState(n,host,agentText);benchmarkPanel.Node(n,host,agentText);
                var observation = JsonSerializer.Serialize(new { node = n.Id, host, error, agent = agentText });
                if (!observations.TryGetValue(n.Id, out var old) || old != observation)
                {
                    observations[n.Id] = observation;
                    File.AppendAllText(Path.Combine(current.Root, local ? "local-observations.jsonl" : "lan-observations.jsonl"), JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, node = n.Id, host, error, agent = agentText }) + "\n");
                }
            }));
        }
        catch (Exception e) { Log($"Chưa lưu/đọc được trạng thái {ModeName} · " + e.GetType().Name); }
        finally { polling = false; if (!IsDisposed && manualCase) UpdateManualControls(); }
    }
    private void Render()
    {
        showFlow(scenario);
        status.ForeColor = Visuals.Muted;
        if (local && environment?.IsRunning != true)
            status.Text = view == null
                ? "LOCAL · Ba Host, ba DB riêng trên cùng SQL Express · Không cần kết nối LAN"
                : $"LOCAL · Đã dừng cụm · {view.ProfileId} · Giữ nguyên dữ liệu";
        else if(benchmarkMode && view is not null) status.Text="HIỆU NĂNG · "+(benchmark?.Phase??(benchmarkReady?"SẴN SÀNG":busy?"ĐANG CHUẨN BỊ":"CHƯA SẴN SÀNG"))+" · "+view.ProfileId;
        else if(manualCase && view is not null) status.Text=$"{ModeName} · BÁN VÉ THỦ CÔNG · T01–T05 · {(manualReady?"Đã mở bán":"Chưa cấp quyền phục vụ")} · {view.ProfileId}";
        else if (local && scenario is null) status.Text = "LOCAL · Cụm chưa sẵn sàng. Kiểm tra log rồi dừng cụm trước khi thử lại.";
        else if (scenario is null) status.Text = view is null ? "LAN · Chưa kết nối." : $"{(view.Mode=="LAN_MONITOR"?"CHỈ THEO DÕI":"ĐÃ KẾT NỐI AGENT")} · Phiên {view.ProfileId}";
        else
        {
            status.Text = $"{ModeName} · {scenario.DisplayId} · {scenario.Verdict} · " +
                (scenario.Error ?? (scenario.CanRunT10Handover ? "Chọn Ngắt S3 và tự phục hồi hoặc chạy từng bước" : "Profile " + view?.ProfileId));
            steps.Rows.Clear(); for (int i = 0; i < scenario.Steps.Count; i++) { var s = scenario.Steps[i]; steps.Rows.Add(i + 1, s.Title, s.Expected, i < scenario.NextStep ? "DONE" : i == scenario.NextStep ? scenario.Verdict : "WAIT"); }
        }
        Buttons();
    }
    private void Buttons()
    {
        UpdateManualControls();
        archive.Enabled = !busy && !stopping;
        benchmarkPanel.SetAvailable(!busy&&!stopping&&CanPrepare,
            !busy&&!stopping&&benchmarkReady&&environment?.IsRunning==true,busy&&benchmarkMode);
        connect.Enabled = mode.Enabled = load.Enabled = export.Enabled = !busy && !stopping && (environment?.Profile.Mode!="LAN" || environment.IsRunning!=true);
        foreach (var ip in ips) ip.Enabled = export.Enabled;
        prepare.Enabled = cases.Enabled = manual.Enabled = !busy && !stopping && CanPrepare;
        bool runningCase = !busy && !stopping && environment?.IsRunning == true;
        next.Enabled = runningCase && (scenario?.Verdict == "READY" || manualCase && !manualReady);
        next.Text=manualCase ? (manualReady ? "Đang mở bán vé" : "Mở bán vé") : "Chạy bước kế tiếp";
        if (scenario?.NextStep < scenario?.Steps.Count) next.Text = scenario!.Steps[scenario.NextStep].RequiresAuthority ? "Xác nhận cấp quyền" : "2. Chạy bước tiếp";
        stop.Enabled = !stopping && (busy || (local ? environment?.IsRunning == true : view != null));
        stop.Text = busy ? "Hủy và dừng" : local ? "Dừng cụm" : environment?.Profile.Mode == "LAN" ? "Dừng ca LAN" : "Ngắt theo dõi";
        accounts.Enabled = runningCase && view?.Accounts.Count > 0;
        client.Enabled = runningCase && !benchmarkMode && (manualCase ? manualReady : scenario is { NextStep: > 0 });
        report.Enabled = scenario is not null; resume.Enabled = !busy && !stopping && environment?.IsRunning == true && (scenario?.CanResumeRecovery == true || manualCase && (manualHosts?.CanResume == true || !manualReady && environment.HasPendingRecovery));
    }
    internal async Task RunLocalSmoke(string directory)
    {
        if (!local) throw new InvalidOperationException("Local smoke requires the Local tab.");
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
            // Exercise the same Do/Shutdown handlers as the buttons, while a real recovery is paused.
            cases.SelectedIndex = Array.IndexOf(DemoScenario.CaseIds, "T29"); await Prepare();
            while (scenario!.NextStep < scenario.Steps.Count - 1) await scenario.Advance(true);
            scenario.Steps.Insert(scenario.NextStep, new DemoStep("Explicit recovery cancellation regression",
                "Pause a real Rejoin outside the normal read-only final audit",
                () => environment!.Recover("ui-cancel-rejoin", "Rejoin", 3, 2, token: scenario.Cancellation)));
            await environment!.Rpc.Arm(2, scenario.RunId, "AfterRecoveryStage", mode: "Pause");
            var action = Do(() => scenario.Advance());
            await DemoEnvironment.Wait(async () =>
            {
                var hooks = await environment.Rpc.Admin(2, new { type = "ADMIN_DEMO_STATUS", runId = scenario.RunId });
                return hooks.GetProperty("rules").EnumerateArray().Any(r => r.GetProperty("rule").GetProperty("point").GetString() == "AfterRecoveryStage" && r.GetProperty("hits").GetInt64() > 0);
            }, "UI recovery paused", seconds: 60);
            Check(busy && stop.Enabled, "Stop remains enabled during an active recovery");
            Render(); await Poll(); Capture("06-stop-enabled-during-recovery");
            var watch = Stopwatch.StartNew(); await Shutdown(); await action;
            Check(watch.Elapsed < TimeSpan.FromSeconds(10), "Stop cancels the active recovery and cleans up within ten seconds");
            Check(!busy && !environment.IsRunning && scenario.Verdict == "BLOCKED", "Cancelled UI scenario is BLOCKED, not PASS");
            Check(File.Exists(Path.Combine(environment.Profile.Root, "recovery", "pending.json")), "Cancelled UI retains pending recovery request");
            Capture("07-cancelled-and-stopped");
            DemoJson.Save(Path.Combine(directory, "ui-smoke.json"), new { mode = "LOCAL", method = "Application-owned WinForms smoke; actual handlers, live polling and native DrawToBitmap; no external desktop clicks", checks, completedFolder, cancelledFolder = scenario.Folder });
        }
        finally { await Shutdown(); }
    }

    public async Task RunBenchmarkSmoke(string controllerPath, string directory)
    {
        Directory.CreateDirectory(directory); timer.Stop();
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        mode.SelectedIndex=1; path.Text=controllerPath; await Connect();
        if(Controls[0] is TabControl tabs) tabs.SelectedIndex=1;
        try
        {
            await Do(()=>PrepareBenchmark(testApproved:true));
            Check(benchmarkReady && !client.Enabled, "Prepared isolated SQL case; manual client disabled");
            await Do(RunBenchmark);
            await Task.Yield(); await Poll();
            Check(benchmark is { Phase:"COMPLETED", AuditVerified:true }, "Real UI handler completes SDK benchmark and SQL audit");
            Check(benchmark!.States.Sum(s=>s.Samples.Length)==300, "Default 3 counters x 100 actual reads");
            Check(!busy && !benchmarkReady, "Controls released; another measurement needs a fresh case");
            using(var bitmap=new Bitmap(Width,Height))
            { DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size)); bitmap.Save(Path.Combine(directory,"benchmark-completed.png")); }
            var reportFolder=benchmark.Folder;
            await Shutdown();
            var rpc=new DemoRpc(DemoProfile.Load(controllerPath));
            foreach(int id in Enumerable.Range(1,3))
            {
                var state=await rpc.Agent(id,new {type="STATUS"});
                Check(!state.GetProperty("hostAlive").GetBoolean()&&!state.GetProperty("workerAlive").GetBoolean(),"UI shutdown verified S"+id);
            }
            DemoJson.Save(Path.Combine(directory,"benchmark-ui-smoke.json"),new {checks,reportFolder});
        }
        finally { await Shutdown(); }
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
        scenario.Steps.Insert(scenario.NextStep, new DemoStep("Explicit recovery cancellation regression",
                "Pause a real Rejoin outside the normal read-only final audit",
                () => environment!.Recover("ui-cancel-rejoin", "Rejoin", 3, 2, token: scenario.Cancellation)));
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
    protected override void Dispose(bool disposing) { if (disposing) { timer.Stop(); timer.Dispose(); nodes.Dispose(); } base.Dispose(disposing); }
}
