using System.Diagnostics;
using System.IO;
using System.Text;
using MouseChord.Win.Core;

namespace MouseChord.Win.Native;

public readonly record struct ActiveRemoteWindow(IntPtr Hwnd, string Title);

public sealed class UuDeviceDiscovery
{
    private readonly object _lock = new();
    private HashSet<string> _macTitles = new(StringComparer.Ordinal);
    private int _watchedUuPid;
    private bool _queryRunning;
    private long _refreshAfterTick;
    private readonly Dictionary<uint, (string Name, long Tick)> _pidNameCache = [];

    public IReadOnlyCollection<string> MacTitles
    {
        get { lock (_lock) return _macTitles.ToArray(); }
    }

    public bool GameViewerRunning => _watchedUuPid != 0;

    public void TickDiscovery()
    {
        int uuPid = 0;
        string? cliPath = null;
        try
        {
            foreach (var p in Process.GetProcessesByName(UuBridgePolicy.GameViewerProcessName))
            {
                using (p)
                {
                    if (uuPid == 0) uuPid = p.Id;
                    try
                    {
                        var exe = p.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(exe))
                        {
                            var dir = Path.GetDirectoryName(exe)!;
                            foreach (var cand in new[] { Path.Combine(dir, "uuyc-cli.exe"), Path.Combine(dir, "bin", "uuyc-cli.exe") })
                            {
                                if (File.Exists(cand))
                                {
                                    cliPath = cand;
                                    break;
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Access denied or exiting process
                    }
                }
            }
        }
        catch
        {
            return;
        }

        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (uuPid != _watchedUuPid)
            {
                _watchedUuPid = uuPid;
                _macTitles = new HashSet<string>(StringComparer.Ordinal);
                _refreshAfterTick = 0;
            }

            if (uuPid == 0 || string.IsNullOrEmpty(cliPath) || _queryRunning || now < _refreshAfterTick)
                return;

            _queryRunning = true;
        }

        int capturedPid = uuPid;
        string capturedCli = cliPath!;
        _ = Task.Run(() => RunCliDiscovery(capturedPid, capturedCli));
    }

    private void RunCliDiscovery(int uuPid, string cliPath)
    {
        HashSet<string> next = new(StringComparer.Ordinal);
        bool ok = false;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = cliPath,
                Arguments = "device list --json",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                var readTask = proc.StandardOutput.ReadToEndAsync();
                if (proc.WaitForExit(4000) && proc.ExitCode == 0)
                {
                    var json = readTask.GetAwaiter().GetResult();
                    next = UuBridgePolicy.ParseMacDeviceTitles(json);
                    ok = next.Count > 0;
                }
                else
                {
                    try { proc.Kill(); } catch { }
                }
            }
        }
        catch
        {
            ok = false;
        }

        lock (_lock)
        {
            _queryRunning = false;
            if (uuPid != _watchedUuPid) return;
            _macTitles = next;
            _refreshAfterTick = Environment.TickCount64 + (ok ? 300_000 : 3_000);
        }
    }

    public ActiveRemoteWindow? GetActiveMacWindow()
    {
        IntPtr hwnd = Win32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;

        HashSet<string> titles;
        lock (_lock)
        {
            if (_macTitles.Count == 0) return null;
            titles = _macTitles;
        }

        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;

        var procName = GetProcessNameCached(pid);
        if (!string.Equals(procName, UuBridgePolicy.GameViewerProcessName, StringComparison.OrdinalIgnoreCase))
            return null;

        var cls = Win32.GetWindowClassText(hwnd);
        var title = Win32.GetWindowTitleText(hwnd);
        return UuBridgePolicy.IsMacRemoteWindow(procName, cls, title, titles)
            ? new ActiveRemoteWindow(hwnd, title)
            : null;
    }

    private string GetProcessNameCached(uint pid)
    {
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_pidNameCache.TryGetValue(pid, out var entry) && now - entry.Tick < 10_000)
                return entry.Name;
        }

        string name = "";
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
        }
        catch
        {
            name = "";
        }

        lock (_lock)
        {
            if (_pidNameCache.Count > 128) _pidNameCache.Clear();
            _pidNameCache[pid] = (name, now);
        }
        return name;
    }
}
