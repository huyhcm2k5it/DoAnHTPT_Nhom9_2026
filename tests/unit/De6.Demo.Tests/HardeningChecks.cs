using System.Text.Json;
using System.Security.Cryptography;
using De6.Demo;
using De6.Client.Sdk;
using De6.Contracts;

internal static class HardeningChecks
{
    public static async Task<int> Run()
    {
        int count = 0;
        void Check(bool ok, string message) { if (!ok) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
        var root = Path.Combine(Path.GetTempPath(), "de6-hardening-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var folder in new[] { "src", "tools", "scripts", "tests", "database", "src/Example/bin/Release/net10.0" }) Directory.CreateDirectory(Path.Combine(root, folder));
            foreach (var file in new[] { "Directory.Build.props", "global.json", "DoAnHTPT_Nhom9_2026.sln", "src/Example.cs", "database/schema.sql", "src/Example/bin/Release/net10.0/Example.dll" }) File.WriteAllText(Path.Combine(root, file), "fixture\n");
            string Capture()
            {
                var path = Path.Combine(root, "manifest.json"); DemoSourceVersion.Capture(root, path);
                return DemoJson.Read<JsonElement>(path).GetProperty("sourceSha256").GetString()!;
            }
            var before = Capture(); File.AppendAllText(Path.Combine(root, "database/schema.sql"), "SELECT 2;\n");
            var sqlChanged = Capture(); Check(before != sqlChanged, "SQL resource change invalidates manifest");
            File.AppendAllText(Path.Combine(root, "src/Example/bin/Release/net10.0/Example.dll"), "other-build");
            Check(sqlChanged != Capture(), "Running bundle DLL change invalidates manifest");
            var profile = new DemoProfile(Guid.NewGuid(), "0123456789ab", root, root, @"lpc:.\SQLEXPRESS", "sentinel-pfx-secret", "operator.pfx", new string('A',64), new() { ["A"]="sentinel-account-secret" }, []);
            DemoJson.Save(profile.Path, profile);
            var publicBytes = File.ReadAllText(profile.Path);
            Check(!publicBytes.Contains("sentinel"), "Public profile contains neither password nor account plaintext");
            Check(DemoJson.Read<DemoProfile>(profile.Path).Accounts["A"] == profile.Accounts["A"], "DPAPI store restores existing identity and credentials");
            var transfer = Path.Combine(root,"transfer.json");
            DemoSecrets.Export(profile.Path, transfer, "transfer-test-password");
            Check(!File.ReadAllText(transfer).Contains("sentinel"), "Portable package contains encrypted credentials only");
            bool rejected=false;
            try { DemoSecrets.Import(profile.Path, transfer, "wrong-password"); } catch(CryptographicException) { rejected=true; }
            Check(rejected && DemoJson.Read<DemoProfile>(profile.Path).Password==profile.Password, "Wrong import password preserves working local secrets");
            DemoSecrets.Import(profile.Path, transfer, "transfer-test-password");
            Check(DemoJson.Read<DemoProfile>(profile.Path).DatasetId==profile.DatasetId, "Import preserves DatasetId");
            var oldDataset=Guid.NewGuid(); var newDataset=Guid.NewGuid(); var requestId=Guid.NewGuid();
            var command=new CommandData(BookingAction.Hold,1,1,null);
            var identity=new CommandIdentity(oldDataset,requestId,"B",BookingCanonical.CommandHash(oldDataset,"B",command),command);
            var storeRoot=Path.Combine(root,"client-runtime");
            await using(var storeA=new FileClientPendingStore(storeRoot,oldDataset,"B"))
                await storeA.SaveBeforeSendAsync(identity,ReadModelCodec.WriteCanonicalCommand(command),default);
            await using(var storeB=new FileClientPendingStore(storeRoot,newDataset,"B"))
                Check((await storeB.ReadUnresolvedAsync(default)).Count==0,"New case cannot read or resend old dataset pending");
            await using(var restoredA=new FileClientPendingStore(storeRoot,oldDataset,"B"))
                Check((await restoredA.ReadUnresolvedAsync(default)).Single().RequestId==requestId,"Returning to old case preserves the original durable RequestId");
            var options = new ClientOptions(2,"B",Guid.NewGuid(), Enumerable.Range(1,3).Select(i=>new NodeEndpoint(i,"127.0.0.1",9000+i,9100+i)).ToArray(),"data/clients/c2");
            await using var routes = new ClientRouteManager(options,new RejectLogin());
            try { await routes.RefreshPrimaryAsync(); throw new Exception("Expected rejected login"); }
            catch(ClientRouteException error)
            {
                Check(error.Message.Contains("AUTH_REJECTED") && error.Message.Contains("S1") && error.Message.Contains("S3"), "Rejected login retains per-endpoint diagnostic codes");
                Check(!error.Message.Contains("sentinel"), "Endpoint diagnostic does not expose raw exception secrets");
            }
        }
        finally { Directory.Delete(root,true); }
        return count;
    }
    private sealed class RejectLogin : IClientNodeConnectionFactory
    {
        public Task<IClientNodeConnection> ConnectAsync(NodeEndpoint endpoint, CancellationToken token) => throw new UnauthorizedAccessException("sentinel-secret-must-not-be-logged");
    }
}
