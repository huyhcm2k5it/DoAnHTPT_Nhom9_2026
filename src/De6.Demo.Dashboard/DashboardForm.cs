using De6.Desktop;

namespace De6.Demo.Dashboard;

public sealed class DashboardForm : Form
{
    private readonly ClusterDashboardControl local, lan;
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private bool closing, closePending;

    public DashboardForm(string repo, string? lanProfile = null, bool openLan = false, string? recording = null)
    {
        Text = "DE6 · Theo dõi cụm & kiểm thử";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new(1100, 680);
        var area = Screen.FromControl(this).WorkingArea;
        Size = new(Math.Min(1320, area.Width), Math.Min(760, area.Height));
        BackColor = Visuals.Surface;
        ForeColor = Visuals.Ink;
        Font = new("Segoe UI", 10);

        local = new ClusterDashboardControl(repo, local: true);
        lan = new ClusterDashboardControl(repo, local: false);
        var localPage = new TabPage("Local · một máy");
        var lanPage = new TabPage("LAN · ba máy");
        localPage.Controls.Add(local);
        lanPage.Controls.Add(lan);
        tabs.TabPages.AddRange([localPage, lanPage]);
        Controls.Add(tabs);
        if (openLan || lanProfile != null || recording != null) tabs.SelectedTab = lanPage;
        if (recording != null) Shown += async (_, _) => await lan.OpenRecording(recording);
        else if (lanProfile != null) Shown += async (_, _) => await lan.ConnectFromLauncher(lanProfile);
        FormClosing += OnClosingAsync;
    }

    public Task RunLanBenchmarkSmoke(string controllerPath, string directory)
    {
        tabs.SelectedIndex = 1;
        return lan.RunBenchmarkSmoke(controllerPath, directory);
    }

    public Task RunLanSmoke(string controllerPath, string directory)
    {
        tabs.SelectedIndex = 1;
        return lan.RunSmoke(controllerPath, directory);
    }

    public Task RunSmoke(string directory)
    {
        tabs.SelectedIndex = 0;
        return local.RunLocalSmoke(directory);
    }

    private async void OnClosingAsync(object? sender, FormClosingEventArgs e)
    {
        if (closing) return;
        e.Cancel = true;
        if (closePending) return;
        closePending = true;
        Enabled = false;
        try
        {
            await Task.WhenAll(local.Shutdown(), lan.Shutdown());
            closing = true;
            Close();
        }
        catch (Exception ex)
        {
            closePending = false;
            Enabled = true;
            MessageBox.Show(this, ex.Message, "Chưa dừng sạch, kiểm tra tiến trình còn lại");
        }
    }
}
