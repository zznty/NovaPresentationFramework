namespace Nova.SystemTheme.Tests;

/// <summary>
/// Coverage for <see cref="WaitHandles"/>, the managed stand-in for kernel32
/// <c>WaitForMultipleObjectsEx</c> that WPF's
/// <c>ReaderWriterLockWrapper.NonPumpingSynchronizationContext</c> calls while it takes its
/// read/write lock. The shim must therefore block on the raw handles without ever being
/// routed back into itself through the thread's wait-notification context.
/// </summary>
public sealed class WaitHandlesTests
{
    /// <summary>
    /// The context <c>ReaderWriterLockWrapper</c> installs for the duration of a lock
    /// acquisition: it asks the CLR to forward blocking waits to <see cref="Wait"/>, which is
    /// the call site of <see cref="WaitHandles.WaitMultiple"/>.
    /// </summary>
    private sealed class NotifyingSynchronizationContext : SynchronizationContext
    {
        private readonly ManualResetEventSlim? _waitEntered;
        private int _depth;
        private int _waits;

        public NotifyingSynchronizationContext(ManualResetEventSlim? waitEntered = null)
        {
            _waitEntered = waitEntered;
            SetWaitNotificationRequired();
        }

        public int Waits => Volatile.Read(ref _waits);

        public override int Wait(IntPtr[] waitHandles, bool waitAll, int millisecondsTimeout)
        {
            _ = Interlocked.Increment(ref _waits);
            _waitEntered?.Set();
            int depth = Interlocked.Increment(ref _depth);
            try
            {
                return depth == 1
                    ? WaitHandles.WaitMultiple(waitHandles, waitAll, millisecondsTimeout)
                    : throw new InvalidOperationException($"WaitHandles.WaitMultiple re-entered the wait-notification context (depth {depth})");
            }
            finally
            {
                _ = Interlocked.Decrement(ref _depth);
            }
        }
    }

    [Fact]
    public void WaitOne_ForwardedToWaitMultiple_DoesNotReenterTheNotificationContext()
    {
        using var signal = new ManualResetEvent(true);
        var context = new NotifyingSynchronizationContext();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            // What the CLR does inside ReaderWriterLockWrapper: the thread blocks on a handle,
            // the wait is forwarded to the context, and the context calls the shim.
            Assert.True(signal.WaitOne(0));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal(1, context.Waits);

        // The shim owns neither the caller's handle nor its lifetime.
        _ = signal.Reset();
        _ = signal.Set();
        Assert.True(signal.WaitOne(0));
    }

    [Fact]
    public void WaitAll_ForwardedToWaitMultiple_DoesNotReenterTheNotificationContext()
    {
        using var first = new ManualResetEvent(true);
        using var second = new ManualResetEvent(true);
        using var unsignaled = new ManualResetEvent(false);
        var context = new NotifyingSynchronizationContext();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            Assert.True(WaitHandle.WaitAll([first, second], 0));
            Assert.False(WaitHandle.WaitAll([unsignaled], 0));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal(2, context.Waits);
    }

    [Fact]
    public void WaitMultiple_ReturnsWaitTimeoutWhenNothingSignaled()
    {
        using var signal = new ManualResetEvent(false);
        IntPtr handle = signal.SafeWaitHandle.DangerousGetHandle();
        Assert.Equal(WaitHandle.WaitTimeout, WaitHandles.WaitMultiple([handle], waitAll: false, millisecondsTimeout: 0));
        Assert.Equal(WaitHandle.WaitTimeout, WaitHandles.WaitMultiple([handle], waitAll: true, millisecondsTimeout: 0));
    }

    [Fact]
    public void WaitMultiple_ReturnsIndexOfSignaledHandle()
    {
        using var first = new ManualResetEvent(false);
        using var second = new ManualResetEvent(true);
        IntPtr[] handles = [first.SafeWaitHandle.DangerousGetHandle(), second.SafeWaitHandle.DangerousGetHandle()];
        Assert.Equal(1, WaitHandles.WaitMultiple(handles, waitAll: false, millisecondsTimeout: 0));
    }

    [Fact]
    public void WaitMultiple_WaitAny_ConsumesOnlyOneAutoResetHandle()
    {
        // Win32 parity: WaitAny hands back one auto-reset object per call, not all signaled ones.
        using var first = new AutoResetEvent(true);
        using var second = new AutoResetEvent(true);
        IntPtr[] handles = [first.SafeWaitHandle.DangerousGetHandle(), second.SafeWaitHandle.DangerousGetHandle()];
        int index = WaitHandles.WaitMultiple(handles, waitAll: false, millisecondsTimeout: 0);
        Assert.InRange(index, 0, 1);
        Assert.Equal(1 - index, WaitHandles.WaitMultiple(handles, waitAll: false, millisecondsTimeout: 0));
        Assert.Equal(WaitHandle.WaitTimeout, WaitHandles.WaitMultiple(handles, waitAll: false, millisecondsTimeout: 0));
    }

    [Fact]
    public void WaitMultiple_NoHandles_ReturnsWaitTimeout()
    {
        Assert.Equal(WaitHandle.WaitTimeout, WaitHandles.WaitMultiple([], waitAll: false, millisecondsTimeout: 0));
        Assert.Equal(WaitHandle.WaitTimeout, WaitHandles.WaitMultiple([], waitAll: true, millisecondsTimeout: 0));
    }

    [Fact]
    public void WaitMultiple_InfiniteTimeout_BlocksUntilSignaled()
    {
        using var signal = new ManualResetEvent(false);
        var signaler = new Thread(() =>
        {
            Thread.Sleep(150);
            _ = signal.Set();
        });

        signaler.Start();
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            int result = WaitHandles.WaitMultiple(
                [signal.SafeWaitHandle.DangerousGetHandle()],
                waitAll: false,
                millisecondsTimeout: Timeout.Infinite);
            stopwatch.Stop();
            Assert.Equal(0, result);
            Assert.True(stopwatch.ElapsedMilliseconds >= 50, $"the shim returned after {stopwatch.ElapsedMilliseconds}ms without blocking on the unsignaled handle");
        }
        finally
        {
            signaler.Join();
        }
    }

    [Fact]
    public void WaitMultiple_BlocksUntilHandleSignals()
    {
        using var signal = new ManualResetEvent(false);
        var signaler = new Thread(() =>
        {
            Thread.Sleep(150);
            _ = signal.Set();
        });

        var context = new NotifyingSynchronizationContext();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        long elapsed;
        try
        {
            signaler.Start();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            bool signaled = signal.WaitOne(10_000);
            stopwatch.Stop();
            elapsed = stopwatch.ElapsedMilliseconds;
            Assert.True(signaled);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            signaler.Join();
        }

        Assert.Equal(1, context.Waits);
        Assert.True(elapsed >= 50, $"the shim returned after {elapsed}ms without blocking on the unsignaled handle");
    }

    [Fact]
    public void ReaderWriterLockSlim_ContendedReadLock_DoesNotReenterThroughWaitNotificationContext()
    {
        // The shape the crash came in on: a game tick raises PropertyChanged, the weak event
        // manager takes its ReadLock (ReaderWriterLockWrapper installs the non-pumping context
        // and then blocks in ReaderWriterLockSlim), and the CLR forwards that blocking wait to
        // the context — which is WaitHandles.WaitMultiple.
        using var rwLock = new ReaderWriterLockSlim(LockRecursionPolicy.SupportsRecursion);
        using var writerHoldsLock = new ManualResetEvent(false);
        using var releaseWriter = new ManualResetEvent(false);
        using var readerStarted = new ManualResetEvent(false);
        var writer = new Thread(() =>
        {
            rwLock.EnterWriteLock();
            _ = writerHoldsLock.Set();
            _ = releaseWriter.WaitOne(10_000);
            rwLock.ExitWriteLock();
        });

        using var waitEntered = new ManualResetEventSlim(false);
        var context = new NotifyingSynchronizationContext(waitEntered);
        InvalidOperationException? readerFailure = null;
        var reader = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            _ = readerStarted.Set();
            try
            {
                rwLock.EnterReadLock();
                rwLock.ExitReadLock();
            }
            catch (InvalidOperationException exception)
            {
                readerFailure = exception;
            }
        });

        writer.Start();
        Assert.True(writerHoldsLock.WaitOne(10_000));
        reader.Start();
        Assert.True(readerStarted.WaitOne(10_000));
        Assert.True(waitEntered.Wait(10_000), "reader never entered SynchronizationContext.Wait while blocked on write lock");
        _ = releaseWriter.Set();

        Assert.True(reader.Join(10_000));
        Assert.True(writer.Join(10_000));
        Assert.Null(readerFailure);
        Assert.True(context.Waits >= 1, "the contended lock wait was not forwarded to the wait-notification context");
    }

    [Fact]
    public void WaitMultiple_TooManyHandles_Throws()
    {
        IntPtr[] handles = new IntPtr[WaitHandles.MaxHandles + 1];
        _ = Assert.Throws<NotSupportedException>(() => WaitHandles.WaitMultiple(handles, waitAll: false, millisecondsTimeout: 0));
    }
}
