using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace NS2Pro.App.Services;

/// <summary>Owned by the serial screenshot worker. Only the D3D device survives a request.</summary>
internal sealed class WindowsFrameCapture : IDisposable
{
    private IDirect3DDevice? device;
    private bool disposed;

    // Warm up the device without opening a capture session or choosing a target.
    public void Prepare()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (device is not null) return;
        if (!GraphicsCaptureSession.IsSupported()) throw new InvalidOperationException("当前系统不支持屏幕捕获。");
        device = CreateDevice();
    }

    public async Task SavePngAsync(nint handle, bool monitor, Stream destination, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (handle == 0) throw new InvalidOperationException(monitor ? "没有可截图的显示器。" : "没有可截图的窗口。");
        if (!destination.CanWrite || !destination.CanSeek) throw new IOException("无法写入截图文件。");
        CheckTarget(handle, monitor);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try {
            Prepare();
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var bitmap = await CaptureAsync(device!, handle, monitor, timeout.Token).ConfigureAwait(false);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await EncodeAsync(bitmap, destination, timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
        } catch (OperationCanceledException) when (timeout.IsCancellationRequested) {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("截图超时，请确认游戏画面可见后重试。");
        } catch (Exception error) when (error is COMException or ArgumentException or InvalidCastException or UnauthorizedAccessException) {
            // A graphics driver reset can invalidate the cached device.
            ReleaseDevice();
            throw new InvalidOperationException("无法获取画面，请检查游戏显示模式或系统截图权限。", error);
        }
    }

    private static async Task EncodeAsync(SoftwareBitmap bitmap, Stream destination, CancellationToken token)
    {
        using var output = new BorrowedStream(destination).AsRandomAccessStream();
        var png = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(token).ConfigureAwait(false);
        png.SetSoftwareBitmap(bitmap);
        await png.FlushAsync().AsTask(token).ConfigureAwait(false);
    }

    private static async Task<SoftwareBitmap> CaptureAsync(IDirect3DDevice gpu, nint handle, bool monitor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        nint pointer;
        int result = monitor ? factory.CreateForMonitor(handle, in iid, out pointer)
                             : factory.CreateForWindow(handle, in iid, out pointer);
        GraphicsCaptureItem item;
        try {
            if (result < 0 || pointer == 0)
                throw new InvalidOperationException(monitor ? "无法截取该显示器，请检查显示器连接。" : "该窗口无法截图，请切回游戏后重试。",
                    Marshal.GetExceptionForHR(result));
            item = GraphicsCaptureItem.FromAbi(pointer);
        } finally { if (pointer != 0) Marshal.Release(pointer); }

        var size = item.Size;
        // A resize invalidates the pixels outside ContentSize. Retry with the same item
        // and a fresh buffer so a stale edge or clipped image is never written.
        for (int attempt = 0; attempt < 2; attempt++) {
            token.ThrowIfCancellationRequested();
            if (size.Width <= 0 || size.Height <= 0) throw new InvalidOperationException("画面不可见，请恢复窗口后重试。");
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(gpu,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void FrameArrived(Direct3D11CaptureFramePool sender, object args) => ready.TrySetResult(true);
            void Closed(GraphicsCaptureItem sender, object args) => ready.TrySetResult(false);
            item.Closed += Closed;
            pool.FrameArrived += FrameArrived;
            try {
                session.StartCapture();
                if (!await ready.Task.WaitAsync(token).ConfigureAwait(false))
                    throw new InvalidOperationException("截图目标已关闭。");
                CheckTarget(handle, monitor);
                using var frame = pool.TryGetNextFrame() ?? throw new InvalidOperationException("未收到画面，请重试。");
                var actual = frame.ContentSize;
                if (actual.Width == size.Width && actual.Height == size.Height)
                    return await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(token).ConfigureAwait(false);
                size = actual;
            } finally {
                pool.FrameArrived -= FrameArrived;
                item.Closed -= Closed;
            }
        }
        throw new InvalidOperationException("画面尺寸正在变化，请稍后再试。");
    }

    private static void CheckTarget(nint handle, bool monitor)
    {
        if (monitor) {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(handle, ref info)) throw new InvalidOperationException("显示器已断开，请重新选择。");
            return;
        }
        if (!IsWindowVisible(handle) || IsIconic(handle))
            throw new InvalidOperationException("窗口已关闭、隐藏或最小化，请恢复后重试。");
        if (GetWindowDisplayAffinity(handle, out var affinity) && affinity != 0)
            throw new InvalidOperationException("该窗口已限制截图。");
    }

    private static IDirect3DDevice CreateDevice()
    {
        const uint bgraSupport = 0x20, sdkVersion = 7;
        const int hardware = 1;
        nint d3d = 0, context = 0, dxgi = 0, winrt = 0;
        try {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, hardware, 0, bgraSupport, 0, 0,
                sdkVersion, out d3d, out _, out context));
            var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C"); // IDXGIDevice
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, in iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out winrt));
            return MarshalInterface<IDirect3DDevice>.FromAbi(winrt);
        } finally {
            if (winrt != 0) Marshal.Release(winrt);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (context != 0) Marshal.Release(context);
            if (d3d != 0) Marshal.Release(d3d);
        }
    }

    private void ReleaseDevice()
    {
        var current = device;
        device = null;
        current?.Dispose();
    }

    public void Dispose()
    {
        disposed = true;
        ReleaseDevice();
    }

    // Closing the WinRT adapter also closes its underlying stream. The caller still
    // needs that stream to persist the PNG, so expose a non-owning view of it.
    private sealed class BorrowedStream(Stream stream) : Stream
    {
        public override bool CanRead => stream.CanRead;
        public override bool CanWrite => stream.CanWrite;
        public override bool CanSeek => stream.CanSeek;
        public override long Length => stream.Length;
        public override long Position { get => stream.Position; set => stream.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => stream.Write(buffer, offset, count);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            stream.WriteAsync(buffer, offset, count, token);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) =>
            stream.WriteAsync(buffer, token);
        public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);
        public override void SetLength(long value) => stream.SetLength(value);
        public override void Flush() => stream.Flush();
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(nint window, in Guid iid, out nint item);
        [PreserveSig] int CreateForMonitor(nint monitor, in Guid iid, out nint item);
    }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
    // MONITORINFO consists of cbSize, two RECTs and dwFlags. Only validity matters here.
    [StructLayout(LayoutKind.Sequential, Size = 40)] private struct MonitorInfo { public int Size; }
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint levels, uint count, uint sdk, out nint device, out int level, out nint context);
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
}
