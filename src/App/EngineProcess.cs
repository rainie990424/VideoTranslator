using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>A local engine running without any window.</summary>
internal sealed class EngineProcess : IDisposable
{
    private readonly Process _process;
    private readonly Queue<string> _tail = new();

    public HttpClient Http { get; }
    /// <summary>The engine's own list of CPU instructions it was built with.</summary>
    public string CpuFeatures { get; private set; } = "(not reported)";
    public int Id { get; }
    public bool HasExited => _process.HasExited;
    public long MemoryBytes { get { _process.Refresh(); return _process.HasExited ? 0 : _process.WorkingSet64; } }

    private EngineProcess(Process process, int port)
    {
        _process = process;
        Id = process.Id;
        Http = LocalHttp.Create(port);
    }

    /// <summary>
    /// Arguments use paths relative to the program folder, because the engines may fail on
    /// non-English characters in a full path (the USB folder can have any name).
    /// </summary>
    public static async Task<EngineProcess> StartAsync(string exe, IEnumerable<string> args,
        string readyPath, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var info = new ProcessStartInfo(Path.Combine(AppPaths.Root, exe))
        {
            WorkingDirectory = AppPaths.Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        foreach (var a in new[] { "--host", "127.0.0.1", "--port", port.ToString() }) info.ArgumentList.Add(a);

        var process = new Process { StartInfo = info };
        var engine = default(EngineProcess);
        try
        {
            process.Start();
            engine = new EngineProcess(process, port);
            process.OutputDataReceived += (_, e) => engine.Remember(e.Data);
            process.ErrorDataReceived += (_, e) => engine.Remember(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var deadline = DateTime.UtcNow.AddMinutes(5); // A slow USB drive takes a while.
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (process.HasExited)
                    throw new InvalidOperationException(
                        $"{Path.GetFileName(exe)} 啟動失敗（代碼 {process.ExitCode}）\n{engine.Tail()}");
                try
                {
                    using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    probe.CancelAfter(2000);
                    using var r = await engine.Http.GetAsync(readyPath, probe.Token);
                    if (r.IsSuccessStatusCode) return engine;
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                if (DateTime.UtcNow > deadline) throw new TimeoutException("引擎啟動逾時\n" + engine.Tail());
                await Task.Delay(500, ct);
            }
        }
        catch
        {
            if (engine != null) engine.Dispose(); else process.Dispose();
            throw;
        }
    }

    private void Remember(string? line)
    {
        if (line == null) return;
        if (line.Contains("F16C =")) CpuFeatures = line.Trim();
        lock (_tail)
        {
            _tail.Enqueue(line);
            while (_tail.Count > 30) _tail.Dequeue();
        }
    }

    public string Tail() { lock (_tail) return string.Join("\n", _tail); }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(10000);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        _process.Dispose();
        Http.Dispose();
    }
}
