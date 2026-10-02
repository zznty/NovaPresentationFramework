using JetBrains.Annotations;
using Microsoft.Win32.SafeHandles;

namespace Nova.SystemTheme;

/// <summary>
/// Managed replacement for kernel32 <c>WaitForMultipleObjectsEx</c> (bAlertable: false),
/// which WindowsBase's <c>NonPumpingSynchronizationContext</c> P/Invokes and which cannot
/// resolve on Linux. Semantics mirror the Windows call exactly: block until the handles are
/// signaled or the timeout elapses, never pump a message pipe and never notify a
/// synchronization context (the call site is the non-pumping context by design, so
/// re-entering it recurses without bound). If a future host needs message-pipe pumping
/// during a wait, add a pump hook here — do not hand-roll waits at the call sites.
/// </summary>
[PublicAPI]
public static class WaitHandles
{
    /// <summary>Maximum handles, matching the Win32 <c>MAXIMUM_WAIT_OBJECTS</c> limit.</summary>
    public const int MaxHandles = 64;

    /// <summary>
    /// Waits on raw OS wait handles the caller owns (never closed here).
    /// Returns the signaled index (WaitAny semantics) or 0 (WaitAll semantics) on success,
    /// <see cref="WaitHandle.WaitTimeout"/> (0x102) on timeout — the Win32 result values.
    /// </summary>
    public static int WaitMultiple(IntPtr[] handles, bool waitAll, int millisecondsTimeout)
    {
        ArgumentNullException.ThrowIfNull(handles);
        if (handles.Length > MaxHandles)
        {
            throw new NotSupportedException($"{nameof(WaitMultiple)} supports at most {MaxHandles} handles.");
        }

        if (handles.Length == 0)
        {
            return WaitHandle.WaitTimeout;
        }

        var wrappers = new RawWaitHandle[handles.Length];
        try
        {
            for (int i = 0; i < handles.Length; i++)
            {
                wrappers[i] = new RawWaitHandle(handles[i]);
            }

            // WaitHandle.WaitOne/WaitAny/WaitAll consult SynchronizationContext.Current and
            // forward to its Wait override when it requires wait notification. The caller of
            // this method is exactly such an override — WPF's ReaderWriterLockWrapper swaps in
            // NonPumpingSynchronizationContext for the duration of a lock acquisition and the
            // CLR then routes every wait on that thread here — so any wait performed while the
            // context is still installed re-enters this method and recurses until the stack
            // dies: WaitMultiple -> WaitOneNoCheck -> context.Wait -> WaitMultiple.
            // Swapping the context out for the duration reproduces the Win32 contract this shim
            // stands in for (WaitForMultipleObjectsEx neither pumps nor notifies) and lets the
            // CLR take its plain blocking kernel path.
            SynchronizationContext? context = SynchronizationContext.Current;
            if (context is not null)
            {
                SynchronizationContext.SetSynchronizationContext(null);
            }

            try
            {
                // Win32 result values: WaitAny returns the signaled index, WaitAll returns
                // WAIT_OBJECT_0 (0) — both return WAIT_TIMEOUT (WaitHandle.WaitTimeout).
                return waitAll
                    ? (WaitHandle.WaitAll(wrappers, millisecondsTimeout) ? 0 : WaitHandle.WaitTimeout)
                    : WaitHandle.WaitAny(wrappers, millisecondsTimeout);
            }
            finally
            {
                if (context is not null)
                {
                    SynchronizationContext.SetSynchronizationContext(context);
                }
            }
        }
        finally
        {
            foreach (var wrapper in wrappers)
            {
                wrapper?.Dispose();
            }
        }
    }
}

/// <summary>
/// <see cref="WaitHandle"/> over a raw OS handle the caller owns; disposal never closes the
/// underlying handle (SafeWaitHandle ownsHandle: false).
/// </summary>
[PublicAPI]
public sealed class RawWaitHandle : WaitHandle
{
    public RawWaitHandle(IntPtr handle)
    {
        SafeWaitHandle = new SafeWaitHandle(handle, false);
    }
}
