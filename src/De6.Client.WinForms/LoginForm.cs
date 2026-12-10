using De6.Desktop;
namespace De6.Client.WinForms;

/// <summary>Counter login. The OwnerId comes from the resulting session, never from anything typed into the booking UI.</summary>
internal sealed class LoginForm : Form
{
    private readonly TextBox _user = new();
    private readonly TextBox _password = new();
    private readonly Label _error = new();
    private readonly Func<string, string, CancellationToken, Task<ClientSession>> _authenticate;
    private readonly CancellationTokenSource _stop = new();

    internal ClientSession? Session { get; private set; }

    public LoginForm(int clientId, string expectedOwner, bool demo, Func<string, string, CancellationToken, Task<ClientSession>> authenticate)
    {
        _authenticate = authenticate;
        Text = $"Đăng nhập quầy C{clientId}";
        ClientSize = new Size(580, demo ? 450 : 425);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.White;
        Font = Theme.Body;

        Panel header = new() { Dock = DockStyle.Top, Height = 98, BackColor = Theme.Navy };
        header.Controls.Add(new Label { Text = $"DE6  /  ĐĂNG NHẬP QUẦY C{clientId}", ForeColor = Theme.White, Font = Theme.Title, AutoSize = true, Location = new Point(20, 12) });
        header.Controls.Add(new Label { Text = "Kết nối quầy bán vé · Chuyến 01 · Giữ ghế 60 giây", ForeColor = Theme.White, AutoSize = true, Location = new Point(22, 48) });

        Label userLabel = new() { Text = "Tài khoản quầy", ForeColor = Theme.Muted, AutoSize = true, Location = new Point(28, 120) };
        _user.Location = new Point(28, 146); _user.Width = 514; _user.Text = expectedOwner; _user.Font = Theme.Body;
        Label passLabel = new() { Text = "Mật khẩu", ForeColor = Theme.Muted, AutoSize = true, Location = new Point(28, 188) };
        _password.Location = new Point(28, 214); _password.Width = 514; _password.UseSystemPasswordChar = true; _password.Font = Theme.Body;
        _error.ForeColor = Theme.Danger; _error.AutoSize = false; _error.Location = new Point(28, 252); _error.Size = new Size(514, 65);

        Button login = new ActionButton() { Text = "Kết nối & đăng nhập", Location = new Point(28, 330), Width = 514 };
        Theme.StyleButton(login, primary: true);
        login.Click += async (_, _) =>
        {
            login.Enabled = false;
            try { await TryLoginAsync(); }
            finally { if (!IsDisposed) login.Enabled = true; }
        };
        FormClosed += (_, _) => _stop.Cancel();
        AcceptButton = login;
        var show=new CheckBox {Text="Hiện mật khẩu",AutoSize=true,Location=new(400,185),ForeColor=Theme.Muted};
        show.CheckedChanged+=(_,_)=>_password.UseSystemPasswordChar=!show.Checked;Controls.Add(show);
        login.Height=42;

        Controls.AddRange([header, userLabel, _user, passLabel, _password, _error, login]);
        if (demo)
            Controls.Add(new Label { Text = "CHẾ ĐỘ DEMO (giả lập cụm): mật khẩu là \"demo\".", ForeColor = Theme.Warn, AutoSize = false, Location = new Point(28, 390), Size = new Size(552, 30) });
    }

    private async Task TryLoginAsync()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            Session = await _authenticate(_user.Text, _password.Text, timeout.Token);
            if (IsDisposed) return;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception exception)
        {
            if (IsDisposed) return;
            _error.Text = exception switch
            {
                OperationCanceledException => "Chưa nhận được phản hồi. Kiểm tra các server đã mở bán và mạng đang kết nối.",
                System.Security.Authentication.AuthenticationException => "Không xác minh được chứng chỉ server. Kiểm tra gói quầy và phiên LAN.",
                UnauthorizedAccessException => "Đăng nhập bị từ chối. Kiểm tra tài khoản đúng quầy và mật khẩu của phiên này.",
                System.Net.Sockets.SocketException or IOException => "Chưa kết nối được server. Kiểm tra IP, mạng và trạng thái mở bán.",
                _ => exception.Message
            };
            _password.Clear();
            _password.Focus();
        }
    }
}
