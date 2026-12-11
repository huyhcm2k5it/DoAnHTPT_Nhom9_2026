using De6.Client.Simulation;
using De6.Contracts;
using System.Text.Json;

namespace De6.Client.WinForms;

internal static class Program
{
    private const string Usage = "Usage: De6.Client.WinForms --config <path> [--check] [--demo]";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 2 || args[0] != "--config")
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        bool check = false, demo = false;
        foreach (string flag in args.Skip(2))
        {
            if (flag == "--check") check = true;
            else if (flag == "--demo") demo = true;
            else { Console.Error.WriteLine(Usage); return 2; }
        }
        ClientOptions options;
        try { options = ConfigurationFile.ReadClient(args[1]); }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            Console.Error.WriteLine($"Configuration error: {exception.Message}");
            return 2;
        }
        if (check)
        {
            Console.WriteLine($"C{options.ClientId} Owner={options.OwnerId}: configuration valid. Use --demo for the simulated cluster; without it the client connects to the real cluster.");
            return 0;
        }

        ApplicationConfiguration.Initialize();
        while (true)
        {
            var result = RunClient(options, demo);
            if (nextConfiguration is null) return result;
            options = nextConfiguration; nextConfiguration = null;
        }
    }

    private static ClientOptions? nextConfiguration;
    private static readonly Dictionary<Guid, string> runtimeRoots = [];

    private static int RunClient(ClientOptions options, bool demo)
    {
        string root = Environment.GetEnvironmentVariable("DE6_CLIENT_RUNTIME_ROOT") ?? RepositoryRoot.Find();
        runtimeRoots[options.DatasetId] = root;
        SimulatedFaults? faults = demo ? new() : null;
        ClientRouteManager? routes = null;
        using LoginForm login = new(options.ClientId, options.OwnerId, demo, async (user, password, token) =>
        {
            if (demo)
            {
                var session = DemoAuthenticator.Login(user, password, options.DatasetId);
                if (session.OwnerId != options.OwnerId) throw new UnauthorizedAccessException("Account does not match this counter.");
                routes = new ClientRouteManager(options, new SimulatedNodeConnectionFactory(
                    new SimulatedCluster(Path.Combine(root, "data", "demo"), options.DatasetId), session.OwnerId, faults!));
                return session;
            }
            string path = Environment.GetEnvironmentVariable("DE6_CLIENT_TLS_PINS")
                ?? throw new InvalidOperationException("Configure DE6_CLIENT_TLS_PINS first.");
            var pins = JsonSerializer.Deserialize<Dictionary<int, string>>(await File.ReadAllTextAsync(path, token))
                ?? throw new InvalidDataException("Missing certificate pins.");
            if (!options.Servers.All(node => pins.ContainsKey(node.NodeId)))
                throw new InvalidDataException("Certificate pins for all three servers are required.");
            ClientSession? authenticated = null;
            var factory = new TlsClientNodeConnectionFactory(node => pins[node.NodeId], async (connection, _, ct) =>
            {
                var session = await new ClientLoginService(new ClientLoginProtocol()).LoginAsync(
                    connection.Channel, user, password, options.DatasetId, ct).ConfigureAwait(false);
                if (session.OwnerId != options.OwnerId) throw new UnauthorizedAccessException("Account does not match this counter.");
                authenticated = session;
            }, new ClientNodeWireProtocol());
            var candidate = new ClientRouteManager(options, factory);
            try
            {
                await candidate.RefreshPrimaryAsync(token);
                routes = candidate;
                return authenticated ?? throw new UnauthorizedAccessException("Login did not establish a session.");
            }
            catch { await candidate.DisposeAsync(); throw; }
        });
        if (login.ShowDialog() != DialogResult.OK || login.Session is not { } session)
        {
            if (routes is not null) Task.Run(() => routes.DisposeAsync().AsTask()).GetAwaiter().GetResult();
            return 0;
        }
        // Simulation must never resolve or resend production pending commands.
        string clientDirectory = Path.Combine(root, demo ? "data/demo-clients/c" + options.ClientId : options.DataDirectory);
        BookingController? controller = null;
        FileClientPendingStore? store = null;
        try
        {
            store = Task.Run(() => new FileClientPendingStore(clientDirectory, options.DatasetId, session.OwnerId))
                .GetAwaiter().GetResult();
            var gateway = new SdkBookingGateway(options, session.OwnerId, store, routes!);
            controller = new BookingController(gateway, session.OwnerId, options.DatasetId, options.ClientId,
                Path.Combine(clientDirectory, "evidence"));
            using var form = new MainForm(controller, faults, demo);
            var switchCase = new ToolStripMenuItem("Đổi ca…");
            var menu = new MenuStrip(); menu.Items.Add(switchCase); form.Controls.Add(menu); menu.BringToFront();
            form.Text += $" · Dataset {options.DatasetId:N}";
            switchCase.Click += (_, _) =>
            {
                if (controller.Busy) { MessageBox.Show(form, "Đang xử lý lệnh. Chờ hoàn tất rồi đổi ca."); return; }
                using var select = new OpenFileDialog { Filter = "Client config (c1/c2/c3/c4.json)|*.json", Title = "Chọn cấu hình quầy của ca mới" };
                if (select.ShowDialog(form) != DialogResult.OK) return;
                try
                {
                    var candidate = ConfigurationFile.ReadClient(select.FileName);
                    if (candidate.ClientId != options.ClientId || candidate.OwnerId != options.OwnerId) throw new InvalidDataException("Chọn đúng quầy hiện tại.");
                    var pinsPath = Path.Combine(Path.GetDirectoryName(select.FileName)!, "client-pins.json");
                    if (!File.Exists(pinsPath)) throw new InvalidDataException("Thiếu client-pins.json bên cạnh cấu hình ca.");
                    var pins = JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(pinsPath));
                    if (pins is null || candidate.Servers.Any(n => !pins.TryGetValue(n.NodeId, out var pin) || pin.Length != 64 || !pin.All(Uri.IsHexDigit))) throw new InvalidDataException("Pins không hợp lệ.");
                    if (MessageBox.Show(form, $"Đổi sang dataset {candidate.DatasetId:N}? {controller.Pending.Count} yêu cầu cũ được giữ riêng để tra khi quay lại ca cũ.", "Đổi ca", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                    var configFolder = Path.GetDirectoryName(select.FileName)!;
                    var selectedRoot = runtimeRoots.TryGetValue(candidate.DatasetId, out var knownRoot) ? knownRoot :
                        File.Exists(Path.Combine(configFolder, "case.json")) ? Path.Combine(configFolder, "runtime") : configFolder;
                    Environment.SetEnvironmentVariable("DE6_CLIENT_RUNTIME_ROOT", selectedRoot);
                    Environment.SetEnvironmentVariable("DE6_CLIENT_TLS_PINS", pinsPath);
                    nextConfiguration = candidate; form.Close();
                }
                catch (Exception error) { MessageBox.Show(form, error.Message, "Không đổi được ca"); }
            };
            Application.Run(form);
            return 0;
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Client startup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 5;
        }
        finally
        {
            if (controller is not null) Task.Run(() => controller.DisposeAsync().AsTask()).GetAwaiter().GetResult();
            else
            {
                if (store is not null) Task.Run(() => store.DisposeAsync().AsTask()).GetAwaiter().GetResult();
                if (routes is not null) Task.Run(() => routes.DisposeAsync().AsTask()).GetAwaiter().GetResult();
            }
        }
    }
}
