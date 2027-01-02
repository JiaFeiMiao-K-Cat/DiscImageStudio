using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using DiscImageStudio.Burning;

internal static class RecorderAccessTests
{
    private const int AccessDenied = unchecked((int)0x80070005);

    internal static void Run()
    {
        var denied = new COMException("denied", AccessDenied);
        Require(OpticalDriveAccess.IsDenied(new UnauthorizedAccessException()), "managed access denied");
        Require(OpticalDriveAccess.IsDenied(new InvalidOperationException("speeds", denied)), "wrapped COM failure");
        Require(OpticalDriveAccess.IsDenied(new AggregateException(new IOException(), new Win32Exception(5))),
            "denial in a later aggregate branch");
        Require(OpticalDriveAccess.IsDenied(new Win32Exception(740)), "elevation required");
        Require(OpticalDriveAccess.IsDenied(new Win32Exception(1314)), "privilege not held");
        Require(OpticalDriveAccess.IsDenied(new MmcCommandException(0x46, new(AccessDenied, [], []))),
            "MMC transport access denied");

        Require(!OpticalDriveAccess.IsDenied(new IOException("0x80070005")), "message text is not a code");
        Require(!OpticalDriveAccess.IsDenied(new Win32Exception(32)), "sharing violation");
        Require(!OpticalDriveAccess.IsDenied(new COMException("busy", OpticalMediaAvailability.BusyHResult)), "busy");
        Require(!OpticalDriveAccess.IsDenied(new OpticalMediaUnavailableException(
            OpticalMediaUnavailableReason.NoMedia, denied)), "empty tray");
        Require(!OpticalDriveAccess.IsDenied(new OperationCanceledException("cancelled", denied)), "cancellation");

        var disconnected = new COMException("gone", unchecked((int)0x8007048F));
        foreach (bool sidebar in new[] { false, true })
        {
            Require(ImapiCom.CollectRecorders<int>(0, _ => throw denied, default, sidebar).Count == 0,
                "no attached drive");
            var mixed = ImapiCom.CollectRecorders(5, index => index switch
            {
                0 or 4 => throw denied,
                2 => throw disconnected,
                _ => index
            }, default, sidebar);
            Require(mixed.SequenceEqual([1, 3]), "usable drives survive inaccessible devices in original order");
            ExpectOriginal(denied, () => ImapiCom.CollectRecorders<int>(1, _ => throw denied, default, sidebar));
            ExpectOriginal(denied, () => ImapiCom.CollectRecorders<int>(2,
                index => throw (index == 0 ? disconnected : denied), default, sidebar));
        }

        ExpectOriginal(disconnected, () => ImapiCom.CollectRecorders<int>(1, _ => throw disconnected, default));
        Require(ImapiCom.CollectRecorders<int>(1, _ => throw disconnected, default, ignoreUnavailable: true).Count == 0,
            "a hot-unplug can still hide the sidebar card");
        using var cancellation = new CancellationTokenSource();
        try
        {
            ImapiCom.CollectRecorders<int>(1, _ =>
            {
                cancellation.Cancel();
                throw denied;
            }, cancellation.Token);
            throw new InvalidOperationException("A cancelled poll should discard its result.");
        }
        catch (OperationCanceledException exception) when (exception.CancellationToken == cancellation.Token)
        {
        }
        Console.WriteLine("recorder-access: passed (denial, mixed devices, disconnect, cancellation)");
    }

    private static void ExpectOriginal(Exception expected, Action action)
    {
        try { action(); }
        catch (Exception exception) when (ReferenceEquals(exception, expected)) { return; }
        throw new InvalidOperationException("The original recorder failure was lost.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("recorder-access: " + message);
    }
}
