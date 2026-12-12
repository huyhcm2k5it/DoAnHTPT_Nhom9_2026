using System.Text.Json;
using De6.Desktop;
using De6.Demo;

namespace De6.Demo.Dashboard;

internal sealed class ServerStatusCard : SurfacePanel
{
    private readonly Label name=new(), badge=new(), address=new(), role=new(), details=new(), agent=new();
    private string lastDetails="Chưa có số liệu từ server";
    public ServerStatusCard(int id)
    {
        Dock=DockStyle.Fill; Margin=new Padding(0,0,10,0); Padding=new Padding(14,10,14,10);
        var layout=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,RowCount=5,BackColor=Color.White };
        layout.ColumnStyles.Add(new(SizeType.Percent,100)); layout.ColumnStyles.Add(new(SizeType.AutoSize));
        foreach(int h in new[]{26,23,27,24,23}) layout.RowStyles.Add(new(SizeType.Absolute,h));
        name.Text=$"SERVER  S{id}";name.Font=new Font("Segoe UI",12,FontStyle.Bold);name.ForeColor=Visuals.Ink;name.AutoSize=true;
        badge.Text="CHƯA KẾT NỐI";badge.Font=new Font("Segoe UI",8.5f,FontStyle.Bold);badge.AutoSize=true;badge.Padding=new Padding(6,3,6,3);badge.BackColor=Visuals.Surface;badge.ForeColor=Visuals.Muted;
        layout.Controls.Add(name,0,0);layout.Controls.Add(badge,1,0);
        int row=1;foreach(var label in new[]{address,role,details,agent}) { label.Dock=DockStyle.Fill;label.AutoEllipsis=true;label.ForeColor=Visuals.Muted;label.Font=new Font("Segoe UI",9);layout.Controls.Add(label,0,row++);layout.SetColumnSpan(label,2); }
        role.Font=new Font("Segoe UI",11,FontStyle.Bold);role.ForeColor=Visuals.Ink;
        address.Text="IP chưa được chọn";role.Text="Đang chờ kết nối";details.Text=lastDetails;agent.Text="Agent: chưa kiểm tra";
        Controls.Add(layout);
    }
    public void ResetState()
    {
        lastDetails="Chưa có số liệu từ server";
        badge.Text="CHƯA KẾT NỐI";badge.BackColor=Visuals.Surface;badge.ForeColor=Visuals.Muted;
        address.Text="Chờ kết nối phiên LAN";role.Text="Chưa xác nhận trạng thái";
        details.Text=lastDetails;agent.Text="Agent: chưa kiểm tra";
    }
    internal void ShowRecording(SqlCopy? sample, string phase)
    {
        badge.Text = "BẢN GHI SQL";
        badge.BackColor = Color.AliceBlue;
        badge.ForeColor = Color.FromArgb(32, 83, 141);
        address.Text = sample?.Database ?? "Chưa có ảnh SQL tại mốc này";
        role.Text = sample == null ? "Chưa xác định" : $"Leader S{sample.Leader}  ·  Epoch {sample.Epoch}  ·  K = {sample.Index}";
        details.Text = sample == null ? "—" : $"Ghế 01 · {sample.Seat}  ·  {sample.Holds} lượt giữ  ·  {sample.Tickets} vé";
        agent.Text = sample == null ? "Chưa có số liệu" : $"{phase}  ·  {sample.Time.ToLocalTime():HH:mm:ss}  ·  {(sample.History ? "Khớp lịch sử" : "Lệch lịch sử")}";
    }
    public void UpdateState(DemoNode node, JsonElement? host, string agentText)
    {
        address.Text=$"{node.Host}  ·  Quầy {node.ClientPort}  ·  Peer {node.PeerPort}";
        agent.Text=agentText+"  ·  "+DateTime.Now.ToString("HH:mm:ss");
        if(host is not { } h)
        {
            bool stopped=agentText.Contains("Host dừng",StringComparison.Ordinal);
            badge.Text=stopped ? "OFFLINE · ĐÃ DỪNG" : "KHÔNG LIÊN LẠC";
            badge.BackColor=Color.FromArgb(255,242,227);badge.ForeColor=Color.FromArgb(149,83,12);
            role.Text=stopped ? "Chưa phục vụ bán vé" : "Chưa xác nhận trạng thái";
            details.Text="Số liệu cũ · "+lastDetails;return;
        }
        string V(string key)=>h.TryGetProperty(key,out var value) && value.ValueKind!=JsonValueKind.Null ? value.ToString() : "—";
        bool sql=h.TryGetProperty("sqlHealthy",out var healthy)&&healthy.ValueKind==JsonValueKind.True;
        badge.Text=sql ? "ONLINE" : "ONLINE · LỖI SQL";
        badge.BackColor=sql ? Color.FromArgb(220,244,236) : Color.FromArgb(255,232,232);
        badge.ForeColor=sql ? Color.FromArgb(17,112,83) : Color.FromArgb(170,49,63);
        string current=V("role");role.Text=current.ToUpperInvariant() switch { "PRIMARY" or "PRIMARYREADY"=>"Primary · xử lý giao dịch", "BACKUP" or "BACKUPREADY"=>"Backup · nhận bản sao", "RECOVERING"=>"Recovering · đang phục hồi", _=>current };
        lastDetails=$"SQL {(sql?"OK":"lỗi")}  ·  Epoch {V("epoch")}  ·  Log {V("localAppliedIndex")} / Stable {V("stableIndex")}  ·  Lag {V("followerLag")}";
        details.Text=lastDetails;
    }
}
