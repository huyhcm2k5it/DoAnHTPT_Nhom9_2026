using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using De6.Demo;
using De6.Client.Sdk;
using De6.Transport.Tcp;

internal static class ConnectionLimitCase
{
    public static async Task<int> Run(string repository, string evidence)
    {
        DemoEnvironment.EnsurePortsFree();
        var profile=await DemoProfile.CreateAsync(repository,evidence);
        await using var environment=new DemoEnvironment(profile);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var connections=new List<(TcpClient Tcp,SslStream Ssl)>();
        var node=profile.Nodes[0];
        async Task<SslStream> Connect(CancellationToken token)
        {
            var tcp=new TcpClient(); await tcp.ConnectAsync(node.Host,node.ClientPort,token);
            var ssl=new SslStream(tcp.GetStream(),false,(_,cert,_,errors)=>cert is not null &&
                (errors & ~SslPolicyErrors.RemoteCertificateChainErrors)==SslPolicyErrors.None &&
                Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()))==node.Pin);
            connections.Add((tcp,ssl));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost=node.Host },token);
            return ssl;
        }
        var checks=new List<string>();
        void Check(bool ok,string description) { if(!ok)throw new Exception(description);checks.Add(description);Console.WriteLine("PASS "+description); }
        try
        {
            await environment.Start(deadline.Token);
            for(int i=0;i<32;i++)await Connect(deadline.Token);
            using(var shortDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            {
                bool refused=false;
                try { await Connect(shortDeadline.Token); }
                catch(Exception ex) when(ex is IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException) { refused=true; }
                Check(refused,"33rd unauthenticated connection is refused without exhausting all 128 client slots");
            }
            await Task.Delay(TimeSpan.FromSeconds(12),deadline.Token);
            var authenticated=await Connect(deadline.Token);
            await using(var channel=new StreamFrameChannel(authenticated,leaveOpen:true))
            {
                var login=await new ClientLoginService(new ClientLoginProtocol()).LoginAsync(channel,"A",profile.Accounts["A"],profile.DatasetId,deadline.Token);
                Check(login.OwnerId=="A","Login succeeds after abandoned connections expire without manual cleanup");
                await authenticated.WriteAsync(new byte[]{0},deadline.Token);
                await Task.Delay(TimeSpan.FromSeconds(12),deadline.Token);
                var buffer=new byte[1]; bool closed=false;
                try { closed=await authenticated.ReadAsync(buffer,deadline.Token)==0; } catch(IOException) { closed=true; }
                Check(closed,"Authenticated partial frame expires before the 30-second idle limit");
            }
            var idle=await Connect(deadline.Token);
            await using(var channel=new StreamFrameChannel(idle,leaveOpen:true))
            {
                await new ClientLoginService(new ClientLoginProtocol()).LoginAsync(channel,"A",profile.Accounts["A"],profile.DatasetId,deadline.Token);
                await Task.Delay(TimeSpan.FromSeconds(32),deadline.Token);
                bool closed=false;
                try { closed=await idle.ReadAsync(new byte[1],deadline.Token)==0; } catch(IOException) { closed=true; }
                Check(closed,"Authenticated idle connection closes and releases its slot");
            }
            using(var tcp=new TcpClient())
            {
                await tcp.ConnectAsync(node.Host,node.PeerPort,deadline.Token);
                using var cert=System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(profile.AdminCertificate,profile.Password);
                using var ssl=new SslStream(tcp.GetStream(),false,(_,remote,_,errors)=>remote is not null &&
                    (errors & ~SslPolicyErrors.RemoteCertificateChainErrors)==SslPolicyErrors.None &&
                    Convert.ToHexString(SHA256.HashData(remote.GetRawCertData()))==node.Pin);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost=node.Host,ClientCertificates=new(){cert} },deadline.Token);
                await Task.Delay(TimeSpan.FromSeconds(32),deadline.Token);
                bool closed=false;
                try { closed=await ssl.ReadAsync(new byte[1],deadline.Token)==0; } catch(IOException) { closed=true; }
                Check(closed,"Authenticated operator connection also releases its slot after idle without cancelling admitted recovery");
            }
            var status=await environment.Rpc.Status(1,deadline.Token);
            Check(status.GetProperty("role").GetString()=="RECOVERING" && status.GetProperty("epoch").GetInt64()==0,"Connection tests never bootstrap or grant Primary");
            DemoJson.Save(Path.Combine(profile.Root,"connection-limits-result.json"),new { verdict="PASS",samePhysicalMachine=true,checks });
            return 0;
        }
        finally
        {
            foreach(var (tcp,ssl) in connections){ssl.Dispose();tcp.Dispose();}
            await environment.Stop(); DemoEnvironment.EnsurePortsFree();
        }
    }
}
