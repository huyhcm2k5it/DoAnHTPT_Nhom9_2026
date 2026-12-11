using De6.Contracts;
namespace De6.Demo;
public static class DemoClientPackage
{
    public static string Export(DemoProfile profile, int clientId, string destination)
    {
        if (clientId is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(clientId));
        if (profile.Mode == "LAN_MONITOR") throw new InvalidOperationException("Select a prepared demo case before exporting a client.");
        if (clientId == 4 && !profile.Accounts.ContainsKey("D"))
            throw new InvalidOperationException("Phiên này chưa có tài khoản D. Cập nhật cả ba máy và tạo phiên LAN mới trên Dashboard; giữ nguyên dữ liệu phiên cũ.");
        // C4 is a counter, not a cluster member. Reuse the case's three server endpoints.
        var config = profile.Nodes.Single(n => n.Id == (clientId == 4 ? 1 : clientId)).ClientConfig;
        var options = ConfigurationFile.ReadClient(config);
        if (clientId == 4) options = options with { ClientId = 4, OwnerId = "D", DataDirectory = "data/clients/c4" };
        if (options.DatasetId != profile.DatasetId) throw new InvalidDataException("Client case mismatch.");
        var errors = ConfigurationValidator.Validate(options);
        if (errors.Count > 0) throw new InvalidDataException(string.Join("; ", errors));
        var source = Path.Combine(profile.Repository,"src","De6.Client.WinForms","bin","Release","net10.0-windows");
        if (!File.Exists(Path.Combine(source,"De6.Client.WinForms.exe")))
            throw new FileNotFoundException("Build the client in Release before exporting its package.");
        var target = Path.Combine(Path.GetFullPath(destination), $"C{clientId}-{profile.ProfileId}");
        if (target.StartsWith(Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose an export folder outside the client build directory.");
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
        DemoJson.Save(Path.Combine(target,$"c{clientId}.json"),options);
        DemoJson.Save(Path.Combine(target,"client-pins.json"),profile.Nodes.ToDictionary(n=>n.Id,n=>n.Pin));
        DemoJson.Save(Path.Combine(target,"case.json"),new { profile.ProfileId, profile.DatasetId, clientId, ownerId=options.OwnerId });
        File.WriteAllText(Path.Combine(target,"Run.ps1"), "$ErrorActionPreference='Stop'\n$env:DE6_CLIENT_TLS_PINS=Join-Path $PSScriptRoot 'client-pins.json'\n$env:DE6_CLIENT_RUNTIME_ROOT=Join-Path $PSScriptRoot 'runtime'\n& (Join-Path $PSScriptRoot 'app/De6.Client.WinForms.exe') --config (Join-Path $PSScriptRoot 'c"+clientId+".json')\nexit $LASTEXITCODE\n");
        File.WriteAllText(Path.Combine(target,"Run.cmd"),"@echo off\r\npowershell.exe -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Run.ps1\"\r\nif errorlevel 1 pause\r\n");
        File.WriteAllText(Path.Combine(target,"README.txt"), $"""
            QUẦY C{clientId} / TÀI KHOẢN {options.OwnerId}
            Ca: {profile.ProfileId} | Dataset: {profile.DatasetId}

            1. Cài .NET Desktop Runtime 10 x64 trên Windows (một lần).
            2. Giải nén toàn bộ gói vào thư mục có quyền ghi; mở Run.cmd.
            3. Đăng nhập {options.OwnerId}. Nhận mật khẩu riêng từ người điều phối S3.
            Không cần SQL Server, SDK, repository hoặc Agent trên máy chỉ chạy client.
            Gói chỉ kết nối ba server trong c{clientId}.json; không tạo server S4.
            Ba máy server phải cho IP máy client truy cập cổng client tương ứng.
            Khi đổi ca/IP, lấy gói xuất mới từ Dashboard. Dừng client cũ trước khi chuyển.
            Không xóa thư mục runtime khi còn lệnh UNKNOWN/PENDING; xử lý xong trước khi đổi ca.
            Không gửi profile controller, khóa PFX hoặc mật khẩu chung kèm gói này.
            """);
        return target;
    }
}
