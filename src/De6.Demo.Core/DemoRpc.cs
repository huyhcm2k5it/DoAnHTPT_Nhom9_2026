using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using De6.Contracts;
using De6.Transport.Tcp;

namespace De6.Demo;

public sealed class DemoRpc(DemoProfile profile, CancellationToken operationToken = default)
{
    public async Task<JsonElement> Agent(int id, object payload, CancellationToken token = default) =>
        await Exchange(id, profile.Nodes.Single(n => n.Id == id).AgentPort, AgentPayload(payload), true, null, token, 30, management: true);
    private object AgentPayload(object payload)
    {
        if (profile.Mode != "LAN") return payload;
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(payload))!;
        values["caseProfileId"] = JsonSerializer.SerializeToElement(profile.ProfileId);
        values["caseDatasetId"] = JsonSerializer.SerializeToElement(profile.DatasetId);
        return values;
    }
    public async Task<JsonElement> Admin(int id, object payload, CancellationToken token = default, int timeout = 15) =>
        await Exchange(id, profile.Nodes.Single(n => n.Id == id).PeerPort, payload, true, null, token, timeout);
    public async Task<JsonElement> Client(int id, object payload, Guid? request = null, CancellationToken token = default, int timeout = 15, string owner = "C", Action<Guid>? onSent = null) =>
        await Exchange(id, profile.Nodes.Single(n => n.Id == id).ClientPort, payload, false, request, token, timeout, owner, onSent);
    public async Task<JsonElement> Status(int id, CancellationToken token = default) => await Client(id, new { type = "GET_CLUSTER_STATUS" }, null, token, 2);
    private async Task<JsonElement> Exchange(int id, int port, object payload, bool admin, Guid? request, CancellationToken token, int timeout = 15, string owner = "C", Action<Guid>? onSent = null, bool management = false)
    {
        var dataset = management ? profile.AgentDatasetId ?? profile.DatasetId : profile.DatasetId;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, operationToken); deadline.CancelAfter(TimeSpan.FromSeconds(timeout));
        var n = profile.Nodes.Single(n => n.Id == id);
        using var cert = admin ? X509CertificateLoader.LoadPkcs12FromFile(profile.AdminCertificate, profile.Password,
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet) : null;
        var tlsName = profile.Mode is "LAN" or "LAN_NODE" ? $"de6-lan-s{id}" : null;
        await using var tls = await TlsClientConnector.ConnectAsync(n.Host, port, n.Pin, deadline.Token, cert, tlsName);
        async Task<JsonElement> Send(object body, Guid? requestId, bool notify = false)
        {
            var envelope = new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), admin ? 0 : owner[0] - 'A' + 1, DemoJson.Element(body), requestId);
            await tls.Channel.WriteFrameAsync(WireCodec.SerializeEnvelope(envelope), deadline.Token);
            if (notify) onSent?.Invoke(envelope.CorrelationId);
            var reply = WireCodec.DeserializeEnvelope(await tls.Channel.ReadFrameAsync(deadline.Token));
            if (reply.DatasetId != dataset || reply.SenderId != id || reply.CorrelationId != envelope.CorrelationId || reply.RequestId != requestId)
                throw new InvalidDataException("Reply identity does not match request.");
            return reply.Payload.Clone();
        }
        if (!admin)
        {
            // Status needs no account; business calls use this isolated profile's C account.
            var type = DemoJson.Element(payload).GetProperty("type").GetString();
            if (type != "GET_CLUSTER_STATUS")
            {
                var login = await Send(new { type = "LOGIN", username = owner, password = profile.Accounts[owner] }, null);
                Require(login.GetProperty("status").GetString() == "OK", "Demo account login rejected.");
            }
        }
        return await Send(payload, request, true);
    }
    public async Task Arm(int node, Guid run, string point, Guid? request = null, int? peer = null, string mode = "Drop")
    {
        var reply = await Admin(node, new { type = "ADMIN_DEMO_ARM", runId = run, rule = new DemoFaults.Rule(run, point, request, peer, mode) });
        Require(reply.GetProperty("status").GetString() == "OK", reply.GetRawText());
    }
    public async Task Release(int node, Guid run, CancellationToken token = default, int timeout = 15)
    {
        var r = await Admin(node, new { type = "ADMIN_DEMO_RELEASE", runId = run }, token, timeout); Require(r.GetProperty("status").GetString() == "OK", "Cannot release hooks.");
    }
    public static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
