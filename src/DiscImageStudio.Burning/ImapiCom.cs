using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace DiscImageStudio.Burning;

internal static class ImapiCom
{
    internal static dynamic CreateRecorder(string id)
    {
        dynamic recorder = CreateComObject("IMAPI2.MsftDiscRecorder2");
        try
        {
            recorder.InitializeDiscRecorder(id);
            return recorder;
        }
        catch
        {
            ReleaseComObject((object)recorder);
            throw;
        }
    }

    internal static IReadOnlyList<T> EnumerateRecorders<T>(CancellationToken cancellationToken,
        Func<string, int, dynamic, T> describe, bool ignoreUnavailable = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        dynamic master = CreateComObject("IMAPI2.MsftDiscMaster2");
        try
        {
            // IsSupportedEnvironment also returns false if every recorder denies access.
            // Open each device once so we can distinguish that case from an empty list.
            return CollectRecorders((int)master.Count, index =>
            {
                string id = (string)master.Item(index);
                object recorder = CreateRecorder(id);
                try
                {
                    return describe(id, index, recorder);
                }
                finally
                {
                    ReleaseComObject(recorder);
                }
            }, cancellationToken, ignoreUnavailable);
        }
        finally
        {
            ReleaseComObject((object)master);
        }
    }

    internal static IReadOnlyList<T> CollectRecorders<T>(int count, Func<int, T> read,
        CancellationToken cancellationToken, bool ignoreUnavailable = false)
    {
        List<T> devices = new(count);
        Exception? denied = null;
        COMException? unavailable = null;
        for (int index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                devices.Add(read(index));
            }
            catch (Exception exception) when (OpticalDriveAccess.IsDenied(exception))
            {
                denied ??= exception;
            }
            catch (COMException exception)
            {
                // The sidebar tolerates a drive unplugged during polling.
                if (!ignoreUnavailable) unavailable ??= exception;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (devices.Count == 0 && (denied ?? unavailable) is { } failure)
            ExceptionDispatchInfo.Throw(failure);
        return devices;
    }

    internal static dynamic CreateComObject(string programmaticId)
    {
        Type type = Type.GetTypeFromProgID(programmaticId, throwOnError: false)
            ?? throw new PlatformNotSupportedException(
                "Windows Image Mastering API 2 (IMAPI2) 不可用。");
        return Activator.CreateInstance(type)
            ?? throw new InvalidOperationException($"无法创建 Windows 刻录组件 {programmaticId}。");
    }

    internal static IReadOnlyList<string> ReadStrings(object? value)
    {
        if (value is not Array array)
        {
            return [];
        }

        List<string> result = [];
        foreach (object? item in array)
        {
            string? text = Convert.ToString(item)?.Trim();
            if (!string.IsNullOrWhiteSpace(text))
            {
                result.Add(text);
            }
        }

        return result;
    }

    internal static void ReleaseComObject(object value)
    {
        if (Marshal.IsComObject(value))
        {
            _ = Marshal.FinalReleaseComObject(value);
        }
    }

    internal static Task<T> RunOnStaThread<T>(Func<T> action)
    {
        TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "DiscImageStudio.IMAPI2",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
