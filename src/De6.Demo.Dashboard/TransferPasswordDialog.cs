namespace De6.Demo.Dashboard;
internal sealed class TransferPasswordDialog : Form
{
    private readonly TextBox password = new() { UseSystemPasswordChar = true, Width = 440 };
    private readonly TextBox repeat = new() { UseSystemPasswordChar = true, Width = 440 };
    public string Password => password.Text;
    public TransferPasswordDialog()
    {
        Text = "Mật khẩu bàn giao bộ LAN"; ClientSize = new(490, 240); StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new(16), WrapContents = false };
        layout.Controls.Add(new Label { Text = "Nhập ít nhất 12 ký tự. Gửi mật khẩu riêng cho các máy nhận.", AutoSize = true });
        layout.Controls.Add(password);
        layout.Controls.Add(new Label { Text = "Nhập lại mật khẩu", AutoSize = true }); layout.Controls.Add(repeat);
        var ok = new Button { Text = "Tạo gói mã hóa", AutoSize = true };
        ok.Click += (_, _) => { if (Password.Length < 12 || Password != repeat.Text) { MessageBox.Show(this,"Mật khẩu cần khớp và dài ít nhất 12 ký tự."); return; } DialogResult = DialogResult.OK; Close(); };
        layout.Controls.Add(ok); Controls.Add(layout); AcceptButton = ok;
    }
}
