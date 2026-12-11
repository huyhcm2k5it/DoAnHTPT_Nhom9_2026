using System.Text.Json;
using De6.Client.Sdk;
using De6.Contracts;
using De6.Demo;

// Technical regression only: does not add a case to the 10 Dashboard / 5 manual demo catalogue.
internal static class CounterDCase
{
    public static async Task Run(DemoProfile session, Action<bool, string> check)
    {
        var profile = DemoLan.CreateCase(session);
        await using var environment = new DemoEnvironment(profile);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        var clients = new List<SdkBookingGateway>();
        try
        {
            await environment.Start(token);
            await environment.Recover("counter-d-bootstrap", "Bootstrap", token: token);
            await DemoEnvironment.Wait(async () =>
            {
                var states = await Task.WhenAll(profile.Nodes.Select(n => environment.Rpc.Status(n.Id, token)));
                return states.Count(s => s.GetProperty("role").GetString() == "PRIMARYREADY") == 1 &&
                    states.Count(s => s.GetProperty("role").GetString() == "BACKUPREADY") == 2;
            }, "C4 regression cluster ready", token: token);

            var exported = DemoClientPackage.Export(profile, 4, Path.Combine(profile.Root, "client-export"));
            var package = Path.Combine(profile.Root, "Máy An client only");
            Directory.Move(exported, package);
            var options = ConfigurationFile.ReadClient(Path.Combine(package, "c4.json"));
            var pins = DemoJson.Read<Dictionary<int, string>>(Path.Combine(package, "client-pins.json"));
            check(options.ClientId == 4 && options.OwnerId == "D" && options.Servers.Length == 3,
                "Moved C4 package keeps D identity and three-server topology");
            using (var process = new DemoProcess(Path.Combine(package, "app", "De6.Client.WinForms.exe"),
                new[] { "--config", Path.Combine(package, "c4.json"), "--check" }, package, Path.Combine(package, "startup-check")))
            {
                try { check(await process.Wait(token) == 0, "Exported WinForms binary validates C4 without repository or SQL on client"); }
                finally { await process.Stop(); }
            }
            TlsClientNodeConnectionFactory Factory(string owner) => new(n => pins[n.NodeId],
                new ClientLoginRequest(owner, profile.Accounts[owner], profile.DatasetId), owner);
            foreach (var endpoint in options.Servers)
            {
                await using var connection = await Factory("D").ConnectAsync(endpoint, token);
                check(true, "D authenticates with pinned TLS on S" + endpoint.NodeId);
            }
            SdkBookingGateway Open(int id)
            {
                var owner = ((char)('A' + id - 1)).ToString();
                var config = options with { ClientId = id, OwnerId = owner, DataDirectory = $"data/clients/c{id}" };
                var store = new FileClientPendingStore(Path.Combine(package, "runtime", config.DataDirectory), profile.DatasetId, owner);
                var gateway = new SdkBookingGateway(config, owner, store, new ClientRouteManager(config, Factory(owner)));
                clients.Add(gateway); return gateway;
            }
            var a = Open(1); var b = Open(2); var c = Open(3); var d = Open(4);
            var snapshot = await d.ReadSeatsAsync(token);
            check(snapshot.DatasetId == profile.DatasetId && snapshot.Seats.Count == 10, "D reads ten shared seats from the active case");

            CommandIdentity Identity(string owner, BookingAction action, int seat, Guid? reservation = null)
            {
                var command = new CommandData(action, 1, seat, reservation);
                return new(profile.DatasetId, Guid.NewGuid(), owner, BookingCanonical.CommandHash(profile.DatasetId, owner, command), command);
            }
            async Task<BusinessResult> Send(SdkBookingGateway gateway, CommandIdentity identity, string expected)
            {
                var outcome = await gateway.ExecuteAsync(identity, BookingCommandCodec.Write(identity.Command), token);
                check(outcome.Kind == CommandOutcomeKind.Final && outcome.Result?.Code == expected,
                    $"{identity.OwnerId} {identity.Command.Action}: expected {expected}, got {outcome.Kind}/{outcome.Result?.Code}");
                return outcome.Result!;
            }
            var held = await Send(d, Identity("D", BookingAction.Hold, 1), ResultCodes.OkHeld);
            await Send(a, Identity("A", BookingAction.Confirm, 1, held.ReservationId), ResultCodes.NotOwner);
            await Send(b, Identity("B", BookingAction.Cancel, 1, held.ReservationId), ResultCodes.NotOwner);
            await Send(d, Identity("D", BookingAction.Cancel, 1, held.ReservationId), ResultCodes.OkCancelled);
            held = await Send(d, Identity("D", BookingAction.Hold, 1), ResultCodes.OkHeld);
            var confirm = Identity("D", BookingAction.Confirm, 1, held.ReservationId);
            var sold = await Send(d, confirm, ResultCodes.OkSold);
            var replay = await d.ResolveAsync(confirm.RequestId, token);
            check(sold.TicketId is not null && replay.Kind == CommandOutcomeKind.Final && sold == replay.Result,
                "Resolved D RequestId returns exactly the same ticket");
            // Also replay over a fresh wire connection, bypassing SDK's local resolved-result cache.
            var wireReplay = await environment.Rpc.Client(3, new { type = "CONFIRM", tripId = 1, seatNo = 1, reservationId = held.ReservationId }, confirm.RequestId, token, owner: "D");
            check(wireReplay.GetProperty("status").GetString() == "FINAL" &&
                CanonicalProtocol.DeserializeBusinessResult(JsonSerializer.SerializeToUtf8Bytes(wireReplay.GetProperty("result"))) == sold,
                "Server deduplicates D retry across connections");
            foreach (var gateway in new[] { a, b, c })
                check((await gateway.ReadMyReservationsAsync(token)).Reservations.Count == 0, "Other counter cannot read D reservations");
            check((await d.ReadMyReservationsAsync(token)).Reservations.All(r => r.OwnerId == "D"), "D sees only D reservations");
            await d.DisposeAsync(); clients.Remove(d); d = Open(4);
            check((await d.ReadMyReservationsAsync(token)).Reservations.Any(r => r.TicketId == sold.TicketId), "Reopened D client sees the existing ticket");

            var raceClients = new[] { a, b, c, d };
            var raceCommands = new[] { "A", "B", "C", "D" }.Select(owner => Identity(owner, BookingAction.Hold, 2)).ToArray();
            var race = await Task.WhenAll(raceClients.Select((gateway, i) => gateway.ExecuteAsync(raceCommands[i], BookingCommandCodec.Write(raceCommands[i].Command), token)));
            check(race.All(r => r.Kind == CommandOutcomeKind.Final) && race.Count(r => r.Result?.Code == ResultCodes.OkHeld) == 1 &&
                race.Count(r => r.Result?.Code == ResultCodes.SeatBusy) == 3, "Four simultaneous counters: one HOLD winner, three SEAT_BUSY");
            var winner = Array.FindIndex(race, r => r.Result?.Code == ResultCodes.OkHeld);
            await Send(raceClients[winner], Identity(raceCommands[winner].OwnerId, BookingAction.Cancel, 2, race[winner].Result!.ReservationId), ResultCodes.OkCancelled);

            JsonElement[] sql = [];
            await DemoEnvironment.Wait(async () =>
            {
                sql = await Task.WhenAll(profile.Nodes.Select(n => environment.Rpc.Agent(n.Id, new { type = "SQL" }, token)));
                return BenchmarkRun.RequireConverged(sql);
            }, "C4 SQL convergence", token: token);
            foreach (var row in sql)
            {
                DemoJson.Save(Path.Combine(profile.Root, $"counter-d-sql-s{row.GetProperty("nodeId").GetInt32()}.json"), row);
                check(row.GetProperty("tickets").GetArrayLength() == 1 &&
                    row.GetProperty("events").EnumerateArray().Count(e => e.GetProperty("RequestId").GetGuid() == confirm.RequestId) == 1,
                    "Each SQL replica has one D ticket and one CONFIRM event");
            }
            check(true, "All three SQL histories, head hashes and business digests agree after C4 operations");
            DemoJson.Save(Path.Combine(profile.Root, "counter-d-report.json"), new { verdict = "PASS", topology = "three loopback servers, one SQL instance; not physical LAN", profile.DatasetId, profile.ProfileId, ticket = sold.TicketId });
            Console.WriteLine("COUNTER_D_EVIDENCE " + profile.Root);
        }
        finally
        {
            try { foreach (var gateway in clients) await gateway.DisposeAsync(); }
            finally { await environment.Stop(); }
        }
        foreach (var node in profile.Nodes)
        {
            var state = await environment.Rpc.Agent(node.Id, new { type = "STATUS" });
            check(!state.GetProperty("hostAlive").GetBoolean() && !state.GetProperty("workerAlive").GetBoolean(), "C4 owned processes stopped S" + node.Id);
        }
    }
}
