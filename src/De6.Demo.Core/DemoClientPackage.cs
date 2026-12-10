using De6.Contracts;
namespace De6.Demo;
public static class DemoClientPackage
{
    public static string Export(DemoProfile profile, int clientId, string destination)
    {
        if (profile.Mode == "LAN_MONITOR") throw new InvalidOperationException("Select a prepared demo case before exporting a client.");
        var config = profile.Nodes.Single(n => n.Id == clientId).ClientConfig;
        var options = ConfigurationFile.ReadClient(config);
        if (options.DatasetId != profile.DatasetId) throw new InvalidDataException("Client case mismatch.");
        var source = Path.Combine(profile.Repository,"src","De6.Client.WinForms","bin","Release","net10.0-windows");
        var target = Path.Combine(Path.GetFullPath(destination), $"C{clientId}-{profile.ProfileId}");
        if (Directory.Exists(target)) throw new IOException("Client package directory already exists; choose a new destination.");
        Directory.CreateDirectory(target);
        var app = Path.Combine(target,"app"); Directory.CreateDirectory(app);
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {
            var extension=Path.GetExtension(file);
            if (extension is not (".dll" or ".exe" or ".json")) continue;
            var relative=Path.GetRelativePath(source,file); var path=Path.Combine(app,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.Copy(file,path);
        }
        File.Copy(config,Path.Combine(target,$"c{clientId}.json"));
        DemoJson.Save(Path.Combine(target,"client-pins.json"),profile.Nodes.ToDictionary(n=>n.Id,n=>n.Pin));
        DemoJson.Save(Path.Combine(target,"case.json"),new { profile.ProfileId, profile.DatasetId, clientId, ownerId=options.OwnerId });
        File.WriteAllText(Path.Combine(target,"Run.ps1"), "$ErrorActionPreference='Stop'\n$env:DE6_CLIENT_TLS_PINS=Join-Path $PSScriptRoot 'client-pins.json'\n$env:DE6_CLIENT_RUNTIME_ROOT=Join-Path $PSScriptRoot 'runtime'\n& (Join-Path $PSScriptRoot 'app/De6.Client.WinForms.exe') --config (Join-Path $PSScriptRoot 'c"+clientId+".json')\n");
        File.WriteAllText(Path.Combine(target,"Run.cmd"),"@echo off\r\npowershell.exe -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Run.ps1\"\r\n");
        return target;
    }
}
