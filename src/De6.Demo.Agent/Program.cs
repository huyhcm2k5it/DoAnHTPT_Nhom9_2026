using De6.Demo;
if (args.Length is not (4 or 6) || args[0] != "--profile" || args[2] != "--node" || !int.TryParse(args[3], out var node) || node is < 1 or > 3) return 2;
var profile = args.Length == 6 && args[4] == "--repository" ? DemoLan.Install(args[1], args[5], node) : DemoProfile.Load(args[1]);
if (profile.Mode == "LAN_NODE" && profile.LocalNodeId != node) return 2;
if (profile.Mode is not ("LOCAL" or "LAN_NODE")) return 2;
using var stop = new CancellationTokenSource(); Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
Console.WriteLine($"Agent S{node} · {profile.Mode} · {profile.Nodes[node - 1].Host}:{profile.Nodes[node - 1].AgentPort} · Dataset {profile.DatasetId}");
await new NodeAgent(profile, node).Run(stop.Token); return 0;
