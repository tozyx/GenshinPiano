using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Threading;
using GenshinPiano.Infrastructure.Input;
using Microsoft.Win32.SafeHandles;

namespace GenshinPiano.App.Services;

internal static class PracticeInputBroker
{
    internal const string Switch = "--practice-input";
    private const string Prefix = "GenshinPiano.Practice.";

    internal static int WindowProcess(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    internal static bool NeedsElevation(int pid)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !OpenProcessToken(process, 8, out var token)) return false;
        using (token)
            return GetTokenInformation(token, 20, out var elevated, sizeof(int), out _) && elevated != 0;
    }

    // Called on the overlay dispatcher. It owns the only server handle.
    internal static async Task ListenAsync(int game, Action<int, bool> onKey, CancellationToken stop)
    {
        var id = Guid.NewGuid();
        using var pipe = new NamedPipeServerStream(Prefix + id.ToString("N"), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var close = stop.Register(pipe.Dispose);
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, Verb = "runas",
            Arguments = $"{Switch} {Environment.ProcessId} {game} {id:N}",
            WorkingDirectory = AppContext.BaseDirectory
        };
        using var child = await Task.Run(() => Process.Start(start), stop)
            ?? throw new IOException("Unable to start practice input.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await pipe.WaitForConnectionAsync(timeout.Token);
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != child.Id)
            throw new IOException("Unexpected input client.");

        var packet = new byte[2];
        while (true)
        {
            await pipe.ReadExactlyAsync(packet, stop);
            stop.ThrowIfCancellationRequested();
            onKey(packet[0], packet[1] != 0);
        }
    }

    // No WPF application, file loading, settings, or command channel in this process.
    internal static int Run(string[] args)
    {
        if (args.Length != 4 || !int.TryParse(args[1], out var parent) ||
            !int.TryParse(args[2], out var game) || !Guid.TryParseExact(args[3], "N", out var id))
            return 1;
        try
        {
            using var pipe = new NamedPipeClientStream(".", Prefix + id.ToString("N"), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(2000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != parent) return 1;
            using var host = Process.GetProcessById(parent);
            using var target = Process.GetProcessById(game);
            if (!string.Equals(host.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
                || host.SessionId != target.SessionId ||
                !new[] { "YuanShen", "GenshinImpact" }.Contains(target.ProcessName, StringComparer.OrdinalIgnoreCase))
                return 1;

            var dispatcher = Dispatcher.CurrentDispatcher;
            using var listener = new WindowsGlobalEscapeListener();
            using var shutdown = new CancellationTokenSource();
            target.EnableRaisingEvents = true;
            target.Exited += (_, _) => dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            if (target.HasExited) return 1;
            // The server never writes. EOF also covers a crash of the main application.
            _ = pipe.ReadAsync(new byte[1], shutdown.Token).AsTask().ContinueWith(task =>
            {
                _ = task.Exception;
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            }, TaskScheduler.Default);
            listener.PracticeKeyChanged += (key, down) =>
            {
                if (WindowProcess(GetForegroundWindow()) != game) return;
                dispatcher.InvokeAsync(() =>
                {
                    if (target.HasExited) { dispatcher.InvokeShutdown(); return; }
                    if (WindowProcess(GetForegroundWindow()) != game) return;
                    try { pipe.Write([(byte)key, down ? (byte)1 : (byte)0]); }
                    catch (IOException) { dispatcher.InvokeShutdown(); }
                }, DispatcherPriority.Input);
            };
            Dispatcher.Run();
            shutdown.Cancel();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or ArgumentException or
            InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            return 1;
        }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, int access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int info, out int value, int size, out int length);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
}
