using System.ComponentModel;

namespace DiscImageStudio.Burning;

/// <summary>Recognizes access errors from recorder queries, including wrapped IMAPI failures.</summary>
public static class OpticalDriveAccess
{
    private const int AccessDenied = 5;
    private const int ElevationRequired = 740;
    private const int PrivilegeNotHeld = 1314;

    public static bool IsDenied(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (Exception? error = exception; error is not null; error = error.InnerException)
        {
            if (error is OperationCanceledException or OpticalMediaUnavailableException
                or MmcCommandException { HasValidSense: true })
                return false;
            if (error is AggregateException aggregate)
                return aggregate.InnerExceptions.Any(IsDenied);

            // IMAPI and the MMC transport both preserve HRESULT_FROM_WIN32 values.
            if (error is UnauthorizedAccessException
                or Win32Exception { NativeErrorCode: AccessDenied or ElevationRequired or PrivilegeNotHeld }
                || error.HResult is unchecked((int)0x80070005)
                    or unchecked((int)0x800702E4) or unchecked((int)0x80070522))
                return true;
        }

        return false;
    }
}
