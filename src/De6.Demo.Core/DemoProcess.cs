using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace De6.Demo;

public sealed record DemoProcessRecord(int Pid, long StartUtcTicks, string Executable, string Arguments);
public sealed class DemoProcess : IDisposable
{
    private readonly Process process;
    private readonly SemaphoreSlim stopGate = new(1, 1);
    private readonly StreamWriter stdout, stderr;
    internal string LogPrefix { get; }
    public DemoProcessRecord Record { get; }
    public bool Alive => !process.HasExited;
    public int? ExitCode => process.HasExited ? process.ExitCode : null;
    public DemoProcess(string executable, IEnumerable<string> arguments, string workingDirectory, string logPrefix, Dictionary<string, string>? environment = null, bool visible = false)
    {
        LogPrefix = logPrefix;
        Directory.CreateDirectory(Path.GetDirectoryName(logPrefix)!);
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = !visible,
            WindowStyle = visible ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        if (environment is not null) foreach (var (k, v) in environment) info.Environment[k] = v;
        stdout = new StreamWriter(logPrefix + ".out.log", true, new UTF8Encoding(false)) { AutoFlush = true };
        stderr = new StreamWriter(logPrefix + ".err.log", true, new UTF8Encoding(false)) { AutoFlush = true };
        process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.WriteLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.WriteLine(e.Data); };
        if (!process.Start()) throw new InvalidOperationException("Could not start demo process.");
        string? actual = null;
        for (int attempt = 0; attempt < 40 && actual is null; attempt++)
        {
            try { actual = ImagePath(process); } catch (InvalidOperationException) { }
            if (actual is null) Thread.Sleep(25);
        }
        if (actual is null)
        {
            if (!process.HasExited) process.Kill(); process.WaitForExit(); stdout.Dispose(); stderr.Dispose();
            throw new InvalidOperationException("Started process did not expose a verifiable identity; it was stopped.");
        }
        Record = new(process.Id, process.StartTime.ToUniversalTime().Ticks, Path.GetFullPath(actual), string.Join(' ', info.ArgumentList));
        DemoJson.Save(logPrefix + ".process.json", Record); process.BeginOutputReadLine(); process.BeginErrorReadLine();
    }
    // MainModule may briefly be ntdll.dll during Windows loader startup.
    // Query the executable image attached to the owned process handle instead.
    private static string? ImagePath(Process value)
    {
        if (!OperatingSystem.IsWindows()) return value.MainModule?.FileName;
        var buffer = new StringBuilder(32768);
        int size = buffer.Capacity;
        if (!QueryFullProcessImageName(value.Handle, 0, buffer, ref size))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return Path.GetFullPath(buffer.ToString());
    }
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr processHandle, int flags, StringBuilder name, ref int size);
    public async Task<int> Wait(CancellationToken token = default) { await process.WaitForExitAsync(token); process.WaitForExit(); return process.ExitCode; }
    public async Task Stop()
    {
        await stopGate.WaitAsync();
        try
        {
            if (process.HasExited) return;
            try
            {
                if (process.Id != Record.Pid || process.StartTime.ToUniversalTime().Ticks != Record.StartUtcTicks ||
                    !string.Equals(ImagePath(process), Record.Executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Process identity changed; refusing to stop.");
                process.Kill(); await process.WaitForExitAsync();
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
        finally { stopGate.Release(); }
    }
    public void Dispose() { if (!process.HasExited) throw new InvalidOperationException("Stop owned process before disposing it."); process.WaitForExit(); process.Dispose(); stdout.Dispose(); stderr.Dispose(); }
}
