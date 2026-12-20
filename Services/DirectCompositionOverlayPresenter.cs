using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GameLocker.Services;

/// <summary>
/// 基于 Direct3D 11 + DXGI Composition SwapChain + DirectComposition 的零重定向 GPU 浮窗提交器：
/// 配合 WS_EX_NOREDIRECTIONBITMAP 使用，将已绘制好的 32bpp 预乘 BGRA 像素直接提交到
/// DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL / DXGI_ALPHA_MODE_PREMULTIPLIED 合成交换链，
/// 使监控条作为原生 GPU 合成层参与硬件 MPO 叠加，大幅改善现代无边框/FSO/DirectFlip 全屏游戏下的覆盖稳定性与零闪烁。
/// 遇到设备丢失（DXGI_ERROR_DEVICE_REMOVED / RESET）时自动重建，初始化失败则返回 null 供调用方回退 GDI 分层通道。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DirectCompositionOverlayPresenter : IDisposable
{
    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const int D3D_DRIVER_TYPE_WARP = 5;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;

    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
    private const uint DXGI_SCALING_STRETCH = 0;
    private const uint DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL = 3;
    private const uint DXGI_ALPHA_MODE_PREMULTIPLIED = 1;

    private const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    private const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    private const int DXGI_ERROR_DRIVER_INTERNAL_ERROR = unchecked((int)0x887A0020);
    private const int DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED = unchecked((int)0x88980800);

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_IDXGIFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IDCompositionDevice = new("C37EA93A-E7AA-450D-B16F-9746CB0407F3");

    // 经 Windows SDK 10.0.26100.0 头文件校验的 COM vtable 槽位索引
    private const int VtblRelease = 2;
    private const int VtblFactory2CreateSwapChainForComposition = 24;
    private const int VtblSwapChainPresent = 8;
    private const int VtblSwapChainGetBuffer = 9;
    private const int VtblSwapChainResizeBuffers = 13;
    private const int VtblDCompDeviceCommit = 3;
    private const int VtblDCompDeviceCreateTargetForHwnd = 6;
    private const int VtblDCompDeviceCreateVisual = 7;
    private const int VtblDCompTargetSetRoot = 3;
    private const int VtblDCompVisualSetContent = 15;
    private const int VtblD3DContextUpdateSubresource = 48;

    private readonly IntPtr _hwnd;
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _dxgiDevice;
    private IntPtr _dxgiFactory;
    private IntPtr _swapChain;
    private IntPtr _dcompDevice;
    private IntPtr _dcompTarget;
    private IntPtr _dcompVisual;
    private int _width;
    private int _height;
    private bool _isWarp;
    private bool _disposed;

    internal bool IsHardwareAccelerated => !_isWarp;

    private DirectCompositionOverlayPresenter(IntPtr hwnd)
    {
        _hwnd = hwnd;
    }

    internal static DirectCompositionOverlayPresenter? TryCreate(IntPtr hwnd, int width, int height)
    {
        if (hwnd == IntPtr.Zero) return null;
        var w = Math.Clamp(width, 4, 8192);
        var h = Math.Clamp(height, 4, 8192);
        var presenter = new DirectCompositionOverlayPresenter(hwnd);
        if (presenter.Initialize(w, h)) return presenter;
        presenter.Dispose();
        return null;
    }

    /// <summary>
    /// 将 32bpp 预乘 BGRA 像素缓冲区提交到 DirectComposition 交换链并立即 Commit。
    /// 返回 false 表示提交失败（上层可记录或回退）。
    /// </summary>
    internal bool Present(IntPtr bgraPremultipliedBits, int width, int height)
    {
        if (_disposed || bgraPremultipliedBits == IntPtr.Zero || width <= 0 || height <= 0)
            return false;

        if (PresentCore(bgraPremultipliedBits, width, height, out var hr))
            return true;

        // 显卡驱动重置、切全屏引发设备丢失时自动重建一次再提交
        if (IsDeviceLost(hr))
        {
            DebugLog.Write($"[监控浮窗] DirectComposition 设备丢失 (0x{hr:X8})，尝试自动重建");
            ReleaseResources();
            if (Initialize(width, height) && PresentCore(bgraPremultipliedBits, width, height, out _))
                return true;
        }
        return false;
    }

    private bool PresentCore(IntPtr bits, int width, int height, out int hr)
    {
        hr = 0;
        if (_swapChain == IntPtr.Zero || _d3dContext == IntPtr.Zero || _dcompDevice == IntPtr.Zero)
            return false;

        if (width != _width || height != _height)
        {
            hr = SwapChainResizeBuffers(_swapChain, 2, (uint)width, (uint)height, DXGI_FORMAT_B8G8R8A8_UNORM, 0);
            if (hr < 0) return false;
            _width = width;
            _height = height;
        }

        var iidTex = IID_ID3D11Texture2D;
        hr = SwapChainGetBuffer(_swapChain, 0, ref iidTex, out var backBuffer);
        if (hr < 0 || backBuffer == IntPtr.Zero) return false;

        try
        {
            var rowPitch = (uint)(width * 4);
            var depthPitch = (uint)(width * height * 4);
            ContextUpdateSubresource(_d3dContext, backBuffer, 0, IntPtr.Zero, bits, rowPitch, depthPitch);
        }
        finally
        {
            ReleaseCom(ref backBuffer);
        }

        hr = SwapChainPresent(_swapChain, 0, 0);
        if (hr < 0) return false;

        hr = DCompCommit(_dcompDevice);
        return hr >= 0;
    }

    private bool Initialize(int width, int height)
    {
        try
        {
            // 优先硬件设备以支持硬件 MPO 合成；无硬件适配器时退回 WARP 软渲染
            var hr = D3D11CreateDevice(
                IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, D3D11_SDK_VERSION,
                out _d3dDevice, out _, out _d3dContext);
            _isWarp = false;
            if (hr < 0 || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero)
            {
                hr = D3D11CreateDevice(
                    IntPtr.Zero, D3D_DRIVER_TYPE_WARP, IntPtr.Zero,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, D3D11_SDK_VERSION,
                    out _d3dDevice, out _, out _d3dContext);
                _isWarp = true;
                if (hr < 0 || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero)
                    return false;
            }

            var iidDxgiDev = IID_IDXGIDevice;
            hr = Marshal.QueryInterface(_d3dDevice, ref iidDxgiDev, out _dxgiDevice);
            if (hr < 0 || _dxgiDevice == IntPtr.Zero) return false;

            var iidFactory2 = IID_IDXGIFactory2;
            hr = CreateDXGIFactory2(0, ref iidFactory2, out _dxgiFactory);
            if (hr < 0 || _dxgiFactory == IntPtr.Zero) return false;

            var desc = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                Stereo = 0,
                SampleCount = 1,
                SampleQuality = 0,
                BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
                AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED,
                Flags = 0
            };
            hr = FactoryCreateSwapChainForComposition(_dxgiFactory, _dxgiDevice, ref desc, IntPtr.Zero, out _swapChain);
            if (hr < 0 || _swapChain == IntPtr.Zero) return false;

            var iidDComp = IID_IDCompositionDevice;
            hr = DCompositionCreateDevice(_dxgiDevice, ref iidDComp, out _dcompDevice);
            if (hr < 0 || _dcompDevice == IntPtr.Zero) return false;

            hr = DCompCreateTargetForHwnd(_dcompDevice, _hwnd, 1 /* topmost */, out _dcompTarget);
            if (hr < 0 || _dcompTarget == IntPtr.Zero)
            {
                if (hr == DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED)
                    DebugLog.Write("[监控浮窗] DirectComposition 目标已绑定，跳过重复创建");
                return false;
            }

            hr = DCompCreateVisual(_dcompDevice, out _dcompVisual);
            if (hr < 0 || _dcompVisual == IntPtr.Zero) return false;

            hr = DCompVisualSetContent(_dcompVisual, _swapChain);
            if (hr < 0) return false;

            hr = DCompTargetSetRoot(_dcompTarget, _dcompVisual);
            if (hr < 0) return false;

            hr = DCompCommit(_dcompDevice);
            if (hr < 0) return false;

            _width = width;
            _height = height;
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[监控浮窗] DirectComposition 初始化异常：" + ex.Message);
            return false;
        }
    }

    private static bool IsDeviceLost(int hr) =>
        hr == DXGI_ERROR_DEVICE_REMOVED
        || hr == DXGI_ERROR_DEVICE_RESET
        || hr == DXGI_ERROR_DRIVER_INTERNAL_ERROR;

    private void ReleaseResources()
    {
        if (_dcompTarget != IntPtr.Zero)
        {
            try { DCompTargetSetRoot(_dcompTarget, IntPtr.Zero); } catch { }
            if (_dcompDevice != IntPtr.Zero)
            {
                try { DCompCommit(_dcompDevice); } catch { }
            }
        }
        ReleaseCom(ref _dcompVisual);
        ReleaseCom(ref _dcompTarget);
        ReleaseCom(ref _dcompDevice);
        ReleaseCom(ref _swapChain);
        ReleaseCom(ref _dxgiFactory);
        ReleaseCom(ref _dxgiDevice);
        ReleaseCom(ref _d3dContext);
        ReleaseCom(ref _d3dDevice);
        _width = 0;
        _height = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseResources();
    }

    // ---- COM vtable 调用辅助 ----

    private static IntPtr GetVtblEntry(IntPtr comPtr, int slot)
    {
        var vtbl = Marshal.ReadIntPtr(comPtr);
        return Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
    }

    private static void ReleaseCom(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        var p = ptr;
        ptr = IntPtr.Zero;
        try
        {
            var fn = Marshal.GetDelegateForFunctionPointer<ComReleaseDelegate>(GetVtblEntry(p, VtblRelease));
            fn(p);
        }
        catch { }
    }

    private static int FactoryCreateSwapChainForComposition(
        IntPtr factory, IntPtr device, ref DXGI_SWAP_CHAIN_DESC1 desc, IntPtr restrictOutput, out IntPtr swapChain)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<CreateSwapChainForCompositionDelegate>(
            GetVtblEntry(factory, VtblFactory2CreateSwapChainForComposition));
        return fn(factory, device, ref desc, restrictOutput, out swapChain);
    }

    private static int SwapChainPresent(IntPtr swapChain, uint syncInterval, uint flags)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<SwapChainPresentDelegate>(
            GetVtblEntry(swapChain, VtblSwapChainPresent));
        return fn(swapChain, syncInterval, flags);
    }

    private static int SwapChainGetBuffer(IntPtr swapChain, uint buffer, ref Guid riid, out IntPtr surface)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<SwapChainGetBufferDelegate>(
            GetVtblEntry(swapChain, VtblSwapChainGetBuffer));
        return fn(swapChain, buffer, ref riid, out surface);
    }

    private static int SwapChainResizeBuffers(IntPtr swapChain, uint bufferCount, uint width, uint height, uint format, uint flags)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<SwapChainResizeBuffersDelegate>(
            GetVtblEntry(swapChain, VtblSwapChainResizeBuffers));
        return fn(swapChain, bufferCount, width, height, format, flags);
    }

    private static int DCompCommit(IntPtr device)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<DCompCommitDelegate>(
            GetVtblEntry(device, VtblDCompDeviceCommit));
        return fn(device);
    }

    private static int DCompCreateTargetForHwnd(IntPtr device, IntPtr hwnd, int topmost, out IntPtr target)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<DCompCreateTargetForHwndDelegate>(
            GetVtblEntry(device, VtblDCompDeviceCreateTargetForHwnd));
        return fn(device, hwnd, topmost, out target);
    }

    private static int DCompCreateVisual(IntPtr device, out IntPtr visual)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<DCompCreateVisualDelegate>(
            GetVtblEntry(device, VtblDCompDeviceCreateVisual));
        return fn(device, out visual);
    }

    private static int DCompTargetSetRoot(IntPtr target, IntPtr visual)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<DCompSetPointerDelegate>(
            GetVtblEntry(target, VtblDCompTargetSetRoot));
        return fn(target, visual);
    }

    private static int DCompVisualSetContent(IntPtr visual, IntPtr content)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<DCompSetPointerDelegate>(
            GetVtblEntry(visual, VtblDCompVisualSetContent));
        return fn(visual, content);
    }

    private static void ContextUpdateSubresource(
        IntPtr context, IntPtr dstResource, uint dstSubresource, IntPtr dstBox, IntPtr srcData, uint srcRowPitch, uint srcDepthPitch)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<UpdateSubresourceDelegate>(
            GetVtblEntry(context, VtblD3DContextUpdateSubresource));
        fn(context, dstResource, dstSubresource, dstBox, srcData, srcRowPitch, srcDepthPitch);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComReleaseDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateSwapChainForCompositionDelegate(
        IntPtr self, IntPtr device, ref DXGI_SWAP_CHAIN_DESC1 desc, IntPtr restrictOutput, out IntPtr swapChain);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SwapChainPresentDelegate(IntPtr self, uint syncInterval, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SwapChainGetBufferDelegate(IntPtr self, uint buffer, ref Guid riid, out IntPtr surface);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SwapChainResizeBuffersDelegate(
        IntPtr self, uint bufferCount, uint width, uint height, uint format, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DCompCommitDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DCompCreateTargetForHwndDelegate(IntPtr self, IntPtr hwnd, int topmost, out IntPtr target);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DCompCreateVisualDelegate(IntPtr self, out IntPtr visual);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DCompSetPointerDelegate(IntPtr self, IntPtr ptr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UpdateSubresourceDelegate(
        IntPtr self, IntPtr dstResource, uint dstSubresource, IntPtr dstBox, IntPtr srcData, uint srcRowPitch, uint srcDepthPitch);

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SWAP_CHAIN_DESC1
    {
        public uint Width;
        public uint Height;
        public uint Format;
        public int Stereo;
        public uint SampleCount;
        public uint SampleQuality;
        public uint BufferUsage;
        public uint BufferCount;
        public uint Scaling;
        public uint SwapEffect;
        public uint AlphaMode;
        public uint Flags;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        int[]? pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out int pFeatureLevel,
        out IntPtr ppImmediateContext);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory2(uint flags, ref Guid riid, out IntPtr ppFactory);

    [DllImport("dcomp.dll")]
    private static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr dcompositionDevice);
}
