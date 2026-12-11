using De6.Desktop;
namespace De6.Demo.Dashboard;

public sealed class AccountsDialog : Form
{
    public AccountsDialog(IReadOnlyDictionary<string, string> accounts)
    {
        Text = "Tài khoản quầy của phiên đang chọn";
        ClientSize = new(680, Math.Max(290, 160 + 44 * accounts.Count));
        MinimumSize = new(620, Height);
        StartPosition = FormStartPosition.CenterParent;
        Font = new("Segoe UI", 10);
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(18), ColumnCount = 3, RowCount = accounts.Count + 3 };
        layout.ColumnStyles.Add(new(SizeType.Absolute, 90));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.Absolute, 155));
        layout.RowStyles.Add(new(SizeType.Absolute, 44));
        layout.RowStyles.Add(new(SizeType.Absolute, 28));
        var hint = new Label { Text = "Bôi đen mật khẩu và nhấn Ctrl+C, hoặc bấm Sao chép.", AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(hint, 0, 0); layout.SetColumnSpan(hint, 3);
        layout.Controls.Add(new Label { Text = "Tài khoản", AutoSize = true }, 0, 1);
        layout.Controls.Add(new Label { Text = "Mật khẩu", AutoSize = true }, 1, 1);
        var status = new Label { AutoSize = true, ForeColor = Color.FromArgb(18, 126, 81), Anchor = AnchorStyles.Left };
        int row = 2;
        foreach (var account in accounts.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            layout.RowStyles.Add(new(SizeType.Absolute, 44));
            var username = new TextBox { Text = account.Key, ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            var password = new TextBox { Text = account.Value, ReadOnly = true, ShortcutsEnabled = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Font = new("Consolas", 11) };
            var copy = new ActionButton { Text = "Sao chép", Dock = DockStyle.Fill, Margin = new(8, 5, 0, 5) };
            Visuals.Style(copy);
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(password.Text, TextDataFormat.UnicodeText); status.ForeColor = Color.FromArgb(18, 126, 81); status.Text = "Đã sao chép mật khẩu tài khoản " + account.Key + "."; }
                catch (System.Runtime.InteropServices.ExternalException) { status.ForeColor = Color.Firebrick; status.Text = "Clipboard đang bận. Bôi đen mật khẩu rồi nhấn Ctrl+C."; }
            };
            layout.Controls.Add(username, 0, row); layout.Controls.Add(password, 1, row); layout.Controls.Add(copy, 2, row++);
        }
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.Controls.Add(status, 0, row); layout.SetColumnSpan(status, 2);
        var close = new ActionButton { Text = "Đóng", DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right, Width = 110 };
        Visuals.Style(close);
        layout.Controls.Add(close, 2, row); CancelButton = close;
        Controls.Add(layout);
    }
}
