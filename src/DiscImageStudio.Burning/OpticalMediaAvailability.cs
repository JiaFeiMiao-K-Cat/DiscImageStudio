using System.Runtime.InteropServices;

namespace DiscImageStudio.Burning;

/// <summary>Why a media query could not reach a disc. These are drive states, not failures:
/// the caller asks the user to insert a disc or waits, instead of treating them as errors.</summary>
public enum OpticalMediaUnavailableReason
{
    /// <summary>The tray is empty (IMAPI E_IMAPI_RECORDER_MEDIA_NO_MEDIA, or MMC sense 02/3A).</summary>
    NoMedia,

    /// <summary>A disc is loaded but the drive is still spinning it up, formatting or busy.</summary>
    BecomingReady,
}

/// <summary>A media query met an empty or not-yet-ready drive.</summary>
public sealed class OpticalMediaUnavailableException : InvalidOperationException
{
    public OpticalMediaUnavailableException(OpticalMediaUnavailableReason reason, Exception? innerException = null)
        : base(reason == OpticalMediaUnavailableReason.NoMedia
            ? "所选光驱中没有盘片。"
            : "光驱正在准备盘片，请稍候。", innerException)
    {
        Reason = reason;
    }

    public OpticalMediaUnavailableReason Reason { get; }
}

internal static class OpticalMediaAvailability
{
    // imapi2error.h
    internal const int NoMediaHResult = unchecked((int)0xC0AA0202);
    internal const int BecomingReadyHResult = unchecked((int)0xC0AA0205);
    internal const int FormatInProgressHResult = unchecked((int)0xC0AA0206);
    internal const int BusyHResult = unchecked((int)0xC0AA0207);

    /// <summary>Maps an IMAPI or MMC failure to a drive state; null means a genuine failure.</summary>
    internal static OpticalMediaUnavailableReason? Classify(Exception exception) => exception switch
    {
        MmcCommandException { IsMediumNotPresent: true } => OpticalMediaUnavailableReason.NoMedia,
        MmcCommandException { IsOperationInProgress: true } => OpticalMediaUnavailableReason.BecomingReady,
        // Without sense data the HRESULT is all the drive reported (for example 0xC0AA0202).
        MmcCommandException { HasValidSense: false } mmc => Classify(mmc.HResult),
        MmcCommandException => null,
        COMException com => Classify(com.HResult),
        _ => null,
    };

    internal static OpticalMediaUnavailableReason? Classify(int hresult) => hresult switch
    {
        NoMediaHResult => OpticalMediaUnavailableReason.NoMedia,
        BecomingReadyHResult or FormatInProgressHResult or BusyHResult
            => OpticalMediaUnavailableReason.BecomingReady,
        _ => null,
    };
}
