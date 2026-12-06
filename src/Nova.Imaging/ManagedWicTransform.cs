using JetBrains.Annotations;

namespace Nova.Imaging;

/// <summary>
/// Deferred WIC bitmap-transform token (clipper, scaler, flip-rotator). Created empty by
/// <c>CreateBitmap*</c> and populated with an owning <see cref="ManagedWicBitmap"/> on
/// <c>Initialize</c>, matching WIC's two-step create/initialize contract.
/// </summary>
[PublicAPI]
public sealed class ManagedWicTransformSlot : IDisposable
{
    public ManagedWicBitmap? Bitmap { get; private set; }

    public void Initialize(ManagedWicBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        Bitmap?.Dispose();
        Bitmap = bitmap;
    }

    public void Dispose()
    {
        Bitmap?.Dispose();
        Bitmap = null;
    }
}

/// <summary>
/// Managed replacement for <c>IWICBitmapLock</c>. Exposes a pinned native buffer pointer and
/// stride to <c>WriteableBitmap</c>; disposing the lock syncs any written pixels back into
/// the owning <see cref="ManagedWicBitmap"/>'s <see cref="SixLabors.ImageSharp.Image{T}"/>.
/// </summary>
[PublicAPI]
public sealed class ManagedWicBitmapLock : IDisposable
{
    private readonly ManagedWicBitmap _owner;
    private bool _disposed;

    internal ManagedWicBitmapLock(ManagedWicBitmap owner, nint dataPointer, int stride, int bufferSize)
    {
        _owner = owner;
        DataPointer = dataPointer;
        Stride = stride;
        BufferSize = bufferSize;
    }

    public nint DataPointer { get; }

    public int Stride { get; }

    public int BufferSize { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _owner.SyncFromBackBuffer();
    }
}
