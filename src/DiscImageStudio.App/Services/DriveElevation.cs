using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using DiscImageStudio.Core.Calibration;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using Microsoft.Win32.SafeHandles;

namespace DiscImageStudio.Services;

/// <summary>One user-approved launch, one in-memory handoff. No project paths or commands
/// are accepted from the command line, and no on-disk recovery files are required.</summary>
internal static class DriveElevation
{
    internal const string Argument = "--elevated-restart";
    private const int NoPackage = 15700;
    private const int MaxBytes = CalibrationPhotoLimits.MaxSessionLength + 16 * 1024 * 1024;

    internal static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static bool IsDesktopExecutable
    {
        get
        {
            int length = 0;
            return Assembly.GetEntryAssembly() == typeof(Program).Assembly
                && Environment.ProcessPath is { } path && Path.IsPathFullyQualified(path)
                && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                && GetCurrentPackageFullName(ref length, IntPtr.Zero) == NoPackage;
        }
    }

    internal static bool CanRequest => IsDesktopExecutable && !IsAdministrator;

    internal static ProcessStartInfo StartInfo(Guid id) => new()
    {
        FileName = Environment.ProcessPath!,
        WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath!)!,
        UseShellExecute = true,
        Verb = "runas",
        ArgumentList = { Argument, id.ToString("N") },
    };

    internal static async Task RestartAsync(ElevationSnapshot snapshot)
    {
        if (!CanRequest) throw new InvalidOperationException();
        Guid id = Guid.NewGuid();
        using var pipe = CreateServer(id);
        using var child = Process.Start(StartInfo(id)) ?? throw new InvalidOperationException();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var exited = child.WaitForExitAsync(timeout.Token);
        try
        {
            var sent = SendAsync(pipe, child.Id, snapshot, timeout.Token);
            if (await Task.WhenAny(sent, exited) == exited) timeout.Cancel();
            await sent;
            if (child.HasExited) throw new InvalidOperationException(L.T("DriveAccess.Failed"));
        }
        finally
        {
            // Stop watching the new process once it has taken over the session.
            timeout.Cancel();
        }
    }

    private static string PipeName(Guid id) => $"DiscImageStudio-Restart-{id:N}";

    internal static NamedPipeServerStream CreateServer(Guid id)
    {
        // CurrentUserOnly checks elevation as well as account. UAC may also use a
        // different administrator account. Check the actual child PID before sending.
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName(id), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    internal static async Task SendAsync(NamedPipeServerStream pipe, int expectedChildId,
        ElevationSnapshot snapshot, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid) || pid != expectedChildId)
            throw new UnauthorizedAccessException();
        byte[] data = await Task.Run(() => JsonSerializer.SerializeToUtf8Bytes(snapshot), token).ConfigureAwait(false);
        if (data.Length > MaxBytes) throw new InvalidDataException();
        await pipe.WriteAsync(BitConverter.GetBytes(data.Length), token).ConfigureAwait(false);
        await pipe.WriteAsync(data, token).ConfigureAwait(false);
        byte[] response = new byte[1];
        await pipe.ReadExactlyAsync(response, token).ConfigureAwait(false);
        if (response[0] == 2) throw new InvalidDataException(L.T("部分图层图片无法读取"));
        if (response[0] != 1) throw new InvalidDataException(L.T("DriveAccess.Failed"));

        // Commit only after the replacement has restored its UI. Once we have
        // accepted readiness, a timeout must not split ownership of the session.
        token.ThrowIfCancellationRequested();
        await pipe.WriteAsync(new byte[] { 1 }, CancellationToken.None).ConfigureAwait(false);
    }

    internal static async Task ReceiveAsync(Guid id, Func<ElevationSnapshot, Task> restore)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        // Request only the granted rights. Generic write also asks for permission
        // to create another pipe instance, which a different admin doesn't have.
        using var client = new NamedPipeClientStream(".", PipeName(id), PipeAccessRights.ReadWrite,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);
        await client.ConnectAsync(10000, timeout.Token);
        if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out int pid))
            throw new UnauthorizedAccessException();
        using var source = Process.GetProcessById(pid);
        if (!string.Equals(source.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();

        byte[] length = new byte[sizeof(int)];
        await client.ReadExactlyAsync(length, timeout.Token);
        int count = BitConverter.ToInt32(length);
        if (count is <= 0 or > MaxBytes) throw new InvalidDataException();
        byte[] data = new byte[count];
        await client.ReadExactlyAsync(data, timeout.Token);
        var snapshot = await Task.Run(() => JsonSerializer.Deserialize<ElevationSnapshot>(data), timeout.Token)
            ?? throw new InvalidDataException();
        try { await restore(snapshot); }
        catch (Exception error)
        {
            // Report a fixed status, never private details from the admin account.
            byte status = error is FileNotFoundException ? (byte)2 : (byte)0;
            await client.WriteAsync(new byte[] { status }, timeout.Token);
            throw;
        }
        await client.WriteAsync(new byte[] { 1 }, timeout.Token);
        // Keep the new editor locked until the original accepts the handoff.
        // A timeout or crash in the sender closes the pipe without committing.
        byte[] commit = new byte[1];
        await client.ReadExactlyAsync(commit, CancellationToken.None);
        if (commit[0] != 1) throw new InvalidDataException();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref int length, IntPtr name);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
}
