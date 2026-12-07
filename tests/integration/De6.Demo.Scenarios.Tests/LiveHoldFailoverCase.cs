using System.Text.Json;
using De6.Demo;

internal static class LiveHoldFailoverCase
{
    internal static async Task<int> RunRepository(string repository, string evidence)
    {
        Directory.CreateDirectory(evidence);
        try
        {
            DemoEnvironment.EnsurePortsFree();
            var profile = await DemoProfile.CreateAsync(repository, evidence);
            var checks = await Run(profile, evidence);
            DemoJson.Save(Path.Combine(evidence, "live-hold-failover.json"), new
            { verdict = "PASS", samePhysicalMachine = true, sameSqlInstance = true, checks });
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL live HOLD failover: " + error);
            DemoJson.Save(Path.Combine(evidence, "live-hold-failover.json"), new
            { verdict = "FAIL", samePhysicalMachine = true, sameSqlInstance = true, error = error.ToString() });
            return 1;
        }
    }

    internal static async Task<IReadOnlyList<string>> Run(DemoProfile profile, string evidence)
    {
        var checks = new List<string>();
        await using var environment=new DemoEnvironment(profile);
        await environment.Start();await environment.Recover("ttl-bootstrap","Bootstrap");
        var holdIds=new[]{Guid.NewGuid(),Guid.NewGuid()};
        for(int seat=1;seat<=2;seat++)
        {
            var reply=await environment.Rpc.Client(3,new{type="HOLD",tripId=1,seatNo=seat,reservationId=(Guid?)null},holdIds[seat-1]);
            Check(reply.GetProperty("status").GetString()=="FINAL"&&reply.GetProperty("result").GetProperty("code").GetString()=="OK_HELD","Live HOLD is FINAL before crash, seat "+seat);
        }
        var before=await environment.Rpc.Agent(3,new{type="SQL"});DemoJson.Save(Path.Combine(evidence,"ttl-before.json"),before);
        var original=before.GetProperty("reservations").EnumerateArray().OrderBy(r=>r.GetProperty("SeatNo").GetInt32()).Select(r=>r.Clone()).ToArray();
        var fence=await environment.Rpc.Agent(3,new{type="CRASH_HOST"});DemoEnvironment.Check(fence);
        Check(fence.GetProperty("fenced").GetBoolean(),"Old primary S3 process is actually stopped before promotion");
        string fencePath=Path.Combine(evidence,"ttl-fence.json");DemoJson.Save(fencePath,fence);
        await DemoEnvironment.Wait(async()=>{var s=await environment.Rpc.Status(2);return s.TryGetProperty("electionCandidateId",out var c)&&c.ValueKind==JsonValueKind.Number&&c.GetInt32()==2;},"Bully candidate S2",30);
        await environment.Recover("ttl-promote-s2","Promotion",candidate:2,fence:fencePath);
        var promoted=await environment.Rpc.Agent(2,new{type="SQL"});
        foreach(var old in original)
        {
            var current=promoted.GetProperty("reservations").EnumerateArray().Single(r=>r.GetProperty("ReservationId").GetGuid()==old.GetProperty("ReservationId").GetGuid());
            Check(current.GetProperty("ExpiresAtUtc").GetDateTime()==old.GetProperty("ExpiresAtUtc").GetDateTime()&&current.GetProperty("ExpiryRequestId").GetGuid()==old.GetProperty("ExpiryRequestId").GetGuid(),"Promotion keeps original deadline and expiry identity for seat "+old.GetProperty("SeatNo").GetInt32());
        }
        var deadline=DateTime.SpecifyKind(original[0].GetProperty("ExpiresAtUtc").GetDateTime(),DateTimeKind.Utc);
        Check(DateTime.UtcNow<deadline,"Promotion completed while original HOLD is still valid");
        Guid confirmId=Guid.NewGuid(),reservation=original[0].GetProperty("ReservationId").GetGuid();
        object confirm=new{type="CONFIRM",tripId=1,seatNo=1,reservationId=reservation};
        var sold=await environment.Rpc.Client(2,confirm,confirmId);var retry=await environment.Rpc.Client(2,confirm,confirmId);
        Check(sold.GetProperty("status").GetString()=="FINAL"&&sold.GetProperty("result").GetProperty("code").GetString()=="OK_SOLD"&&DemoEvidence.SameBusinessResult(sold.GetProperty("result"),retry.GetProperty("result")),"New primary confirms before original deadline; retry returns the same ticket");
        DemoEnvironment.Check(await environment.Rpc.Agent(3,new{type="START_HOST"}));
        await DemoEnvironment.Wait(async()=>{await environment.Rpc.Status(3);return true;},"Old S3 TLS restart",75);
        await environment.Recover("ttl-rejoin-s3","Rejoin",source:2,target:3);
        var expiryId=original[1].GetProperty("ExpiryRequestId").GetGuid();
        await DemoEnvironment.Wait(async()=>
        {
            var sql=await environment.Rpc.Agent(2,new{type="SQL"});
            return sql.GetProperty("reservations").EnumerateArray().Any(r=>r.GetProperty("ReservationId").GetGuid()==original[1].GetProperty("ReservationId").GetGuid()&&r.GetProperty("Status").GetString()=="EXPIRED");
        },"Persisted hold expires after primary promotion and restart",90);
        JsonElement[] snapshots=[];
        await DemoEnvironment.Wait(async()=>
        {
            snapshots=await Task.WhenAll(new[]{1,2,3}.Select(i=>environment.Rpc.Agent(i,new{type="SQL"})));
            return snapshots.All(s=>s.GetProperty("events").GetArrayLength()==4&&s.GetProperty("results").GetArrayLength()==4&&s.GetProperty("tickets").GetArrayLength()==1&&s.GetProperty("audit").GetProperty("matchesHistory").GetBoolean())&&snapshots.Select(s=>s.GetProperty("audit").GetProperty("headHash").GetString()).Distinct().Count()==1&&snapshots.Select(s=>s.GetProperty("audit").GetProperty("digest").GetString()).Distinct().Count()==1;
        },"All replicas converge after actual primary change and expiry",35);
        foreach(var sql in snapshots)
        {
            Check(sql.GetProperty("events").EnumerateArray().Count(e=>e.GetProperty("RequestId").GetGuid()==expiryId)==1,"Exactly one persisted expiry event on replica S"+sql.GetProperty("nodeId").GetInt32());
            var saved=sql.GetProperty("results").EnumerateArray().Single(r=>r.GetProperty("RequestId").GetGuid()==holdIds[1]).GetProperty("ResultPayloadBytes").GetString();
            var old=before.GetProperty("results").EnumerateArray().Single(r=>r.GetProperty("RequestId").GetGuid()==holdIds[1]).GetProperty("ResultPayloadBytes").GetString();
            Check(saved==old,"HOLD result bytes remain unchanged after expiry on replica S"+sql.GetProperty("nodeId").GetInt32());
        }
        DemoJson.Save(Path.Combine(evidence,"ttl-after.json"),snapshots);
        Check(true,"Live failover preserves deadlines, one sold ticket, one expiry and identical SQL hash/digest across three replicas");
        return checks;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            checks.Add(name); Console.WriteLine("PASS " + name);
        }
    }

}
