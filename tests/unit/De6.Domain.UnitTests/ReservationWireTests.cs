using System.Text.Json;
using De6.Booking.Domain;
using De6.Client.Sdk;
using De6.Cluster.Control;
using De6.Contracts;
using De6.Server.Host;

namespace De6.Domain.UnitTests;
internal static partial class Program
{
    private static async Task RunReservationWireTests()
    {
        foreach (var action in new[] { BookingAction.Confirm, BookingAction.Cancel })
        await RunTestAsync($"Host accepts SDK canonical {action} N UUID and equivalent D UUID", async () =>
        {
            var recorder = new ReservationRecorder();
            var dataset = Fixtures.SampleDatasetId;
            var dispatcher = new ClientRequestDispatcher(dataset, 3, new ClusterControl(3, dataset), recorder, new ClientSessionManager([]));
            var session = new ClientSessionRecord("fixture", "A", dataset, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1));
            var id = Guid.NewGuid(); var reservation = Guid.NewGuid();
            using var canonical = JsonDocument.Parse(ReadModelCodec.WriteCanonicalCommand(new(action, 1, 1, reservation)));
            var request = new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1, canonical.RootElement.Clone(), id);
            using var reply = JsonDocument.Parse(await dispatcher.DispatchAsync(request, session, _ => { }, default));
            AssertEqual("RETRY_LATER", reply.RootElement.GetProperty("status").GetString());
            AssertEqual(reservation, recorder.Last!.Identity.Command.ReservationId);
            string hash = recorder.Last.Identity.CommandHash;
            var d = JsonSerializer.SerializeToElement(new { action = action.ToString().ToUpperInvariant(), tripId = 1, seatNo = 1,
                reservationId = reservation.ToString("D") });
            await dispatcher.DispatchAsync(request with { Payload = d }, session, _ => { }, default);
            AssertEqual(hash, recorder.Last!.Identity.CommandHash);
        });
        foreach (var invalid in new[] {
            "{\"action\":\"CONFIRM\",\"tripId\":1,\"seatNo\":1}",
            "{\"action\":\"CANCEL\",\"tripId\":1,\"seatNo\":1,\"reservationId\":null}",
            "{\"action\":\"CANCEL\",\"tripId\":1,\"seatNo\":1,\"reservationId\":42}",
            "{\"action\":\"CANCEL\",\"tripId\":1,\"seatNo\":1,\"reservationId\":\"\"}",
            "{\"action\":\"CONFIRM\",\"tripId\":1,\"seatNo\":1,\"reservationId\":\"bad-id\"}",
            "{\"action\":\"CANCEL\",\"tripId\":1,\"seatNo\":1,\"reservationId\":\"00000000000000000000000000000000\"}",
            "{\"action\":\"HOLD\",\"tripId\":1,\"seatNo\":1,\"reservationId\":\"11111111111111111111111111111111\"}",
            "{\"action\":\"HOLD\",\"tripId\":2,\"seatNo\":1}",
            "{\"action\":\"HOLD\",\"tripId\":1,\"seatNo\":11}" })
        await RunTestAsync("Host rejects invalid command fields before coordinator: " + invalid, async () =>
        {
            var dataset = Fixtures.SampleDatasetId;
            var recorder = new ReservationRecorder();
            var dispatcher = new ClientRequestDispatcher(dataset, 3, new ClusterControl(3, dataset), recorder, new ClientSessionManager([]));
            var session = new ClientSessionRecord("fixture", "A", dataset, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1));
            using var document = JsonDocument.Parse(invalid);
            var request = new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1, document.RootElement.Clone(), Guid.NewGuid());
            using var reply = JsonDocument.Parse(await dispatcher.DispatchAsync(request, session, _ => { }, default));
            AssertEqual("REJECTED", reply.RootElement.GetProperty("status").GetString());
            AssertEqual(invalid.Contains("\"tripId\":2") || invalid.Contains("\"seatNo\":11")
                ? "INVALID_COMMAND_FIELDS" : "INVALID_RESERVATION_ID", reply.RootElement.GetProperty("error").GetString());
            AssertEqual(0, recorder.Calls);
        });
        await RunTestAsync("Host validation diagnostics never log payload, password or session token", async () =>
        {
            var dataset = Fixtures.SampleDatasetId; var logs = new List<string>();
            var dispatcher = new ClientRequestDispatcher(dataset, 3, new ClusterControl(3, dataset), new ReservationRecorder(),
                new ClientSessionManager([]), diagnostic: logs.Add);
            var session = new ClientSessionRecord("private-session-sentinel", "A", dataset, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1));
            var payload = JsonSerializer.SerializeToElement(new { action = "CANCEL", tripId = 1, seatNo = 1,
                reservationId = "private-payload-sentinel", password = "private-password-sentinel" });
            var request = new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1, payload, Guid.NewGuid());
            await dispatcher.DispatchAsync(request, session, _ => { }, default);
            AssertEqual(1, logs.Count);
            AssertTrue(!logs[0].Contains("sentinel") && !logs[0].Contains("password") && !logs[0].Contains("reservationId"));
            using var log = JsonDocument.Parse(logs[0]);
            AssertEqual(request.RequestId, log.RootElement.GetProperty("requestId").GetGuid());
        });
        await RunTestAsync("Host keeps the authenticated socket usable after invalid reservationId", async () =>
        {
            var dataset = Fixtures.SampleDatasetId;
            var recorder = new ReservationRecorder();
            var dispatcher = new ClientRequestDispatcher(dataset, 3, new ClusterControl(3, dataset), recorder,
                new ClientSessionManager([ClientSessionManager.HashAccount("A", "A", "fixture-secret")]));
            var pair = await CreateLoopbackChannelPairAsync();
            await using var client = pair.ClientChannel;
            await using var server = pair.ServerChannel;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var handling = dispatcher.HandleConnectionAsync(server, stop.Token);
            async Task<JsonElement> Send(object payload, Guid? id = null)
            {
                var envelope = new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1, JsonSerializer.SerializeToElement(payload), id);
                await client.WriteFrameAsync(WireCodec.SerializeEnvelope(envelope), stop.Token);
                return WireCodec.DeserializeEnvelope(await client.ReadFrameAsync(stop.Token)).Payload;
            }
            try
            {
                AssertEqual("OK", (await Send(new { type = "LOGIN", username = "A", password = "fixture-secret" })).GetProperty("status").GetString());
                AssertEqual("REJECTED", (await Send(new { action = "CANCEL", tripId = 1, seatNo = 1, reservationId = "bad" }, Guid.NewGuid())).GetProperty("status").GetString());
                AssertEqual("RETRY_LATER", (await Send(new { action = "CANCEL", tripId = 1, seatNo = 1,
                    reservationId = Guid.NewGuid().ToString("N") }, Guid.NewGuid())).GetProperty("status").GetString());
                AssertEqual(1, recorder.Calls);
            }
            finally { stop.Cancel(); await handling; }
        });
    }
    private sealed class ReservationRecorder : ICommandCoordinator
    {
        internal AuthenticatedCommand? Last;
        internal int Calls;
        public Task<CommandReply> SubmitAsync(AuthenticatedCommand command, CancellationToken token)
        { Last = command; Calls++; return Task.FromResult(new CommandReply(TransportStatus.RetryLater, null)); }
        public Task<StableSnapshot> GetSeatsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<CommandReply> GetResultAsync(Guid id, string owner, CancellationToken token) => throw new NotSupportedException();
        public Task<StableReservationsSnapshot> GetMyReservationsAsync(string owner, CancellationToken token) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
