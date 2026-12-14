using System.Diagnostics;
using System.Text.Json;
using De6.Desktop;
using De6.Demo;
namespace De6.Demo.Dashboard;

public sealed class BenchmarkPanel : UserControl
{
    public event Func<Task>? PrepareRequested, RunRequested;
    public event Action? StopRequested;
    private readonly ComboBox workload = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    private readonly ComboBox clients = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 75 };
    private readonly NumericUpDown count = new() { Minimum = 1, Maximum = 500, Value = 100, Width = 85 };
    private readonly Button prepare = new ActionButton { Text = "1. Chuẩn bị bài đo", AutoSize = true },
        run = new ActionButton { Text = "2. Bắt đầu đo", AutoSize = true },
        stop = new ActionButton { Text = "Dừng đo", AutoSize = true },
        export = new ActionButton { Text = "Xuất kết quả", AutoSize = true };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Visuals.Ink },
        numbers = new() { Dock = DockStyle.Fill, ForeColor = Visuals.Ink, Font = new("Segoe UI", 11, FontStyle.Bold) };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill };
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly ServerStatusCard[] cards = Enumerable.Range(1,3).Select(i => new ServerStatusCard(i)).ToArray();
    private readonly TimingPlot plot = new() { Dock = DockStyle.Fill };
    private BenchmarkRun? result;
    private bool enabledSettings;
    public string Workload => workload.SelectedIndex == 0 ? "ReadSeats" : "SeatRace";
    public int Clients => Workload == "SeatRace" ? 3 : clients.SelectedIndex == 0 ? 1 : 3;
    public int Requests => Workload == "SeatRace" ? 1 : (int)count.Value;
    private readonly bool local;
    public BenchmarkPanel(bool local)
    {
        this.local = local;
        Dock = DockStyle.Fill; Padding = new(12); BackColor = Visuals.Surface; AutoScroll=true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, Height=760, ColumnCount = 1, RowCount = 9 };
        foreach (int h in new[] { 45, 145, 55, 45, 35, 65 }) layout.RowStyles.Add(new(SizeType.Absolute,h));
        layout.RowStyles.Add(new(SizeType.Percent,55)); layout.RowStyles.Add(new(SizeType.Percent,45));
        layout.RowStyles.Add(new(SizeType.Absolute,60));
        layout.Controls.Add(new Label { Text = local ? "HIỆU NĂNG  /  LOCAL · BA HOST TRÊN MỘT MÁY" : "HIỆU NĂNG  /  ĐO QUA CLIENT SDK + TCP/TLS", Dock=DockStyle.Fill,
            Font=new("Segoe UI",16,FontStyle.Bold), ForeColor=Visuals.Ink });
        var nodeRow = new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=3 };
        foreach (var card in cards) { nodeRow.ColumnStyles.Add(new(SizeType.Percent,33.333f));nodeRow.Controls.Add(card); }
        layout.Controls.Add(nodeRow);
        workload.Items.AddRange(["Đọc danh sách ghế", "Ba quầy tranh một ghế"]);workload.SelectedIndex=0;
        clients.Items.AddRange(["1 quầy","3 quầy"]);clients.SelectedIndex=1;
        var settings = new FlowLayoutPanel { Dock=DockStyle.Fill,AutoScroll=true,WrapContents=false };
        settings.Controls.AddRange([workload,clients,new Label {Text="Yêu cầu/quầy",AutoSize=true,Padding=new(0,7,0,0)},count]);
        layout.Controls.Add(settings);
        var actions = new FlowLayoutPanel { Dock=DockStyle.Fill,AutoScroll=true,WrapContents=false };
        actions.Controls.AddRange([prepare,run,stop,export]);layout.Controls.Add(actions);
        foreach(var b in new[]{prepare,run,stop,export}) Visuals.Style(b,b==run,b==stop);
        var progressRow=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2};
        progressRow.ColumnStyles.Add(new(SizeType.Percent,70));progressRow.ColumnStyles.Add(new(SizeType.Percent,30));
        progressRow.Controls.Add(status);progressRow.Controls.Add(progress);layout.Controls.Add(progressRow);
        layout.Controls.Add(numbers);
        foreach(var name in new[]{"Quầy","Mẫu","Trung vị (ms)","p95 (ms)","Hợp lệ","UNKNOWN","Lỗi/timeout"}) grid.Columns.Add(name,name);
        Visuals.Grid(grid);layout.Controls.Add(grid);layout.Controls.Add(plot);
        layout.Controls.Add(new Label {Dock=DockStyle.Fill,ForeColor=Visuals.Muted,Text=
            "Một lượt đọc khởi động/quầy không tính vào mẫu. Latency tính cả định tuyến/kết nối lại nếu xảy ra; không gồm khởi tạo SQL và đối chiếu cuối.\nTranh ghế: 1 lượt × 3 quầy, không phải đo tải kéo dài. Không có ngưỡng hiệu năng PASS. Số liệu ít mẫu chỉ có tính mô tả."});
        Controls.Add(layout);
        workload.SelectedIndexChanged += (_,_)=> { clients.Enabled=enabledSettings && Workload=="ReadSeats";count.Enabled=clients.Enabled; };
        prepare.Click += async (_,_)=> {if(PrepareRequested is not null) await PrepareRequested();};
        run.Click += async (_,_)=> {if(RunRequested is not null) await RunRequested();};
        stop.Click += (_,_)=>StopRequested?.Invoke();
        export.Click += (_,_)=>
        {
            if(result is null)return;
            using var picker=new FolderBrowserDialog {Description="Chọn nơi nhận báo cáo JSON, CSV và HTML (không chứa khóa/mật khẩu)"};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            try
            {
                var target=Path.Combine(picker.SelectedPath,"DE6-Benchmark-"+result.RunId.ToString("N"));
                Directory.CreateDirectory(target);
                foreach(var name in new[]{"report.json","samples.csv","report.html"})File.Copy(Path.Combine(result.Folder,name),Path.Combine(target,name),true);
                Process.Start(new ProcessStartInfo(target){UseShellExecute=true});
            }
            catch(Exception e){MessageBox.Show(this,e.Message,"Chưa xuất được báo cáo");}
        };
        Reset(); ClearNodes(); SetAvailable(false,false,false);
    }
    public void Reset()
    {
        result=null;grid.Rows.Clear();progress.Value=0;status.Text = local ? "LOCAL · Đo trên ba Host cùng một máy, chung SQL Express. Bấm Chuẩn bị để tạo dữ liệu riêng." : "Chưa chuẩn bị · kết nối phiên LAN ở tab Cụm trước.";
        numbers.Text="Trung vị —    p95 —    Thông lượng —\nHợp lệ —    Từ chối nghiệp vụ —    UNKNOWN —    Lỗi —";
        plot.Samples=[];plot.Invalidate();export.Enabled=false;
    }
    public void Prepared() {Reset();status.Text="Sẵn sàng · ba server đã bootstrap trong ca riêng. Chọn bài rồi Bắt đầu."; }
    public void SetAvailable(bool canPrepare,bool canRun,bool measuring)
    {
        prepare.Enabled=canPrepare;run.Enabled=canRun;stop.Enabled=measuring;enabledSettings=!measuring;
        workload.Enabled=!measuring;clients.Enabled=count.Enabled=!measuring&&Workload=="ReadSeats";
        export.Enabled=!measuring&&result is not null;
    }
    public void Node(DemoNode node,JsonElement? host,string agent)=>cards[node.Id-1].UpdateState(node,host,agent);
    public void ClearNodes(){foreach(var c in cards)c.ResetState(local);}
    public void Render(BenchmarkRun run)
    {
        result=run;
        var samples=run.States.SelectMany(s=>s.Samples).ToArray();var m=BenchmarkMath.Summarize(samples);
        int total=run.States.Sum(s=>s.Planned);progress.Maximum=Math.Max(1,total);progress.Value=Math.Min(progress.Maximum,m.Count);
        string phase=run.Phase switch {"PREPARING"=>"ĐANG KẾT NỐI QUẦY","RUNNING"=>"ĐANG ĐO","VERIFYING"=>"ĐỐI CHIẾU SQL","COMPLETED"=>"HOÀN TẤT","CANCELLED"=>"ĐÃ DỪNG · CHƯA ĐẦY ĐỦ","FAIL"=>"SAI KẾT QUẢ",_=>"BỊ CHẶN"};
        status.Text=$"{phase} · {m.Count}/{total} · {run.Error}";
        string N(double? n)=>n is null?"—":n.Value.ToString("F1");
        numbers.Text=$"Trung vị {N(m.MedianMs)} ms    p95 {N(m.P95Ms)} ms    Thông lượng quan sát {(run.ObservationMs>0?(m.Count*1000/run.ObservationMs).ToString("F1"):"—")} yêu cầu/s\n"+
            $"Hợp lệ {m.Completed} (từ chối nghiệp vụ {m.BusinessRejected})    UNKNOWN {m.Unknown}    Lỗi/timeout {m.Errors}    SQL {(run.AuditVerified?"ĐÃ ĐỐI CHIẾU":"CHƯA XÁC MINH")}";
        grid.Rows.Clear();foreach(var s in run.States){var n=BenchmarkMath.Summarize(s.Samples);grid.Rows.Add("C"+s.NodeId,n.Count,N(n.MedianMs),N(n.P95Ms),n.Completed,n.Unknown,n.Errors);}
        plot.Samples=run.States;plot.Invalidate();
    }
    private sealed class TimingPlot:Control
    {
        public BenchmarkState[] Samples=[];
        public TimingPlot(){DoubleBuffered=true;BackColor=Color.White;}
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.DrawString("Thời gian phản hồi theo thời gian đo tại từng quầy (ms)",Font,Brushes.DimGray,8,4);
            var all=Samples.SelectMany(x=>x.Samples).ToArray();if(all.Length==0)return;
            float w=Math.Max(1,Width-50),h=Math.Max(1,Height-48);
            double maxX=Math.Max(1,all.Max(s=>s.OffsetMs)),maxY=Math.Max(1,all.Max(s=>s.ElapsedMs));
            e.Graphics.DrawString(maxY.ToString("F0"),Font,Brushes.Gray,2,24);
            Color[] colors=[Color.Teal,Color.RoyalBlue,Color.DarkOrange];
            foreach(var state in Samples)
            {
                using var pen=new Pen(colors[state.NodeId-1],2);using var brush=new SolidBrush(pen.Color);
                var points=state.Samples.Select(s=>new PointF(40+(float)(s.OffsetMs/maxX)*w,28+h-(float)(s.ElapsedMs/maxY)*h)).ToArray();
                if(points.Length>1)e.Graphics.DrawLines(pen,points);
                foreach(var point in points)e.Graphics.FillEllipse(brush,point.X-2,point.Y-2,4,4);
                e.Graphics.DrawString("C"+state.NodeId,Font,brush,Width-150+state.NodeId*35,5);
            }
        }
    }
}
