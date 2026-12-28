// 说明：本文件由 GameLocker.dll 反编译恢复（此前一次批量替换把它按错误编码重写过，
// 原注释无法还原）。行为与修复前构建出来的二进制一致；后续新增改动请照常写注释。
#pragma warning disable CS4014, CS8600, CS8602, CS8622
using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinRT;
using WinRT.GameLockerVtableClasses;
using WinRT.Interop;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;

namespace GameLocker;

public sealed partial class DockWindow : Window
{
	private struct RECT
	{
		public int Left;

		public int Top;

		public int Right;

		public int Bottom;
	}

	private sealed record DockSlot(LaunchItem Item, nint Window, bool Dynamic = false, bool Start = false,
		bool ExplorerGroup = false, string? WindowKey = null, int RunningPid = 0, nint RunningWindow = 0)
	{
		public string Key => WindowKey ?? Item.Target;
	}

	private static readonly string ExplorerTarget =
		Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

	private struct POINT
	{
		public int X;

		public int Y;
	}

	private const int SidePadding = 14;

	private const int ItemSpacing = 12;
	/// <summary>分隔线两侧额外让出的总宽度（DIP）：左右图标各多 5 DIP。</summary>
	private const int DividerExtra = 10;

	private const int VerticalPadding = 6;

	private int _sidePadding = 14;
	/// <summary>分隔条放在哪个槽位之后（开始=0，所有小组件紧随其后）。</summary>
	private int _dividerAfter = -1;

	private const double WindowCornerRadius = 8.0;

	private int _iconSize = 48;

	private int _barHeight = 72;

	private int _itemCount;

	private readonly List<DockSlot> _slots = new List<DockSlot>();

	private const string OverflowTarget = "@dock-overflow";

	internal int AvailableWidth { get; set; } = int.MaxValue;

	private int _slotCapacity;
	private int _slotGeneration;
	private readonly List<DockSlot> _overflowFixed = [];
	private List<AppWindow> _overflowRunning = [];

	private bool _windowPreview;

	private bool _folderExpand = true;
	private DockSlot? _pendingFolder;
	private CancellationTokenSource? _folderLoad;

	private int _arcAngle = 90;

	private int _hoverIndex = -1;

	/// <summary>预览卡片是否由手柄 Y / 触摸长按固定显示（鼠标移开也不收起，B / 再按 Y / 点击别处收起）。</summary>
	private bool _previewPinned;

	/// <summary>固定预览对应的格子下标（-1=没有固定预览）。</summary>
	private int _previewIndex = -1;

	private CancellationTokenSource? _previewCts;

	private int _magnifyIndex = -1;

	private bool _magnify = true;

	private bool _showRunning = true;

	private int _indicatorStyle = 1;

	private int _indicatorSize = 5;

	private const int IndicatorGap = 1;

	private int _indicatorExtra;

	private Color _indicatorColor = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);

	private bool _pressFeedback = true;

	private string _iconPlateColor = "#14FFFFFF";

	private string _startLogoColor = "#4CC2FF";

	private const string StartTarget = "@start";

	private const int VK_LWIN = 91;

	private const uint KEYEVENTF_KEYUP = 2u;


	/// <summary>内容排版/窗口尺寸用的缩放；只在 UI 线程写，钩子线程只读（x64 上 double 读写是原子的）。</summary>
	private double _scale = 1.0;

	private bool _autoHide;
	private bool _visible;
	private int _visibilityGeneration;

	private DispatcherTimer? _watchTimer;

	private bool _dockCompAnimating;
	private int _dockCompSeq;
	private Microsoft.UI.Composition.CompositionScopedBatch? _dockCompBatch;

	private readonly List<(string Target, string Key, FrameworkElement Dot)> _indicators = new();

	private List<AppWindow> _lastWindows = new List<AppWindow>();

	private Dictionary<int, (int Parent, string Name)> _processTree = new Dictionary<int, (int, string)>();

	private readonly Dictionary<string, DateTime> _appMissingSince = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

	private readonly List<string> _dynamicOrder = new List<string>();

	private readonly Dictionary<string, DateTime> _indicatorOffSince = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, DateTime> _indicatorForcedUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

	private int _staticSlotCount = 1;

	private HashSet<string> _knownExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private HashSet<string> _knownFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private HashSet<string> _trayRunning = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private DateTime _lastTrayCheck;

	private DispatcherTimer? _scanTimer;

	private bool _rebuilding;

	private bool _rebuildPending;

	private bool _scanning;

	private long _fastScanUntil;

	private static readonly TimeSpan ScanInterval = TimeSpan.FromMilliseconds(750);

	private static readonly TimeSpan FastScanInterval = TimeSpan.FromMilliseconds(120.0);

	private static readonly TimeSpan FastScanWindow = TimeSpan.FromSeconds(6.0);

	private const int WindowChangeScanMs = 1350;

	private static readonly TimeSpan IndicatorHold = TimeSpan.FromSeconds(1.0);

	private static readonly TimeSpan RunningAppHold = TimeSpan.FromSeconds(1.0);

	public const int RevealDip = 6;

	private int _x;

	private int _y;

	private int _w;

	private int _h;

	private static readonly HashSet<string> ShellProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"ApplicationFrameHost", "TextInputHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "Widgets", "WidgetService", "LockApp", "steamwebhelper",
		"GameBar", "GameBarFTServer", "XboxGameBarWidgets", "PhoneExperienceHost"
	};

	private static readonly HashSet<string> NonIdentityAncestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"explorer", "svchost", "services", "wininit", "winlogon", "userinit", "sihost", "taskhostw", "RuntimeBroker", "dllhost",
		"conhost", "ApplicationFrameHost", "cmd", "powershell", "pwsh", "WindowsTerminal", "wscript", "cscript", "OpenConsole"
	};

	private const int IconCacheLimit = 96;
	private const double IconContentScale = 0.56;
	private const float IconHoverScale = 1.18f;
	private static readonly Dictionary<string, DockIconEntry> IconCache = new(StringComparer.OrdinalIgnoreCase);
	private static long _iconUse;

	private readonly record struct DockIconEntry(BitmapImage Image, DateTime LastWriteUtc, long Length, long LastUse);

	private int _pressIndex = -1;

	private int _pressScreenX;

	/// <summary>按下时的手指/鼠标 Y：纯竖直拖动（往底栏外甩）也要算"拖拽"，否则拖不出去。</summary>
	private int _pressScreenY;

	private bool _dragging;

	private int _dragTarget = -1;

	private FrameworkElement? _pressVisual;

	private DockSlot? _pressSlot;

	private DispatcherQueueTimer? _holdTimer;
	private bool _touchPress;
	private bool _holdHandled;

	/// <summary>手柄当前选中的格子（-1=没有选中）；鼠标/触摸一动就清掉，避免两种光标同时存在。</summary>
	private int _padIndex = -1;

	/// <summary>底栏选中用和主页一样的光环（蓝色）</summary>
	private GameLocker.Services.SelectionGlow? _glow;

	/// <summary>正在画选中框的图标底盘（Grid；开始格是根节点，其余格是外层 Grid 的第一个子节点）。</summary>
	private Grid? _padRing;

	/// <summary>手柄选中的外发光圈（浮在图标底盘上，重置时一并移除）。</summary>
	private Border? _padHalo;

	/// <summary>强调色（跟随深/浅主题），用于手柄选中圈。</summary>
	private Color _accentColor = Color.FromArgb(byte.MaxValue, 76, 194, 255);

	private const int DragThreshold = 8;
	internal const int HoldMilliseconds = 550;

	private DispatcherQueue? _dispatcher;

	private const int GWL_STYLE = -16;

	private const int GWL_EXSTYLE = -20;

	private const long WS_CAPTION = 12582912L;

	private const long WS_THICKFRAME = 262144L;

	private const long WS_MINIMIZEBOX = 131072L;

	private const long WS_MAXIMIZEBOX = 65536L;

	private const long WS_SYSMENU = 524288L;

	private const long WS_POPUP = 2147483648L;

	private const long WS_EX_TOOLWINDOW = 128L;

	private const long WS_EX_NOACTIVATE = 134217728L;

	private const uint SWP_NOSIZE = 1u;

	private const uint SWP_NOMOVE = 2u;

	private const uint SWP_NOZORDER = 4u;

	private const uint SWP_NOACTIVATE = 16u;

	private const uint SWP_FRAMECHANGED = 32u;

	private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

	private const int DWMWCP_ROUND = 2;

	private const uint SWP_SHOWWINDOW = 0x0040;

	private const uint SWP_HIDEWINDOW = 0x0080;

	private static readonly nint HWND_TOPMOST = new IntPtr(-1);

	public Action? LayoutInvalidated { get; set; }

	public bool AutoHide
	{
		get
		{
			return _autoHide;
		}
		set
		{
			// 「自动隐藏」开关优先级最高：用户关掉之后，开始菜单绑定、退出游戏、
			// 跟随启动器收起这些来源都不能再把底栏收起来（否则开关看起来是关的，底栏照样消失）。
			value = value && SettingsService.Current.DockAutoHide;
			_autoHide = value;
			if (value)
			{
				SetCollapsed(collapsed: true);
			}
			else
			{
				SetCollapsed(collapsed: false);
			}
			UpdateWatch();
		}
	}

	public bool IsCollapsed { get; private set; }

	public Action? CollapsedChanged { get; set; }

	/// <summary>把自动隐藏收起的底栏亮出来（手柄呼出组合键用）。已经展开时无副作用。</summary>
	public void Reveal()
	{
		if (IsCollapsed)
		{
			SetCollapsed(collapsed: false);
		}
		// 底栏是 NOACTIVATE 置顶浮层，重申一次置顶把它提到最上面
		SetWindowPos(Hwnd, HWND_TOPMOST, 0, 0, 0, 0,
			SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
	}

	/// <summary>收起底栏（游戏内手势下滑隐藏用）。</summary>
	public void Collapse() => SetCollapsed(collapsed: true);

	/// <summary>底栏被彻底隐藏后触发（宿主据此复位"游戏内已呼出"等状态）。</summary>
	public Action? HiddenCompletely { get; set; }

	/// <summary>
	/// 彻底隐藏底栏（游戏内收起用）：直接隐藏窗口，不在屏幕下方保留那条触发边条，
	/// 下次只能通过映射的呼出组合键重新叫出来。
	/// </summary>
	public void HideCompletely()
	{
		_hoverIndex = -1;
		CancelPress();
		HidePreview();
		ClearGamepadSelection();
		IsCollapsed = true;   // 记下收起状态，下次 Reveal 时重新展开
		SetVisible(false);
		HiddenCompletely?.Invoke();
	}

	public nint Hwnd => WindowNative.GetWindowHandle(this);

	/// <summary>当前格子数（含最左侧「开始」格）；底栏宽度就按它推出来。</summary>
	public int ItemCount => _itemCount;

	public double Scale
	{
		get
		{
			// 只读缓存值：这个属性会在全局鼠标钩子线程里被调用（命中计算），
			// 绝不能直接碰 Root/XamlRoot —— WinUI 对象有线程亲和性，跨线程访问会抛异常，
			// 异常会从钩子回调里冒出去把钩子线程打死，表现为底栏从此悬停、点击全都没反应。
			// 缓存由 UI 线程在 <see cref="RefreshScale"/> 里刷新。
			double num = _scale;
			if (!(num > 0.0))
			{
				return 1.0;
			}
			return num;
		}
	}

	/// <summary>
	/// 在 UI 线程刷新缩放：优先取 XAML 实际栅格化比例（窗口尺寸必须和内容排版比例一致），
	/// 拿不到再退回窗口 DPI。只允许 UI 线程调用。
	/// </summary>
	private void RefreshScale()
	{
		double num = (object)Root != null && Root.XamlRoot != null ? Root.XamlRoot.RasterizationScale : 0.0;
		if (!(num > 0.0))
		{
			num = (double)GetDpiForWindow(Hwnd) / 96.0;
		}
		if (!(num > 0.0))
		{
			num = 1.0;
		}
		_scale = num;
	}

	public int PreferredWidth
	{
		get
		{
			int num = _sidePadding * 2 + _itemCount * _iconSize + Math.Max(0, _itemCount - 1) * ItemSpacing
				+ (_dividerAfter >= 0 && _itemCount > _dividerAfter + 1 ? DividerExtra : 0);
			if (_itemCount == 0)
			{
				num = 200;
			}
			return (int)Math.Round((double)num * Scale);
		}
	}

	public int PreferredHeight => (int)Math.Round((double)_barHeight * Scale);

	public DockWindow()
	{
		InitializeComponent();
		// 选中特效与主页一致：多层光晕；底栏用蓝色，别用白色
		_glow = GameLocker.Services.SelectionGlow.Attach(Root,
			GameLocker.Services.SelectionGlow.GlowProfile.Tight,
			Windows.UI.Color.FromArgb(0xFF, 0x5A, 0xA9, 0xFF),
			clipToScrollHost: false);
		base.Title = "Game Locker Dock";
		ApplyChrome();
		RefreshScale();
		_dispatcher = DispatcherQueue.GetForCurrentThread();
		DockNativeTouch.Attach(Hwnd);
		DockNativeTouch.AttachXaml(Root, Hwnd);
		HookDrop();
		Root.PointerEntered += delegate
		{
			if (IsCollapsed)
			{
				SetCollapsed(collapsed: false);
			}
		};
		UIElement content = base.Content;
		FrameworkElement root = content as FrameworkElement;
		if ((object)root == null)
		{
			return;
		}
		root.Loaded += delegate
		{
			DockNativeTouch.Attach(Hwnd);
			if (root.XamlRoot is { } xamlRoot)
			{
				xamlRoot.Changed -= OnRootScaleChanged;
				xamlRoot.Changed += OnRootScaleChanged;
			}
			RefreshLayoutScale();
		};
	}

	private void OnRootScaleChanged(XamlRoot sender, XamlRootChangedEventArgs args) => RefreshLayoutScale();

	private void RefreshLayoutScale()
	{
		var previous = Scale;
		RefreshScale();
		if (Math.Abs(Scale - previous) >= 0.01)
			_dispatcher?.TryEnqueue(() => LayoutInvalidated?.Invoke());
	}

	public void MoveTo(int x, int y, int width, int height)
	{
		StopSlide();
		ApplyMove(x, y, width, height);
	}

	/// <summary>带轻快滑入/滑出动画的移动，仅用于自动隐藏的收起/呼出。
	/// 呼出时统一采用单次落位 + DWM GPU 合成线程平移动画，零逐帧 SetWindowPos，桌面与游戏内均流畅。</summary>
	public void MoveToAnimated(int x, int y, int width, int height)
	{
		// 首次显示和尺寸变化先直接落位，只有可见底栏的收起、展开才动画。
		if (!_visible || !_autoHide || x != _x || width != _w || height != _h || Math.Abs(y - _y) < 2)
		{
			MoveTo(x, y, width, height);
			return;
		}
		var slidingIn = y < _y;
		if (slidingIn)
		{
			MoveTo(x, y, width, height);
			PlayDockCompositionSlideIn();
			return;
		}
		PlayDockCompositionSlideOut(() =>
		{
			StopSlide();
			ApplyMove(x, y, width, height);
		});
	}

	private void PlayDockCompositionSlideIn()
	{
		StopSlide();
		try
		{
			Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(Root, true);
			var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Root);
			var compositor = visual.Compositor;
			var easeOut = compositor.CreateCubicBezierEasingFunction(
				new System.Numerics.Vector2(0.16f, 1.0f),
				new System.Numerics.Vector2(0.30f, 1.0f));
			visual.StopAnimation("Translation");
			visual.StopAnimation("Opacity");
			var slide = compositor.CreateVector3KeyFrameAnimation();
			slide.Duration = TimeSpan.FromMilliseconds(140);
			slide.InsertKeyFrame(0f, new System.Numerics.Vector3(0f, 24f, 0f));
			slide.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, easeOut);
			var fade = compositor.CreateScalarKeyFrameAnimation();
			fade.Duration = TimeSpan.FromMilliseconds(110);
			fade.InsertKeyFrame(0f, 0.25f);
			fade.InsertKeyFrame(1f, 1f, easeOut);
			visual.StartAnimation("Translation", slide);
			visual.StartAnimation("Opacity", fade);
			_dockCompAnimating = true;
		}
		catch { }
	}

	private void PlayDockCompositionSlideOut(Action done)
	{
		StopSlide();
		var seq = ++_dockCompSeq;
		try
		{
			Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(Root, true);
			var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Root);
			var compositor = visual.Compositor;
			var easeIn = compositor.CreateCubicBezierEasingFunction(
				new System.Numerics.Vector2(0.40f, 0.0f),
				new System.Numerics.Vector2(1.0f, 1.0f));
			var slide = compositor.CreateVector3KeyFrameAnimation();
			slide.Duration = TimeSpan.FromMilliseconds(115);
			slide.InsertKeyFrame(0f, System.Numerics.Vector3.Zero);
			slide.InsertKeyFrame(1f, new System.Numerics.Vector3(0f, 24f, 0f), easeIn);
			var fade = compositor.CreateScalarKeyFrameAnimation();
			fade.Duration = TimeSpan.FromMilliseconds(105);
			fade.InsertKeyFrame(0f, 1f);
			fade.InsertKeyFrame(1f, 0f, easeIn);

			var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
			visual.StartAnimation("Translation", slide);
			visual.StartAnimation("Opacity", fade);
			batch.End();
			_dockCompBatch = batch;
			_dockCompAnimating = true;
			batch.Completed += (_, _) => _dispatcher?.TryEnqueue(() =>
			{
				if (seq != _dockCompSeq) return;
				done();
			});
		}
		catch
		{
			done();
		}
	}

	private void StopSlide()
	{
		++_dockCompSeq;
		_dockCompBatch = null;
		if (!_dockCompAnimating) return;
		_dockCompAnimating = false;
		try
		{
			var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Root);
			visual.StopAnimation("Translation");
			visual.StopAnimation("Opacity");
			visual.Properties.InsertVector3("Translation", System.Numerics.Vector3.Zero);
			visual.Opacity = 1f;
		}
		catch { }
	}

	private void ApplyMove(int x, int y, int width, int height)
	{
		if (!SetWindowPos(Hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE)) return;
		bool flag = width != _w || height != _h;
		_x = x;
		_y = y;
		_w = width;
		_h = height;
		if (flag)
		{
			DebugLog.Write($"[底栏] 尺寸变化：{width}x{height}（图标 {_itemCount} 个，缩放 {Scale:0.##}）");
		}
	}

	public void SetVisible(bool visible)
	{
		if (visible && (_w <= 0 || _h <= 0)) return;
		// 只切换显隐，保留刚算好的窗口位置和尺寸。
		SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
			| (visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW));
		if (_visible != visible)
		{
			_visible = visible;
			_visibilityGeneration++;
			if (visible) DockWindowSnapshot.Subscribe(OnWindowChanged);
			else DockWindowSnapshot.Unsubscribe(OnWindowChanged);
		}
		UpdateWatch();
		if (!visible)
		{
			StopSlide();
			CancelFolderLoad();
			DockPopupWindow.HideFolderForDock(Hwnd);
			CancelPress();
			_hoverIndex = -1;
			HidePreview();
			if (_magnifyIndex != -1)
			{
				UpdateMagnify(-1);
			}
		}
		if (visible)
		{
			StartScanWatch();
		}
		else
		{
			_scanTimer?.Stop();
			_fastScanUntil = 0;
		}
	}

	public async Task ApplySettingsAsync()
	{
		AppSettings current = SettingsService.Current;
		RefreshScale();
		ApplyTheme(DockThemes.Get(current.DockTheme));
		_iconSize = Math.Clamp(current.DockIconSize, AppSettings.DockIconMin, AppSettings.DockIconMax);
		_magnify = current.DockMagnify;
		_showRunning = current.DockShowRunning;
		_indicatorStyle = (current.DockShowRunning ? Math.Clamp(current.DockIndicatorStyle, 0, 2) : 0);
		_indicatorSize = Math.Clamp(current.DockIndicatorSize, 3, 16);
		_indicatorExtra = AppSettings.DockIndicatorExtra(_showRunning, _indicatorStyle, _indicatorSize);
		_barHeight = AppSettings.DockBarHeight(_iconSize, _indicatorExtra);
		_sidePadding = 14 + (int)Math.Ceiling((double)_iconSize * 0.17999999999999994 / 2.0);
		_indicatorColor = ParseColor(current.DockIndicatorColor);
		_pressFeedback = current.DockPressFeedback;
		_windowPreview = current.DockWindowPreview;
		_folderExpand = current.DockFolderExpand;
		_arcAngle = Math.Clamp(current.DockArcAngle, 0, 180);
		Bar.CornerRadius = new CornerRadius(8.0);
		// 上边多留 3 DIP、下边收 1 DIP：条顶抬高一点，图标略下沉，底部不再显厚
		ItemsPanel.Margin = new Thickness(_sidePadding, 6.0, _sidePadding, 2.0);
		await RebuildAsync();
	}

	private void ApplyTheme(DockTheme theme)
	{
		Root.RequestedTheme = (theme.Light ? ElementTheme.Light : ElementTheme.Dark);
		_iconPlateColor = theme.IconPlate;
		_startLogoColor = (theme.Light ? "#0078D4" : "#4CC2FF");
		_accentColor = ParseColor(_startLogoColor);
		byte lineR = (byte)(theme.Light ? 0 : 255);
		byte lineG = (byte)(theme.Light ? 0 : 255);
		byte lineB = (byte)(theme.Light ? 0 : 255);
		GroupDivider.Background = new LinearGradientBrush
		{
			StartPoint = new Point(0.5, 0),
			EndPoint = new Point(0.5, 1),
			GradientStops = new GradientStopCollection
			{
				new GradientStop { Color = Color.FromArgb(0, lineR, lineG, lineB), Offset = 0 },
				new GradientStop { Color = Color.FromArgb(0x66, lineR, lineG, lineB), Offset = 0.5 },
				new GradientStop { Color = Color.FromArgb(0, lineR, lineG, lineB), Offset = 1 }
			}
		};
		if (string.IsNullOrEmpty(theme.Bar2))
		{
			Bar.Background = new SolidColorBrush(ParseColor(theme.Bar));
		}
		else
		{
			Bar.Background = new LinearGradientBrush
			{
				StartPoint = new Point(0f, 0f),
				EndPoint = new Point(1f, 1f),
				GradientStops = 
				{
					new GradientStop
					{
						Color = ParseColor(theme.Bar),
						Offset = 0.0
					},
					new GradientStop
					{
						Color = ParseColor(theme.Bar2),
						Offset = 1.0
					}
				}
			};
		}
		Bar.BorderBrush = null;
		Bar.BorderThickness = new Thickness(0.0);
		Color color = ParseColor(theme.Highlight);
		Sheen.Background = new LinearGradientBrush
		{
			StartPoint = new Point(0.5, 0.0),
			EndPoint = new Point(0.5, 1.0),
			GradientStops = 
			{
				new GradientStop
				{
					Color = color,
					Offset = 0.0
				},
				new GradientStop
				{
					Color = Color.FromArgb(0, color.R, color.G, color.B),
					Offset = 0.22
				},
				new GradientStop
				{
					Color = Color.FromArgb(0, 0, 0, 0),
					Offset = 0.78
				},
				new GradientStop
				{
					Color = Color.FromArgb(20, 0, 0, 0),
					Offset = 1.0
				}
			}
		};
	}

	private static Color ParseColor(string hex)
	{
		try
		{
			string text = hex.TrimStart('#');
			return text.Length switch
			{
				6 => Color.FromArgb(byte.MaxValue, Convert.ToByte(text.Substring(0, 2), 16), Convert.ToByte(text.Substring(2, 2), 16), Convert.ToByte(text.Substring(4, 2), 16)), 
				8 => Color.FromArgb(Convert.ToByte(text.Substring(0, 2), 16), Convert.ToByte(text.Substring(2, 2), 16), Convert.ToByte(text.Substring(4, 2), 16), Convert.ToByte(text.Substring(6, 2), 16)), 
				_ => Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue), 
			};
		}
		catch
		{
		}
		return Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
	}

	private static bool IsDockItem(LaunchItem item)
	{
		if (item.DockHidden || !item.LauncherHidden || string.IsNullOrWhiteSpace(item.Target))
		{
			return false;
		}
		if (item.Kind == LaunchKind.Group)
		{
			return item.Members.Count > 0;
		}
		// 只有从底栏入口加入并标记为 LauncherHidden 的项目才属于底栏。
		if (item.Kind == LaunchKind.Widget)
		{
			return true;
		}
		LaunchKind kind = item.Kind;
		return (uint)kind <= 2u;
	}

	private void AddKnownDockIdentity(LaunchItem item)
	{
		if (item.Kind is not (LaunchKind.App or LaunchKind.Tray)) return;
		if (IsExplorerLauncher(item)) _knownExes.Add("explorer");
		var appId = AppWindows.AppIdOfTarget(item.Target);
		if (appId.Length > 0) _knownFamilies.Add(AppWindows.PackageFamilyOfAppId(appId));
		var target = item.Target;
		if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
			target = DropImportService.ResolveShortcutTarget(target) ?? "";
		if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
		_knownExes.Add(Path.IsPathFullyQualified(target) ? target : Path.GetFileNameWithoutExtension(target));
	}

	private static bool IsExplorerLauncher(LaunchItem item) => item.Kind == LaunchKind.App
		&& AppWindows.ProcessNameOf(item.Target).Equals("explorer", StringComparison.OrdinalIgnoreCase);

	private int MeasureSlotCapacity()
	{
		// 保守预留分隔线宽度，确保命中区与绘制都落在显示器内。
		var available = AvailableWidth / Scale - 2 * _sidePadding - DividerExtra;
		return Math.Max(2, (int)((available + ItemSpacing) / (_iconSize + ItemSpacing)));
	}

	private List<AppWindow> RunningDockApps(List<AppWindow> windows)
	{
		var apps = new Dictionary<string, AppWindow>(StringComparer.OrdinalIgnoreCase);
		foreach (var raw in windows)
		{
			var window = AppWindows.DockIdentityOf(raw);
			if (window.ExeName.Length == 0 || ShellProcesses.Contains(window.ExeName)
				|| _knownExes.Contains(window.ExePath) || _knownExes.Contains(window.ExeName)
				|| _knownFamilies.Contains(AppWindows.PackageFamilyOfAppId(window.AppId))) continue;
			if (AppWindows.IsExplorerApp(window) && !AppWindows.IsExplorerWindow(window.Handle, window.Pid)) continue;
			apps.TryAdd(KeyOf(window), window);
		}

		_dynamicOrder.RemoveAll(key => !apps.ContainsKey(key) && IndexOfDynamicSlot(key) < 0);
		foreach (var key in apps.Keys)
			if (!_dynamicOrder.Contains(key, StringComparer.OrdinalIgnoreCase)) _dynamicOrder.Add(key);
		return _dynamicOrder.Where(apps.ContainsKey).Select(key => apps[key]).ToList();
	}

	internal Task RefreshItemsAsync() => RebuildAsync();

	private async Task RebuildAsync()
	{
		if (_rebuilding)
		{
			_rebuildPending = true;
			return;
		}
		_rebuilding = true;
		try
		{
			await RebuildCoreAsync();
		}
		finally
		{
			_rebuilding = false;
			if (_rebuildPending)
			{
				_rebuildPending = false;
				await RebuildAsync();
			}
		}
		// 格子数变了窗口宽度也要跟着变：重建完成后再通知宿主摆位。
		// 不能在重建开始/中途通知——那时 _itemCount 还是 0，宿主会按最小宽度摆，
		// 图标就会被挤在窄条里（新增条目走 ReapplyLayoutAsync 的 30ms 延时也常常早于重建结束）。
		LayoutInvalidated?.Invoke();
	}

	private async Task RebuildCoreAsync()
	{
		_slotGeneration++;
		CancelFolderLoad();
		DockPopupWindow.HideFolderForDock(Hwnd);
		CancelPress();
		_hoverIndex = -1;
		HidePreview();
		ItemsPanel.Children.Clear();
		_itemCount = 0;
		_slots.Clear();
		_magnifyIndex = -1;
		_padRing = null;
		_padIndex = -1;
		_indicators.Clear();
		_indicatorOffSince.Clear();
		_appMissingSince.Clear();
		List<LaunchItem> source;
		try
		{
			source = ConfigService.Load();
		}
		catch
		{
			source = new List<LaunchItem>();
		}
		// 开始 + 底栏小组件 是第一组；其它应用/网址/文件夹/分组 是第二组，中间画一条分组线。
		// 小组件始终紧跟在开始后面，不跟随 items.json 里的原始顺序。
		var dockItems = source.Where(IsDockItem).ToList();
		var widgets = dockItems.Where(item => item.Kind == LaunchKind.Widget).Take(5);
		var apps = dockItems.Where(item => item.Kind != LaunchKind.Widget);
		var fixedSlots = widgets.Concat(apps)
			.Select(item => new DockSlot(item, IntPtr.Zero, ExplorerGroup: IsExplorerLauncher(item))).ToList();
		var trayEntries = TrayAppService.Snapshot().Where(entry => entry.Running).Select(entry => entry.Entry).ToList();
		_trayRunning = new HashSet<string>(trayEntries.Select(entry => entry.ExePath), StringComparer.OrdinalIgnoreCase);
		_knownExes.Clear();
		_knownFamilies.Clear();
		_overflowFixed.Clear();
		_slotCapacity = MeasureSlotCapacity();

		_slots.Add(new DockSlot(new LaunchItem { Name = "开始", Target = StartTarget }, IntPtr.Zero, Start: true));
		ItemsPanel.Children.Add(CreateStartSlot());
		_itemCount = _slots.Count;
		foreach (var entry in trayEntries)
		{
			var item = new LaunchItem
			{
				Kind = LaunchKind.Tray,
				Name = string.IsNullOrWhiteSpace(entry.DisplayName) ? Path.GetFileNameWithoutExtension(entry.ExePath) : entry.DisplayName,
				Target = entry.ExePath
			};
			fixedSlots.Add(new DockSlot(item, TrayAppService.WindowOf(entry)));
		}
		// 留一个槽位给运行中的应用或“更多应用”入口。
		int directFixedCount = Math.Min(fixedSlots.Count, _slotCapacity - 2);
		foreach (var slot in fixedSlots)
		{
			AddKnownDockIdentity(slot.Item);
			if (_slots.Count - 1 < directFixedCount)
				await AddSlotAsync(slot, _slotGeneration);
			else
				_overflowFixed.Add(slot);
		}
		_dividerAfter = _slots.Count(slot => slot.Item.Kind == LaunchKind.Widget);
		_staticSlotCount = _slots.Count;
		(_lastWindows, _processTree) = await DockWindowSnapshot.ReadAsync(_indicatorStyle > 0 && _indicators.Count > 0);
		await SyncDynamicSlotsAsync(_lastWindows);
		UpdateIndicators(_lastWindows);
		UpdateGroupDivider();
	}

	/// <summary>分隔条摆到"开始 + 小组件"最后一格与其它应用第一格之间的缝隙中。</summary>
	private void UpdateGroupDivider()
	{
		// 先清掉上一次加在相邻图标上的额外间距
		foreach (var child in ItemsPanel.Children)
			if (child is FrameworkElement element) element.Margin = new Thickness(0);

		if (_dividerAfter < 0 || _dividerAfter + 1 >= _slots.Count || _itemCount <= 1)
		{
			GroupDivider.Visibility = Visibility.Collapsed;
			return;
		}

		int last = _dividerAfter;
		int first = last + 1;
		if (last < ItemsPanel.Children.Count && ItemsPanel.Children[last] is FrameworkElement left)
			left.Margin = new Thickness(0, 0, DividerExtra / 2.0, 0);
		if (first < ItemsPanel.Children.Count && ItemsPanel.Children[first] is FrameworkElement right)
			right.Margin = new Thickness(DividerExtra / 2.0, 0, 0, 0);

		double x = _sidePadding + last * (_iconSize + ItemSpacing) + _iconSize + (ItemSpacing + DividerExtra) / 2.0;
		GroupDivider.Margin = new Thickness(x - 1, 0, 0, 0);
		GroupDivider.Visibility = Visibility.Visible;
	}

	private double SlotOffset(int index) => index * (_iconSize + ItemSpacing)
		+ (_dividerAfter >= 0 && index > _dividerAfter && _dividerAfter + 1 < _slots.Count ? DividerExtra : 0);

	private Windows.Foundation.Point ItemsOrigin() => ItemsPanel.IsLoaded
		? ItemsPanel.TransformToVisual(Root).TransformPoint(default)
		: new Windows.Foundation.Point(_sidePadding, ItemsPanel.Margin.Top);

	private int AnchorXFor(RECT rect, int index) =>
		rect.Left + (int)((ItemsOrigin().X + SlotOffset(index) + _iconSize / 2.0) * Scale);

	private FrameworkElement CreateStartSlot()
	{
		Grid grid = new Grid
		{
			Width = _iconSize,
			Height = _iconSize,
			Background = new SolidColorBrush(ParseColor(_iconPlateColor)),
			CornerRadius = new CornerRadius(10.0),
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Top
		};
		Grid grid2 = new Grid
		{
			Width = (double)_iconSize * 0.56,
			Height = (double)_iconSize * 0.56,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			RowSpacing = Math.Max(1.0, (double)_iconSize * 0.045),
			ColumnSpacing = Math.Max(1.0, (double)_iconSize * 0.045)
		};
		grid2.RowDefinitions.Add(new RowDefinition());
		grid2.RowDefinitions.Add(new RowDefinition());
		grid2.ColumnDefinitions.Add(new ColumnDefinition());
		grid2.ColumnDefinitions.Add(new ColumnDefinition());
		SolidColorBrush background = new SolidColorBrush(ParseColor(_startLogoColor));
		for (int i = 0; i < 2; i++)
		{
			for (int j = 0; j < 2; j++)
			{
				Border border = new Border
				{
					Background = background,
					CornerRadius = new CornerRadius(1.5)
				};
				Grid.SetRow(border, i);
				Grid.SetColumn(border, j);
				grid2.Children.Add(border);
			}
		}
		grid.Children.Add(grid2);
		Grid obj = new Grid
		{
			Width = _iconSize,
			Height = _iconSize + _indicatorExtra,
			Background = new SolidColorBrush(Colors.Transparent),
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Top,
			Children = { (UIElement)grid }
		};
		Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(obj, "开始");
		return obj;
	}

	private void OpenStartMenu()
	{
		try
		{
			if (SettingsService.Current.StartMenuMode)
			{
				App.Main?.ToggleStartMenu();
				DebugLog.Write("[底栏] 开始：切换到 GameLocker");
			}
			else
			{
				keybd_event(91, 0, 0u, UIntPtr.Zero);
				keybd_event(91, 0, 2u, UIntPtr.Zero);
				DebugLog.Write("[底栏] 开始：打开系统开始菜单");
			}
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 打开开始菜单失败：" + ex.Message);
		}
	}

	[DllImport("user32.dll")]
	private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);

	/// <summary>小组件彩绘底盘的主色：每种组件一个鲜明颜色，避免设置/抽屉这类灰色强调色发灰。</summary>
	private static Color WidgetAccent(WidgetKind kind) => kind switch
	{
		WidgetKind.Music => Color.FromArgb(255, 0xFF, 0x6B, 0x9D),
		WidgetKind.Photos => Color.FromArgb(255, 0xFF, 0xB7, 0x4D),
		WidgetKind.Weather => Color.FromArgb(255, 0x4F, 0xC3, 0xF7),
		WidgetKind.Mapping => Color.FromArgb(255, 0xB3, 0x88, 0xFF),
		WidgetKind.Trainer => Color.FromArgb(255, 0xFF, 0x8A, 0x65),
		WidgetKind.Backup => Color.FromArgb(255, 0x7B, 0xE4, 0x95),
		WidgetKind.GamepadMap => Color.FromArgb(255, 0x4D, 0xD0, 0xE1),
		WidgetKind.OptiScaler => Color.FromArgb(255, 0xCE, 0x93, 0xD8),
		WidgetKind.Drawer => Color.FromArgb(255, 0x9F, 0xA8, 0xDA),
		WidgetKind.RecycleBin => Color.FromArgb(255, 0x64, 0xB5, 0xF6),
		WidgetKind.Foreground => Color.FromArgb(255, 0x5C, 0xE1, 0xE6),
		WidgetKind.System => Color.FromArgb(255, 0x82, 0xB1, 0xFF),
		WidgetKind.Performance => Color.FromArgb(255, 0x9C, 0xCC, 0x65),
		WidgetKind.Power => Color.FromArgb(255, 0xFF, 0x6E, 0x6E),
		WidgetKind.Monitor => Color.FromArgb(255, 0x4D, 0xD0, 0xE1),
		WidgetKind.DownloadMode => Color.FromArgb(255, 0xFF, 0xB7, 0x4D),
		WidgetKind.FileTransfer => Color.FromArgb(255, 0x7B, 0xE4, 0x95),
		WidgetKind.LosslessScaling => Color.FromArgb(255, 0xFF, 0xD5, 0x4F),
		WidgetKind.Keyboard => Color.FromArgb(255, 0xB0, 0xBE, 0xC5),
		WidgetKind.Clash => Color.FromArgb(255, 0xFF, 0x8A, 0x65),
		WidgetKind.Wallpaper => Color.FromArgb(255, 0xF4, 0x8F, 0xB1),
		WidgetKind.ScreenTranslate => Color.FromArgb(255, 0x64, 0xB5, 0xF6),
		WidgetKind.SystemOptimizer => Color.FromArgb(255, 0x3E, 0xF2, 0xBC),
		WidgetKind.Settings => Color.FromArgb(255, 0x4C, 0xC2, 0xFF),
		_ => Color.FromArgb(255, 0x90, 0xCA, 0xF9),
	};

	/// <summary>底栏小组件图标字形（Segoe MDL2 Assets），按组件类型区分。</summary>
	private static string WidgetGlyph(WidgetKind kind) => kind switch
	{
		WidgetKind.Music => "\uE8D6",
		WidgetKind.Photos => "\uE91B",
		WidgetKind.Weather => "\uE706",
		WidgetKind.Mapping => "\uE765",
		WidgetKind.Trainer => "\uE90F",
		WidgetKind.Backup => "\uE74E",
		WidgetKind.GamepadMap => "\uE7FC",
		WidgetKind.OptiScaler => "\uE8C8",
		WidgetKind.Drawer => "\uE8F1",
		WidgetKind.RecycleBin => "\uE74D",
		WidgetKind.Foreground => "\uE7C4",
		WidgetKind.System => "\uE770",
		WidgetKind.Performance => "\uE945",
		WidgetKind.Power => "\uE7E8",
		WidgetKind.Monitor => "\uE7F4",
		WidgetKind.DownloadMode => "\uE896",
		WidgetKind.FileTransfer => "\uE8B7",
		WidgetKind.LosslessScaling => "\uE768",
		WidgetKind.Keyboard => "\uE765",
		WidgetKind.Clash => "\uE774",
		WidgetKind.Wallpaper => "\uE91B",
		WidgetKind.ScreenTranslate => "\uE8C1",
		WidgetKind.SystemOptimizer => "\uE9D9",
		WidgetKind.Settings => "\uE713",
		_ => "\uE9CE",
	};

	private async Task<(FrameworkElement Element, FrameworkElement? Dot)> CreateSlotAsync(LaunchItem item, string iconKey)
	{
		Grid iconGrid = new Grid
		{
			Width = _iconSize,
			Height = _iconSize,
			Background = new SolidColorBrush(ParseColor(_iconPlateColor)),
			CornerRadius = new CornerRadius(10.0)
		};
		if (item.Target == OverflowTarget)
		{
			iconGrid.Children.Add(new FontIcon
			{
				Glyph = "\uE712",
				FontSize = _iconSize * 0.56,
				Foreground = new SolidColorBrush(ParseColor(_startLogoColor)),
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center
			});
		}
		else if (item.Kind == LaunchKind.Widget)
		{
			// 和开始图标同一风格：同样的深色圆角底盘，中间只放一个纯色图形。
			// 不用整块渐变彩盘，避免比软件图标更抢眼。
			iconGrid.Children.Add(new FontIcon
			{
				Glyph = WidgetGlyph(item.WidgetKind),
				FontSize = (double)_iconSize * 0.56,
				Foreground = new SolidColorBrush(WidgetAccent(item.WidgetKind)),
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center
			});
		}
		else
		{
			ImageSource imageSource = await LoadIconAsync(item, iconKey);
			if ((object)imageSource != null)
			{
				iconGrid.Children.Add(new Image
				{
					// 和开始图标的四格一样留出同样的底盘边距：统一 56% 大小
					Width = _iconSize * IconContentScale,
					Height = _iconSize * IconContentScale,
					Stretch = Stretch.Uniform,
					Source = imageSource
				});
			}
			else
			{
				string glyph = ((item.Kind == LaunchKind.Url) ? "\ue774" : ((item.Kind == LaunchKind.Folder) ? "\ue8b7" : ((item.Kind == LaunchKind.Group) ? "\ue71d" : "\ue9ce")));
				iconGrid.Children.Add(new FontIcon
				{
					Glyph = glyph,
					FontSize = (double)_iconSize * 0.52,
					Foreground = new SolidColorBrush(Color.FromArgb(230, byte.MaxValue, byte.MaxValue, byte.MaxValue)),
					HorizontalAlignment = HorizontalAlignment.Center,
					VerticalAlignment = VerticalAlignment.Center
				});
			}
		}
		Grid grid = new Grid
		{
			Width = _iconSize,
			Height = _iconSize + _indicatorExtra,
			Background = new SolidColorBrush(Colors.Transparent),
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Top
		};
		iconGrid.HorizontalAlignment = HorizontalAlignment.Center;
		iconGrid.VerticalAlignment = VerticalAlignment.Top;
		grid.Children.Add(iconGrid);
		Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, item.Name);
		FrameworkElement? item2 = null;
		if (_indicatorStyle > 0 && item.Target != OverflowTarget)
		{
			FrameworkElement frameworkElement = BuildIndicator();
			frameworkElement.HorizontalAlignment = HorizontalAlignment.Center;
			frameworkElement.VerticalAlignment = VerticalAlignment.Top;
			frameworkElement.Margin = new Thickness(0.0, _iconSize + IndicatorGap, 0.0, 0.0);
			frameworkElement.Visibility = Visibility.Collapsed;
			grid.Children.Add(frameworkElement);
			item2 = frameworkElement;
		}
		return (Element: grid, Dot: item2);
	}

	private async Task<ImageSource?> LoadIconAsync(LaunchItem item, string iconKey = "")
	{
		string key = ((iconKey.Length > 0) ? iconKey : ((item.Target.Length == 0) ? item.Name : item.Target));
		try
		{
			var path = await IconExtractService.GetOrExtractIconPathAsync(key);
			if (path == null)
			{
				return null;
			}
			// 按物理像素解码，预留悬停放大所需的像素。按 8 px 分档以便相近 DPI 共享图像。
			var pixels = Math.Max(8, (int)Math.Ceiling(_iconSize * IconContentScale * Scale * IconHoverScale / 8) * 8);
			var cacheKey = path + "#" + pixels;
			var file = new FileInfo(path);
			var length = file.Length;
			var lastWrite = file.LastWriteTimeUtc;
			var use = ++_iconUse;
			if (IconCache.TryGetValue(cacheKey, out var cached) &&
				cached.LastWriteUtc == lastWrite && cached.Length == length)
			{
				IconCache[cacheKey] = cached with { LastUse = use };
				return cached.Image;
			}
			var image = new BitmapImage
			{
				DecodePixelType = DecodePixelType.Physical,
				DecodePixelWidth = pixels,
				CreateOptions = BitmapCreateOptions.IgnoreImageCache,
				UriSource = new Uri(path)
			};
			if (IconCache.Count >= IconCacheLimit && !IconCache.ContainsKey(cacheKey))
				IconCache.Remove(IconCache.MinBy(entry => entry.Value.LastUse).Key);
			IconCache[cacheKey] = new DockIconEntry(image, lastWrite, length, use);
			return image;
		}
		catch
		{
			return null;
		}
	}

	private void StartScanWatch()
	{
		if ((object)_scanTimer == null)
		{
			_scanTimer = new DispatcherTimer { Interval = ScanInterval };
			_scanTimer.Tick += (_, _) => ScanTick();
		}
		ApplyScanInterval();
		if (!_scanTimer.IsEnabled) _scanTimer.Start();
		ScanTick();
	}

	private async void ScanTick()
	{
		if (!_visible || _rebuilding || _scanning)
		{
			return;
		}
		_scanning = true;
		try
		{
			int generation = _slotGeneration;
			int visibilityGeneration = _visibilityGeneration;
			var (list, processTree) = await DockWindowSnapshot.ReadAsync(_indicatorStyle > 0 && _indicators.Count > 0);
			if (_rebuilding || generation != _slotGeneration || visibilityGeneration != _visibilityGeneration) return;
			_lastWindows = list;
			_processTree = processTree;
			if (_slotCapacity != MeasureSlotCapacity())
			{
				await RebuildAsync();
				return;
			}
			await SyncDynamicSlotsAsync(list);
			if (!_rebuilding) UpdateIndicators(list);
			await CheckTrayAppsAsync();
		}
		catch (Exception ex2)
		{
			DebugLog.Write("[底栏] 运行状态刷新失败：" + ex2.Message);
		}
		finally
		{
			_scanning = false;
			ApplyScanInterval();
		}
	}

	private void KickScan()
	{
		_fastScanUntil = Environment.TickCount64 + (long)FastScanWindow.TotalMilliseconds;
		ApplyScanInterval();
	}

	private void OnWindowChanged()
	{
		if (!_visible) return;
		_fastScanUntil = Math.Max(_fastScanUntil, Environment.TickCount64 + WindowChangeScanMs);
		ApplyScanInterval();
	}

	private void ApplyScanInterval()
	{
		if ((object)_scanTimer == null)
		{
			return;
		}
		TimeSpan timeSpan = ((Environment.TickCount64 < _fastScanUntil) ? FastScanInterval : ScanInterval);
		if (!(_scanTimer.Interval == timeSpan))
		{
			bool isEnabled = _scanTimer.IsEnabled;
			_scanTimer.Stop();
			_scanTimer.Interval = timeSpan;
			if (isEnabled)
			{
				_scanTimer.Start();
			}
		}
	}

	private void UpdateIndicators(List<AppWindow> windows)
	{
		if (_indicators.Count == 0 || _indicatorStyle <= 0)
		{
			return;
		}
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		HashSet<string> hashSet2 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (AppWindow window in windows)
		{
			if (!string.IsNullOrEmpty(window.ExeName))
			{
				hashSet.Add(window.ExeName);
			}
			if (window.AppId.Length > 0)
			{
				hashSet2.Add(AppWindows.PackageFamilyOfAppId(window.AppId));
			}
		}
		HashSet<string> hashSet3 = null;
		if (_processTree.Count > 0)
		{
			foreach (AppWindow window2 in windows)
			{
				if (string.IsNullOrEmpty(window2.ExeName))
				{
					continue;
				}
				int num = window2.Pid;
				for (int i = 0; i < 6; i++)
				{
					if (!_processTree.TryGetValue(num, out (int, string) value))
					{
						break;
					}
					(num, _) = value;
					if (num <= 0 || !_processTree.TryGetValue(num, out (int, string) value2) || string.IsNullOrEmpty(value2.Item2))
					{
						break;
					}
					if (!NonIdentityAncestors.Contains(value2.Item2))
					{
						(hashSet3 ?? (hashSet3 = new HashSet<string>(StringComparer.OrdinalIgnoreCase))).Add(value2.Item2);
					}
				}
			}
		}
		DateTime utcNow = DateTime.UtcNow;
		foreach (var indicator in _indicators)
		{
			string item = indicator.Target;
			FrameworkElement item2 = indicator.Dot;
			string text = AppWindows.ProcessNameOf(item);
			string text2 = AppWindows.AppIdOfTarget(item);
			bool flag = ((text2.Length > 0) ? hashSet2.Contains(AppWindows.PackageFamilyOfAppId(text2)) : (!string.IsNullOrEmpty(text) && (hashSet.Contains(text) || (hashSet3?.Contains(text) ?? false))));
			if (!flag && _indicatorForcedUntil.TryGetValue(item, out var value3))
			{
				if (value3 > utcNow)
				{
					flag = true;
				}
				else
				{
					_indicatorForcedUntil.Remove(item);
				}
			}
			DateTime value4;
			if (flag)
			{
				_indicatorOffSince.Remove(item);
				if (item2.Visibility != 0)
				{
					item2.Visibility = Visibility.Visible;
				}
			}
			else if (!_indicatorOffSince.TryGetValue(item, out value4))
			{
				_indicatorOffSince[item] = utcNow;
			}
			else if (!(utcNow - value4 < IndicatorHold) && item2.Visibility != Visibility.Collapsed)
			{
				item2.Visibility = Visibility.Collapsed;
			}
		}
	}

	private void LightIndicator(string target)
	{
		if (_indicators.Count == 0 || _indicatorStyle <= 0)
		{
			return;
		}
		foreach (var (text, _, frameworkElement) in _indicators)
		{
			if (string.Equals(text, target, StringComparison.OrdinalIgnoreCase))
			{
				_indicatorForcedUntil[text] = DateTime.UtcNow.AddSeconds(8.0);
				_indicatorOffSince.Remove(text);
				if (frameworkElement.Visibility != 0)
				{
					frameworkElement.Visibility = Visibility.Visible;
				}
			}
		}
	}

	private async Task SyncDynamicSlotsAsync(List<AppWindow> windows)
	{
		var generation = _slotGeneration;
		var available = _slotCapacity - _staticSlotCount;
		var apps = RunningDockApps(windows);
		var needsOverflow = _overflowFixed.Count > 0 || apps.Count > available;
		var directCount = available - (needsOverflow ? 1 : 0);
		var direct = apps.Take(directCount).ToList();
		_overflowRunning = apps.Skip(directCount).ToList();
		var desired = direct.ToDictionary(app => KeyOf(app), StringComparer.OrdinalIgnoreCase);
		var overflowKeys = _overflowRunning.Select(app => KeyOf(app)).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var now = DateTime.UtcNow;
		var freeDuringHold = directCount - direct.Count;
		var changed = false;

		for (var index = _slots.Count - 1; index >= _staticSlotCount; index--)
		{
			var slot = _slots[index];
			var key = slot.Key;
			if (key == OverflowTarget)
			{
				if (!needsOverflow)
				{
					RemoveSlotAt(index);
					changed = true;
				}
				continue;
			}
			if (desired.TryGetValue(key, out var app))
			{
				_appMissingSince.Remove(key);
				if (slot.ExplorerGroup) continue;
				var handle = WindowForDockApp(app);
				if (slot.RunningWindow != 0 && slot.RunningWindow != app.Handle && !IsWindowVisible(slot.RunningWindow))
					_slots[index] = RunningSlot(app, handle);
				else if (slot.Window != handle && !IsWindowVisible(slot.Window))
					_slots[index] = slot with { Window = handle };
				continue;
			}
			// 有空位时才短暂保留刚消失的窗口，避免挤掉其它仍在运行的程序。
			if (freeDuringHold > 0 && !overflowKeys.Contains(key))
			{
				if (!_appMissingSince.TryGetValue(key, out var missingSince))
					_appMissingSince[key] = missingSince = now;
				if (now - missingSince < RunningAppHold)
				{
					freeDuringHold--;
					continue;
				}
			}
			RemoveSlotAt(index);
			changed = true;
		}

		foreach (var app in direct)
		{
			if (IndexOfDynamicSlot(KeyOf(app)) >= 0) continue;
			var slot = RunningSlot(app, WindowForDockApp(app));
			if (!await AddSlotAsync(slot, generation, IconExtractService.ShellIconKeyOf(app.AppId))) return;
			changed = true;
			if (!_rebuilding) AnimateSlotsIn(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { slot.Key });
		}
		if (needsOverflow && IndexOfDynamicSlot(OverflowTarget) < 0)
		{
			var item = new LaunchItem { Name = "更多应用", Target = OverflowTarget };
			if (!await AddSlotAsync(new DockSlot(item, IntPtr.Zero, Dynamic: true), generation)) return;
			changed = true;
		}
		if (!_rebuilding && changed)
		{
			UpdateGroupDivider();
			LayoutInvalidated?.Invoke();
		}
	}

	private static nint WindowForDockApp(AppWindow app) =>
		app.Hosted || app.ExePath.Length == 0 ? app.Handle : IntPtr.Zero;

	private static DockSlot RunningSlot(AppWindow app, nint window)
	{
		if (AppWindows.IsExplorerApp(app))
			return new(new LaunchItem { Name = "文件资源管理器", Target = ExplorerTarget }, IntPtr.Zero,
				Dynamic: true, ExplorerGroup: true);

		return new(ItemForDockApp(app), window, Dynamic: true,
			WindowKey: KeyOf(app), RunningPid: app.WindowPid, RunningWindow: app.Handle);
	}

	private static LaunchItem ItemForDockApp(AppWindow app) => new()
	{
		Name = app.Title.Length > 0 ? app.Title : app.ExeName,
		Target = AppTargetOf(app)
	};

	private async Task<bool> AddSlotAsync(DockSlot slot, int generation, string iconKey = "")
	{
		var (element, indicator) = await CreateSlotAsync(slot.Item, iconKey);
		if (generation != _slotGeneration) return false;
		var index = slot.Item.Target == OverflowTarget ? _slots.Count : IndexOfDynamicSlot(OverflowTarget);
		if (index < 0) index = _slots.Count;
		if (index < _slots.Count) ResetSlotInteraction(index);
		_slots.Insert(index, slot);
		ItemsPanel.Children.Insert(index, element);
		if (indicator is not null)
			_indicators.Add((slot.Item.Target, slot.Key, indicator));
		_itemCount = _slots.Count;
		return true;
	}

	private void RemoveSlotAt(int index)
	{
		ResetSlotInteraction(index);
		var slot = _slots[index];
		var key = slot.Key;
		_slots.RemoveAt(index);
		ItemsPanel.Children.RemoveAt(index);
		_indicators.RemoveAll(indicator => string.Equals(indicator.Key, key, StringComparison.OrdinalIgnoreCase));
		_appMissingSince.Remove(key);
		if (!_slots.Any(other => string.Equals(other.Item.Target, slot.Item.Target, StringComparison.OrdinalIgnoreCase)))
		{
			_indicatorOffSince.Remove(slot.Item.Target);
			_indicatorForcedUntil.Remove(slot.Item.Target);
		}
		_itemCount = _slots.Count;
	}

	private void ResetSlotInteraction(int index)
	{
		if (_pressIndex >= index) CancelPress();
		if (_padIndex >= index) ClearGamepadSelection();
		if (_magnifyIndex >= index) UpdateMagnify(-1);
		if (_hoverIndex >= index || _previewIndex >= index)
		{
			_hoverIndex = -1;
			HidePreview();
		}
	}

	private int IndexOfDynamicSlot(string key)
	{
		return _slots.FindIndex(s => s.Dynamic && string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
	}

	private static string KeyOf(AppWindow window) => AppWindows.IsExplorerApp(window) ? ExplorerTarget : AppTargetOf(window);

	private static string AppTargetOf(AppWindow window)
	{
		var shellKey = IconExtractService.ShellIconKeyOf(window.AppId);
		if (shellKey.Length > 0) return shellKey;
		if (!string.IsNullOrEmpty(window.ExePath)) return window.ExePath;
		return window.ExeName;
	}

	private async Task CheckTrayAppsAsync()
	{
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow - _lastTrayCheck < TimeSpan.FromSeconds(1.5))
		{
			return;
		}
		_lastTrayCheck = utcNow;
		HashSet<string> hashSet;
		try
		{
			var generation = _slotGeneration;
			hashSet = await Task.Run(() => TrayAppService.Snapshot().Where(x => x.Running)
				.Select(x => x.Entry.ExePath).ToHashSet(StringComparer.OrdinalIgnoreCase));
			if (_rebuilding || generation != _slotGeneration || _scanTimer?.IsEnabled != true) return;
		}
		catch
		{
			return;
		}
		if (!hashSet.SetEquals(_trayRunning))
		{
			_trayRunning = hashSet;
			await RebuildAsync();
			UpdateIndicators(_lastWindows);
			LayoutInvalidated?.Invoke();
		}
	}

	private FrameworkElement? SlotElementOf(string key)
	{
		for (int i = 0; i < _slots.Count && i < ItemsPanel.Children.Count; i++)
		{
			DockSlot dockSlot = _slots[i];
			if (!dockSlot.Start && string.Equals(dockSlot.Key, key, StringComparison.OrdinalIgnoreCase))
			{
				return ItemsPanel.Children[i] as FrameworkElement;
			}
		}
		return null;
	}

	private void AnimateSlotsIn(HashSet<string> keys)
	{
		foreach (string key in keys)
		{
			FrameworkElement element = SlotElementOf(key);
			if ((object)element != null)
			{
				DebugLog.Write("[底栏] 图标淡入：" + Path.GetFileName(key));
				if (element.IsLoaded)
				{
					AnimateSlot(element, appearing: true);
				}
				else
				{
					element.Loaded += OnLoaded;
				}
			}
			void OnLoaded(object sender, RoutedEventArgs args)
			{
				element.Loaded -= OnLoaded;
				AnimateSlot(element, appearing: true);
			}
		}
	}

	private static void AnimateSlot(FrameworkElement element, bool appearing)
	{
		try
		{
			Visual visual = ElementCompositionPreview.GetElementVisual(element);
			Compositor compositor = visual.Compositor;
			float num = ((element.Width > 0.0) ? ((float)element.Width) : ((float)element.ActualWidth));
			float num2 = ((element.Height > 0.0) ? ((float)element.Height) : ((float)element.ActualHeight));
			if (num > 0f && num2 > 0f)
			{
				visual.CenterPoint = new Vector3(num / 2f, num2 / 2f, 0f);
			}
			Vector3KeyFrameAnimation vector3KeyFrameAnimation = compositor.CreateVector3KeyFrameAnimation();
			ScalarKeyFrameAnimation scalarKeyFrameAnimation = compositor.CreateScalarKeyFrameAnimation();
			if (appearing)
			{
				vector3KeyFrameAnimation.InsertKeyFrame(0f, new Vector3(0.5f, 0.5f, 1f));
				vector3KeyFrameAnimation.InsertKeyFrame(0.7f, new Vector3(1.05f, 1.05f, 1f));
				vector3KeyFrameAnimation.InsertKeyFrame(1f, Vector3.One);
				scalarKeyFrameAnimation.InsertKeyFrame(0f, 0f);
				scalarKeyFrameAnimation.InsertKeyFrame(1f, 1f);
				vector3KeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(300.0);
				scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(180.0);
			}
			else
			{
				vector3KeyFrameAnimation.InsertKeyFrame(0f, Vector3.One);
				vector3KeyFrameAnimation.InsertKeyFrame(1f, new Vector3(0.35f, 0.35f, 1f));
				scalarKeyFrameAnimation.InsertKeyFrame(0f, 1f);
				scalarKeyFrameAnimation.InsertKeyFrame(1f, 0f);
				vector3KeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(160.0);
				scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(150.0);
			}
			visual.StartAnimation("Scale", vector3KeyFrameAnimation);
			visual.StartAnimation("Opacity", scalarKeyFrameAnimation);
			DispatcherQueue dispatcher = element.DispatcherQueue;
			Task.Delay(appearing ? 340 : 190).ContinueWith((Task _) => dispatcher.TryEnqueue(delegate
			{
				try
				{
					visual.StopAnimation("Scale");
					visual.StopAnimation("Opacity");
				}
				catch
				{
				}
			}));
		}
		catch
		{
		}
	}

	private FrameworkElement BuildIndicator()
	{
		SolidColorBrush background = new SolidColorBrush(_indicatorColor);
		if (_indicatorStyle == 2)
		{
			return new Border
			{
				Width = Math.Max(6.0, (double)_iconSize * 0.34),
				Height = Math.Max(2.0, (double)_indicatorSize / 2.0),
				CornerRadius = new CornerRadius(1.0),
				Background = background
			};
		}
		return new Border
		{
			Width = _indicatorSize,
			Height = _indicatorSize,
			CornerRadius = new CornerRadius((double)_indicatorSize / 2.0),
			Background = background
		};
	}

	internal void CancelPress()
	{
		_holdTimer?.Stop();
		if (_pressIndex >= 0)
		{
			SetPressVisual(_pressIndex, pressed: false);
			ResetDragVisual(_pressIndex);
		}
		_pressIndex = -1;
		_dragging = false;
		_dragTarget = -1;
		_pressSlot = null;
		_holdHandled = false;
	}

	/// <summary>收起预览卡片，并清掉"手柄/触摸固定显示"的状态。</summary>
	private void HidePreview(bool animate = false)
	{
		_previewPinned = false;
		_previewIndex = -1;
		_hoverIndex = -1;
		_previewCts?.Cancel();
		_previewCts = null;
		if (animate) DockPreviewHost.Dismiss();
		else DockPreviewHost.Hide();
	}

	// ---------------- 手柄操作 ----------------
	// 底栏窗口是 NOACTIVATE 的，拿不到焦点，所以不能用常规的控件焦点导航；
	// 这里维护自己的选中格（_padIndex + 图标底盘描边），并按与鼠标相同的入口执行动作。

	/// <summary>
	/// 手柄按键（轮询线程调用，内部切到 UI 线程执行）：←/→ 或 LB/RB 选择，A 打开，Y 弹出窗口卡片，B 取消选择/收起卡片。
	/// 收起（自动隐藏）时不接受任何按键：只能通过映射的呼出组合键叫出来，避免方向键/B 误把底栏弹出来。
	/// </summary>
	public bool HandleGamepad(GamepadButtons buttons)
	{
		if (buttons == GamepadButtons.None || !IsWindowVisible(Hwnd)) return false;

		// 收起状态的底栏不消费任何按键，呼出只走映射组合键（DockHost.SummonAsync）
		if (IsCollapsed) return false;

		bool left = buttons.HasFlag(GamepadButtons.DPadLeft) || buttons.HasFlag(GamepadButtons.LeftShoulder);
		bool right = buttons.HasFlag(GamepadButtons.DPadRight) || buttons.HasFlag(GamepadButtons.RightShoulder);
		bool accept = buttons.HasFlag(GamepadButtons.A) || buttons.HasFlag(GamepadButtons.B)
			|| buttons.HasFlag(GamepadButtons.X) || buttons.HasFlag(GamepadButtons.Y) || left || right;
		if (!accept) return false;

		// Y / 长按弹出的卡片：手柄此时改为选卡模式，左右选卡、A 弹开/打开、B 或 Y 收起
		if (DockPreviewHost.IsVisible && _previewPinned)
		{
			_dispatcher?.TryEnqueue(delegate
			{
				if (!CanApplyGamepadInput()) return;
				if (left) DockPreviewHost.SelectRelative(-1);
				else if (right) DockPreviewHost.SelectRelative(1);
				else if (buttons.HasFlag(GamepadButtons.A)) DockPreviewHost.ActivateSelected();
				else if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.Y))
				{
					// 收起卡片，但选中框回到弹出卡片的那个图标上，不要连图标选中一起消失
					var returnIndex = _previewIndex;
					HidePreview(animate: true);
					if (returnIndex >= 0 && returnIndex < _slots.Count)
					{
						_padIndex = returnIndex;
						RefreshPadVisual();
					}
				}
			});
			return true;
		}

		_dispatcher?.TryEnqueue(delegate
		{
			if (!CanApplyGamepadInput()) return;
			if (left) MovePadSelection(-1);
			else if (right) MovePadSelection(1);
			else if (buttons.HasFlag(GamepadButtons.A)) ActivatePadSelection();
			else if (buttons.HasFlag(GamepadButtons.X)) DeletePadSelection();
			else if (buttons.HasFlag(GamepadButtons.Y)) OpenPadPreview();
			else if (buttons.HasFlag(GamepadButtons.B))
			{
				HidePreview();
				ClearGamepadSelection();
				// 自动隐藏关掉时，B 只退出选中，不收起底栏（否则底栏会直接消失）。
				// 注意用设置项判断：启动器绑定会让 AutoHide 强制为 true，但用户关掉的是"自动隐藏"本身。
				if (SettingsService.Current.DockAutoHide || DockHost.GameMode)
				{
					// 游戏里收起 = 整个藏起来，不在游戏画面底部留那条触发边条
					if (DockHost.GameMode) HideCompletely();
					else SetCollapsed(collapsed: true);
				}
			}
		});
		return true;
	}

	private bool CanApplyGamepadInput() => DockGamepad.CanApplyDockInput() && IsWindowVisible(Hwnd);

	/// <summary>清掉手柄选中框（鼠标/触摸接管、重建格子、收起时调用）。</summary>
	public void ClearGamepadSelection()
	{
		if (_padIndex < 0 && _padRing is null) return;
		ResetPlateRingVisual();
		_padIndex = -1;
		UpdateMagnify(-1);
	}

	private static void ResetPlateRing(Grid plate)
	{
		plate.BorderThickness = new Thickness(0);
		plate.BorderBrush = null;
	}

	/// <summary>取某个格子的图标底盘：外层格子（含指示点高度）的第一个子节点，开始格同样如此。</summary>
	private Grid? IconPlateOf(int index)
	{
		if (index < 0 || index >= ItemsPanel.Children.Count) return null;
		if (ItemsPanel.Children[index] is not FrameworkElement element) return null;
		if (element is Panel panel && panel.Children.Count > 0 && panel.Children[0] is Grid plate) return plate;
		return null;
	}

	private void MovePadSelection(int delta)
	{
		var count = _slots.Count;
		if (count == 0) return;
		HidePreview(); // 换选中的图标时，上一张卡片先收起
		_padIndex = _padIndex < 0
			? (delta < 0 ? count - 1 : 0)
			: (_padIndex + delta + count) % count;
		RefreshPadVisual();
	}

	private void RefreshPadVisual()
	{
		ResetPlateRingVisual();
		if (_padIndex < 0) return;

		var plate = IconPlateOf(_padIndex);
		if (plate is null) return;

		// 和主页一致的选中效果：多层渐变光环（底栏用蓝色）
		_padRing = plate;
		// 底盘描一圈蓝，让选中在不放大时也一眼可见
		plate.BorderBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0x5A, 0xA9, 0xFF));
		plate.BorderThickness = new Thickness(1.5);
		_glow?.Show(plate, plate.CornerRadius.TopLeft);

		// 与鼠标悬停共用同一个放大通道，选中项保持"抬起"的观感
		UpdateMagnify(_padIndex);
	}

	private void ResetPlateRingVisual()
	{
		_glow?.Hide();
		if (_padHalo is not null)
		{
			if (_padHalo.Parent is Panel haloParent) haloParent.Children.Remove(_padHalo);
			_padHalo = null;
		}
		if (_padRing is not null)
		{
			ResetPlateRing(_padRing);
			_padRing = null;
		}
	}

	/// <summary>A：没选中时先选中第一格（防误触），已选中则执行与鼠标左键相同的动作。</summary>
	private void ActivatePadSelection()
	{
		if (_slots.Count == 0) return;
		HidePreview();
		if (_padIndex < 0)
		{
			// 没选中时 A 也和鼠标点第一格一样：先选中，再立即触发
			_padIndex = 0;
			RefreshPadVisual();
		}
		if (_padIndex >= _slots.Count)
		{
			ClearGamepadSelection();
			return;
		}
		// 和鼠标按下一样：图标先缩一下再回弹，然后再执行动作
		PlayPadPressFeedback(_padIndex);
		// 与鼠标单击完全同一个入口：A 就是“点一下”
		ActivateSlot(_slots[_padIndex], _padIndex);
	}

	/// <summary>Y：弹出当前选中格的窗口卡片（一个窗口一张卡）；再次按 Y 收起。没有选中时先选中第一格。</summary>
	private void OpenPadPreview()
	{
		if (_slots.Count == 0) return;
		if (_padIndex < 0)
		{
			_padIndex = 0;
			RefreshPadVisual();
		}
		if (_padIndex >= _slots.Count) return;
		// Y 在底栏小组件上 = 删除组件（先长按删除的键位版本）
		if (_slots[_padIndex].Item.Kind == LaunchKind.Widget)
		{
			DeleteDockWidget(_slots[_padIndex]);
			return;
		}
		// 卡片还在：再按 Y 收起。卡片已被点击/× 关掉但固定标记还在：重新弹出来
		if (_previewPinned && _previewIndex == _padIndex && DockPreviewHost.IsVisible)
		{
			HidePreview(animate: true);
			return;
		}
		ShowPreviewFor(_padIndex, pinned: true);
	}

	internal void HoverAt(int screenX, int screenY, bool overDock)
	{
		// 手柄 Y / 触摸长按弹出的卡片是"固定显示"的：鼠标移动不接管，避免刚冒出来就被移开收掉。
		// 卡片自己因点击/关闭而隐藏后，下一次鼠标移动再恢复普通悬停逻辑。
		if (_previewPinned)
		{
			if (DockPreviewHost.IsVisible) return;
			_previewPinned = false;
			_previewIndex = -1;
		}
		// 鼠标一动就交还控制权：手柄选中框不能和悬停高亮同时存在
		if (_padIndex >= 0) _dispatcher?.TryEnqueue(ClearGamepadSelection);
		int num = overDock ? SlotAt(screenX, screenY) : -1;
		bool flag = num >= 0;
		if (num != _magnifyIndex)
		{
			int target = num;
			_dispatcher?.TryEnqueue(delegate
			{
				UpdateMagnify(target);
			});
		}
		// 开始按钮的"添加卡片"不属于窗口预览设置：即使关掉悬停预览也要能加东西。
		// 注意只在鼠标位于底栏其它图标上时跳过；离开底栏（flag=false）仍要执行收起逻辑。
		if (!_windowPreview && flag && num != 0)
		{
			return;
		}
		if (!flag)
		{
			if (_hoverIndex != -1 && (!DockPreviewHost.IsVisible || !DockPreviewHost.Contains(screenX, screenY)))
			{
				_hoverIndex = -1;
				HidePreview(animate: true);
			}
		}
		else
		{
			if (num == _hoverIndex)
			{
				return;
			}
			_hoverIndex = num;
			_previewCts?.Cancel();
			_previewCts = null;
			if (num < 0 || num >= _slots.Count)
			{
				_dispatcher?.TryEnqueue(() => HidePreview(animate: true));
				return;
			}
			CancellationToken token = (_previewCts = new CancellationTokenSource()).Token;
			int previewIndex = num;
			Task.Delay(220, token).ContinueWith(delegate(Task t)
			{
				if (!t.IsCanceled)
				{
					_dispatcher?.TryEnqueue(delegate
					{
						if (!token.IsCancellationRequested && _hoverIndex == previewIndex)
						{
							ShowPreviewFor(previewIndex);
						}
					});
				}
			}, TaskScheduler.Default);
		}
	}

	/// <summary>
	/// 弹出某个格子的窗口预览卡片：pinned=true 时由手柄 Y / 触摸长按触发，固定显示；
	/// 否则是鼠标悬停触发，鼠标移开就收起。每个窗口排成一张独立卡片。
	/// </summary>
	private void ShowPreviewFor(int index, bool pinned = false)
	{
		try
		{
			if (index < 0 || index >= _slots.Count)
			{
				if (pinned) HidePreview(animate: true); else DockPreviewHost.Dismiss();
				return;
			}
			DockSlot dockSlot = _slots[index];
			if (dockSlot.Start)
			{
				ShowStartAddCards(index, pinned);
				return;
			}
			List<nint> list = dockSlot.ExplorerGroup
				? AppWindows.ExplorerWindows(_lastWindows).Select(window => window.Handle).ToList()
				: dockSlot.Window != IntPtr.Zero && IsWindowVisible(dockSlot.Window)
					? [dockSlot.Window]
					: dockSlot.Item.Kind == LaunchKind.App
						? AppWindows.MatchDockTarget(_lastWindows, dockSlot.Item.Target)
							.Select(window => window.Handle).Distinct().Take(DockPreviewHost.MaxCards).ToList()
						: [];
			if (list.Count == 0)
			{
				if (pinned) HidePreview(animate: true); else DockPreviewHost.Dismiss();
				return;
			}
			ShowWindowPreview(dockSlot, index, list, pinned, selectionMode: pinned);
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 悬停预览异常：" + ex.Message);
		}
	}

	private void ShowWindowPreview(DockSlot slot, int index, IReadOnlyList<nint> windows, bool pinned, bool selectionMode)
	{
		if (!GetWindowRect(Hwnd, out var rect)) return;
		_previewPinned = pinned;
		_previewIndex = index;
		DebugLog.Write($"[底栏] 预览显示 idx={index} windows={windows.Count} pinned={pinned}");
		int anchorX = AnchorXFor(rect, index);
		DockPreviewHost.Show(windows, slot.ExplorerGroup ? ExplorerTarget : slot.Item.Target,
			anchorX, rect.Top, rect.Top, rect.Bottom, Hwnd, Scale, TileStyle.AccentFor(slot.Item), selectionMode,
			showAll: slot.ExplorerGroup ? () => ShowExplorerWindowsMenu(slot, index) : null);
	}

	private void ShowExplorerWindowsMenu(DockSlot slot, int index)
	{
		if (!GetWindowRect(Hwnd, out var rect)) return;
		var iconPath = IconPathOf(ExplorerTarget);
		var entries = AppWindows.ExplorerWindows(_lastWindows).Select(window =>
			new DockPopupEntry(string.IsNullOrWhiteSpace(window.Title) ? slot.Item.Name : window.Title,
				null, ExplorerTarget, iconPath, Run: () =>
				{
					if (AppWindows.IsExplorerWindow(window.Handle, window.Pid))
						_ = RunWindowActionAsync(slot.Item, token => LaunchService.ActivateWindowAsync(window.Handle, token));
				})).ToList();
		if (entries.Count > 0)
			DockPopupWindow.ShowMenu(slot.Item.Name, entries, AnchorXFor(rect, index), rect.Top, scrollable: true);
	}

	/// <summary>开始按钮的添加手牌：自定义 / 小组件两张卡片，点哪张就走哪条添加流程。</summary>
	private void ShowStartAddCards(int index, bool pinned)
	{
		try
		{
			_previewPinned = pinned;
			_previewIndex = index;
			GetWindowRect(Hwnd, out var rect);
			int anchorX = AnchorXFor(rect, index);
			DockPreviewHost.ShowAddCards(anchorX, rect.Top, rect.Top, rect.Bottom, Hwnd, Scale, _accentColor, OnStartAddCardPicked, selectionMode: pinned);
			DebugLog.Write($"[底栏] 开始添加卡片 idx={index} pinned={pinned}");
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 开始添加卡片异常：" + ex.Message);
		}
	}

	/// <summary>点击开始按钮手牌：0=自定义（程序/文件夹/网址），1=小组件。</summary>
	private void OnStartAddCardPicked(int command)
	{
		try
		{
			HidePreview();   // 归零悬停/固定标记，下次移回开始图标还能再弹出
			if (command == 0)
			{
				AddItemPage.PendingDockAdd = true;
				App.Main?.ShowLauncherFromTray();
				App.Main?.RootNavigateAddItem();
			}
			else
			{
				var items = ConfigService.Load();
				if (items.Count(x => x.Kind == LaunchKind.Widget && x.LauncherHidden && !x.DockHidden) >= 5)
				{
					FloatingToastService.Show("底栏最多放 5 个组件，请先移除一个", warning: true);
					return;
				}
				WidgetPage.PendingDockAdd = true;
				App.Main?.ShowLauncherFromTray();
				App.Main?.RootNavigateWidget();
			}
			DebugLog.Write($"[底栏] 开始添加卡片选择 {command}");
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 开始添加卡片处理失败：" + ex.Message);
		}
	}

	/// <summary>删除底栏上的组件（Y / 长按）：只移除 LauncherHidden 的底栏副本，不影响主页同名组件。</summary>
	private void DeleteDockWidget(DockSlot? slot)
	{
		if (slot is null || slot.Item.Kind != LaunchKind.Widget) return;
		try
		{
			string name = slot.Item.Name;
			var items = ConfigService.Load();
			int index = items.FindIndex(x => x.Kind == LaunchKind.Widget && x.LauncherHidden
				&& string.Equals(x.Target, slot.Item.Target, StringComparison.OrdinalIgnoreCase));
			if (index >= 0)
			{
				items.RemoveAt(index);
				ConfigService.Save(items);
			}
			HidePreview();
			ClearGamepadSelection();
			DockHost.RefreshItems();
			FloatingToastService.Show($"已从底栏删除组件「{name}」");
			DebugLog.Write($"[底栏] 删除组件：{name} (removed={index >= 0})");
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 删除组件失败：" + ex.Message);
		}
	}

	/// <summary>手柄 X：删除当前选中的常驻图标（「开始」和运行中的图标不参与）。</summary>
	private void DeletePadSelection()
	{
		if (_slots.Count == 0) return;
		if (_padIndex < 0)
		{
			// 还没选图标时，先把手柄光标放到第一格，避免一按 X 就删掉东西
			_padIndex = 0;
			RefreshPadVisual();
			return;
		}
		if (_padIndex >= _slots.Count) return;

		var slot = _slots[_padIndex];
		if (slot.Start)
		{
			FloatingToastService.Show("「开始」按钮不能删除", warning: true);
			return;
		}
		if (slot.Dynamic)
		{
			FloatingToastService.Show("运行中的图标会随程序自动出现/消失，不需要删除", warning: true);
			return;
		}
		PlayPadPressFeedback(_padIndex);
		RemoveResidentSlot(slot);
	}

	/// <summary>
	/// 从底栏移除一个常驻图标（手柄 X / 触屏拖出底栏）。
	/// 只影响底栏、不删除启动器里的条目：应用/网址/分组置 DockHidden（可以再添加回来），
	/// 组件移除底栏副本，托盘应用取消登记。「开始」与运行中的动态图标不参与。
	/// </summary>
	private void RemoveResidentSlot(DockSlot? slot)
	{
		if (slot is null || slot.Start || slot.Dynamic) return;
		try
		{
			var name = slot.Item.Name;
			if (slot.Item.Kind == LaunchKind.Widget)
			{
				DeleteDockWidget(slot);   // 复用组件自己的删除与提示
				return;
			}

			if (slot.Item.Kind == LaunchKind.Tray)
			{
				var entry = TrayAppService.FindEntry(slot.Item.Target);
				if (entry is null) return;
				TrayAppService.Remove(entry);
			}
			else
			{
				var items = ConfigService.Load();
				var target = slot.Item.Target ?? "";
				var source = items.FirstOrDefault(x => IsDockItem(x)
					&& x.Kind == slot.Item.Kind
					&& string.Equals(x.Target ?? "", target, StringComparison.OrdinalIgnoreCase)
					&& string.Equals(x.Name, name, StringComparison.Ordinal));
				if (source is null) return;
				source.DockHidden = true;     // 只从底栏隐藏，启动器里仍保留
				ConfigService.Save(items);
			}

			HidePreview();
			ClearGamepadSelection();
			DockHost.RefreshItems();
			FloatingToastService.Show($"已从底栏移除「{name}」");
			DebugLog.Write($"[底栏] 移除常驻图标：{name} kind={slot.Item.Kind}");
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 移除常驻图标失败：" + ex.Message);
		}
	}

	/// <summary>
	/// 拖拽松手的位置是否已经"离开底栏"（触屏/鼠标把常驻图标拖出去 = 删除）。
	/// 往上拖出门槛最低；左右方向要求甩得更远，避免拖动排序时手滑误删。
	/// </summary>
	private bool IsOutsideDockForDelete(int screenX, int screenY)
	{
		if (!GetWindowRect(Hwnd, out var rect)) return false;
		var scale = Math.Max(1.0, Scale);
		var marginY = (int)(36 * scale);
		var marginX = (int)(80 * scale);
		return screenY < rect.Top - marginY
			|| screenX < rect.Left - marginX
			|| screenX > rect.Right + marginX;
	}

	private bool IsMinimized(nint hwnd)
	{
		return IsIconic(hwnd);
	}

	[DllImport("user32.dll")]
	private static extern bool IsIconic(nint hwnd);

	private bool HitDock(int screenX, int screenY)
	{
		if (IsCollapsed)
		{
			return false;
		}
		nint hwnd = Hwnd;
		if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd))
		{
			return false;
		}
		if (!GetWindowRect(hwnd, out var rect))
		{
			return false;
		}
		if (screenX >= rect.Left && screenX <= rect.Right && screenY >= rect.Top)
		{
			return screenY <= rect.Bottom;
		}
		return false;
	}

	private void ShowOverflow(int index)
	{
		if (!GetWindowRect(Hwnd, out var rect)) return;
		var slots = _overflowFixed.Concat(_overflowRunning.Select(app =>
			RunningSlot(app, app.Handle)));
		var entries = slots.Select(slot => new DockPopupEntry(slot.Item.Name, slot.Item, slot.Item.Target,
			IconPathOf(slot.Item.Target), Run: () => ActivateSlot(slot, index))).ToList();
		DockPopupWindow.ShowMenu("更多应用", entries, AnchorXFor(rect, index), rect.Top, scrollable: true);
	}

	private void ShowGroupPopup(LaunchItem group, int index)
	{
		try
		{
			List<DockPopupEntry> list = (from m in @group.Members
				where !string.IsNullOrWhiteSpace(m.Target)
				select new DockPopupEntry(m.Name, m, m.Target, IconPathOf(m.Target))).ToList();
			if (list.Count == 0)
			{
				LaunchAsync(group);
				return;
			}
			GetWindowRect(Hwnd, out var rect);
			int anchorX = AnchorXFor(rect, index);
			DockPopupWindow.ShowGrid(group.Name, list, anchorX, rect.Top);
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 打开组失败：" + ex.Message);
		}
	}

	internal bool IsOpenFolderAnchorAt(int screenX, int screenY)
	{
		int index = SlotAt(screenX, screenY);
		return index >= 0 && DockPopupWindow.IsFolderOpenFor(Hwnd, _slots[index]);
	}

	internal void CancelFolderLoadUnlessAnchorAt(int screenX, int screenY)
	{
		if (_pendingFolder is not { } pending) return;
		int index = SlotAt(screenX, screenY);
		if (index < 0 || !ReferenceEquals(_slots[index], pending)) CancelFolderLoad();
	}

	private void CancelFolderLoad()
	{
		_folderLoad?.Cancel();
		_folderLoad = null;
		_pendingFolder = null;
	}

	private async Task ToggleFolderPopupAsync(DockSlot slot)
	{
		var hwnd = Hwnd;
		bool wasPending = ReferenceEquals(_pendingFolder, slot);
		CancelFolderLoad();
		if (DockPopupWindow.IsFolderOpenFor(hwnd, slot))
		{
			DockPopupWindow.HideCurrent();
			return;
		}
		if (wasPending) return;

		var folder = slot.Item;
		var target = folder.Target;
		using var load = new CancellationTokenSource();
		_folderLoad = load;
		_pendingFolder = slot;
		var token = load.Token;
		try
		{
			List<DockPopupEntry> entries;
			try
			{
				entries = await Task.Run(() => ReadFolderEntries(target, token), token);
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
			catch (Exception ex)
			{
				DebugLog.Write("[底栏] 展开文件夹失败：" + ex.Message);
				entries = [];
			}
			if (token.IsCancellationRequested || !_folderExpand || IsCollapsed || !IsWindowVisible(hwnd)) return;
			int index = _slots.FindIndex(value => ReferenceEquals(value, slot));
			if (index < 0 && _overflowFixed.Any(value => ReferenceEquals(value, slot)))
				index = IndexOfDynamicSlot(OverflowTarget);
			if (index < 0) return;
			if (entries.Count == 0)
			{
				_ = LaunchAsync(folder);
				return;
			}
			if (GetWindowRect(hwnd, out var rect))
				DockPopupWindow.ShowArc(folder.Name, entries, AnchorXFor(rect, index), rect.Top, _arcAngle, hwnd, slot);
		}
		finally
		{
			if (ReferenceEquals(_folderLoad, load))
			{
				_folderLoad = null;
				_pendingFolder = null;
			}
		}
	}

	private static List<DockPopupEntry> ReadFolderEntries(string target, CancellationToken token)
	{
		List<DockPopupEntry> entries = [];
		if (!Directory.Exists(target)) return entries;
		foreach (string path in Directory.EnumerateDirectories(target).Take(8))
		{
			token.ThrowIfCancellationRequested();
			entries.Add(new DockPopupEntry(Path.GetFileName(path), null, path, null, IsFolder: true));
		}
		foreach (string path in Directory.EnumerateFiles(target).Take(12 - entries.Count))
		{
			token.ThrowIfCancellationRequested();
			entries.Add(new DockPopupEntry(Path.GetFileName(path), null, path, IconPathOf(path)));
		}
		return entries;
	}

	private static string? IconPathOf(string target)
	{
		try
		{
			string text = IconExtractService.CachedIconPath(target);
			return (text != null && File.Exists(text)) ? text : null;
		}
		catch
		{
			return null;
		}
	}

	internal void PressOutside()
	{
		CancelFolderLoad();
		bool launcherOwnsDock = SettingsService.Current.StartMenuMode && App.Main?.IsShown == true;
		if (_autoHide && !launcherOwnsDock && !DockPopupWindow.IsOpen && !DockPreviewHost.IsVisible)
			SetCollapsed(collapsed: true);
	}

	internal bool BeginPress(int screenX, int screenY, bool touch)
	{
		CancelPress();
		if (IsCollapsed)
		{
			Reveal();
			return false;
		}
		int index = SlotAt(screenX, screenY);
		DockHost.TraceInput($"begin dock=0x{Hwnd:X} touch={touch} ({screenX},{screenY}) slot={index}");
		if (index < 0) return false;

		if (!_slots[index].ExplorerGroup || _previewIndex != index || !DockPreviewHost.IsVisibleFor(Hwnd))
			HidePreview();
		_pressIndex = index;
		_pressSlot = _slots[index];
		_pressScreenX = screenX;
		_pressScreenY = screenY;
		_touchPress = touch;
		SetPressVisual(index, pressed: true);
		if (_dispatcher is not null && (touch || _pressSlot.Item.Kind == LaunchKind.Widget))
		{
			if (_holdTimer is null)
			{
				_holdTimer = _dispatcher.CreateTimer();
				_holdTimer.Interval = TimeSpan.FromMilliseconds(HoldMilliseconds);
				_holdTimer.IsRepeating = false;
				_holdTimer.Tick += OnHoldTick;
			}
			_holdTimer.Start();
		}
		return true;
	}

	private void OnHoldTick(DispatcherQueueTimer sender, object args) => HandleHold();

	internal void HandleHold()
	{
		var slot = _pressSlot;
		if (slot is null || _dragging || _holdHandled || _pressIndex < 0 || _pressIndex >= _slots.Count
			|| !ReferenceEquals(_slots[_pressIndex], slot) || SlotAt(_pressScreenX, _pressScreenY) != _pressIndex
			|| DockInputHook.SurfaceAt(_pressScreenX, _pressScreenY) != Hwnd) return;

		if (slot.Item.Kind == LaunchKind.Widget)
		{
			if (!_touchPress)
			{
				CancelPress();
				DeleteDockWidget(slot);
				return;
			}
			// Wait for release before showing the menu, so the original finger cannot select Delete.
			_holdHandled = true;
			return;
		}
		if (_touchPress)
		{
			ShowPreviewFor(_pressIndex, pinned: true);
			_holdHandled = _previewPinned && DockPreviewHost.IsVisible;
		}
	}

	internal void MovePress(int screenX, int screenY, bool forceDrag = false)
	{
		if (_pressIndex < 0 || _holdHandled) return;
		if (!_dragging && !forceDrag && Math.Abs(screenX - _pressScreenX) < DragThreshold
			&& Math.Abs(screenY - _pressScreenY) < DragThreshold) return;

		_dragging = true;
		_holdTimer?.Stop();
		if (_pressSlot is not { Start: false, Dynamic: false }) return;
		if (!GetWindowRect(Hwnd, out var rect)) return;
		_dragTarget = HitDock(screenX, screenY) ? IndexFromClientX(screenX - rect.Left) : -1;
		bool outside = IsOutsideDockForDelete(screenX, screenY);
		if (_pressIndex < ItemsPanel.Children.Count && ItemsPanel.Children[_pressIndex] is FrameworkElement element)
		{
			element.Translation = new Vector3(screenX - _pressScreenX, 0f, 0f);
			element.Opacity = outside ? 0.35 : 0.7;
		}
	}

	internal void EndPress(int screenX, int screenY, nint releasedSurface)
	{
		bool surfaceMatches = releasedSurface == Hwnd
			// 触摸抬起时命中的窗口可能已经变成 0（前台切走 / 弹层刚收起）：
			// 只要落点还在底栏矩形里，就按"点在底栏上"处理，不能把这次点击吞掉。
			|| (releasedSurface == 0 && HitDock(screenX, screenY));
		if (!_touchPress) MovePress(screenX, screenY);
		int from = _pressIndex;
		var slot = _pressSlot;
		bool dragging = _dragging;
		bool held = _holdHandled;
		int to = _dragTarget;
		CancelPress();
		if (slot is null || from < 0 || from >= _slots.Count || !ReferenceEquals(slot, _slots[from])
			|| IsCollapsed || !IsWindowVisible(Hwnd)) return;

		if (held)
		{
			if (slot.Item.Kind == LaunchKind.Widget && surfaceMatches && SlotAt(screenX, screenY) == from
				&& GetWindowRect(Hwnd, out var rect))
			{
				DockPopupWindow.ShowMenu(slot.Item.Name,
					[new DockPopupEntry("从底栏移除", null, "", null, Run: () => DeleteDockWidget(slot))],
					AnchorXFor(rect, from), rect.Top);
			}
			return;
		}

		if (dragging)
		{
			if (slot is not { Start: false, Dynamic: false }) return;
			if (releasedSurface == 0 && IsOutsideDockForDelete(screenX, screenY)) RemoveResidentSlot(slot);
			else if (surfaceMatches && to > 0 && to < _slots.Count && to != from && !_slots[to].Dynamic
				&& (_slots[to].Item.Kind == LaunchKind.Widget) == (slot.Item.Kind == LaunchKind.Widget))
				ReorderDock(from, to);
			return;
		}

		var releaseIndex = SlotAt(screenX, screenY);
		DockHost.TraceInput($"end dock=0x{Hwnd:X} slot={from}/{releaseIndex} item={slot.Item.Name} surface=0x{releasedSurface:X}");
		if (surfaceMatches && releaseIndex == from) ActivateSlot(slot, from);
	}

	private int SlotAt(int screenX, int screenY)
	{
		if (!ItemsPanel.IsLoaded || !HitDock(screenX, screenY) || !GetWindowRect(Hwnd, out var rect)) return -1;
		var origin = ItemsOrigin();
		var scale = Scale;
		var x = (screenX - rect.Left) / scale - origin.X;
		var y = (screenY - rect.Top) / scale - origin.Y;
		if (y < 0 || y >= _iconSize + _indicatorExtra) return -1;

		for (int i = 0; i < _itemCount && i < _slots.Count; i++)
		{
			var left = SlotOffset(i);
			if (x >= left && x < left + _iconSize) return i;
		}
		return -1;
	}
	/// <summary>
	/// 打开一个格子对应的目标：开始菜单 / 托盘应用 / 已运行的窗口 / 应用组 / 文件夹 / 启动。
	/// 鼠标左键抬起与手柄 A 共用，保证两条输入通道行为完全一致。
	/// </summary>
	private void ActivateSlot(DockSlot? slot, int index)
	{
		if (slot is null) return;
		if (!ReferenceEquals(_pendingFolder, slot)) CancelFolderLoad();
		// Even a non-window action supersedes a previous attempt to take the foreground.
		DockHost.WindowActions.Cancel();
		if (slot.Item.Target == OverflowTarget)
		{
			ShowOverflow(index);
			return;
		}
		if (slot.Start)
		{
			OpenStartMenu();
			return;
		}
		if (slot.Item.Kind == LaunchKind.Tray)
		{
			_ = ToggleLaunchAsync(slot.Item);
			return;
		}
		if (slot.Item.Kind == LaunchKind.Widget)
		{
			// 性能组件：在桌面弹一个性能面板，而不是启动器内部的面板
			if (slot.Item.WidgetKind == WidgetKind.Performance)
			{
				ShowPerformanceDockPanel(index);
				return;
			}
			// 修改器/游戏存档依赖“当前正在玩的游戏”，先给桌面提示，避免点了像没反应
			if (slot.Item.WidgetKind is WidgetKind.Trainer or WidgetKind.Backup)
			{
				if (string.IsNullOrEmpty(TrainerService.LastExeName) || !TrainerService.IsGameRunning())
				{
					FloatingToastService.Show("未检测到游戏进程，请先运行游戏再点这个组件", warning: true);
					return;
				}
				if (!TrainerService.IsLastGameActuallyForeground())
				{
					FloatingToastService.Show("请先把游戏切到前台，再点这个组件", warning: true);
					return;
				}
			}
			// 其它组件：与主页磁贴同一套触发语义
			App.Main?.ActivateDockWidget(slot.Item);
			return;
		}
		if (slot.ExplorerGroup)
		{
			ActivateExplorerGroup(slot, index);
			return;
		}
		if (slot.RunningPid != 0 && AppWindows.IsWindowForProcess(slot.RunningWindow, slot.RunningPid))
		{
			_ = RunWindowActionAsync(slot.Item, token => LaunchService.ToggleKnownWindowAsync(slot.RunningWindow, slot.RunningPid, token));
			return;
		}
		if (slot.Window != IntPtr.Zero && IsWindowVisible(slot.Window))
		{
			_ = RunWindowActionAsync(slot.Item, token => LaunchService.ActivateWindowAsync(slot.Window, token));
			return;
		}
		if (slot.Item.Kind == LaunchKind.Group)
		{
			ShowGroupPopup(slot.Item, index);
			return;
		}
		if (slot.Item.Kind == LaunchKind.Folder && _folderExpand)
		{
			_ = ToggleFolderPopupAsync(slot);
			return;
		}
		ToggleLaunchAsync(slot.Item);
	}

	private void ActivateExplorerGroup(DockSlot slot, int index)
	{
		var windows = AppWindows.ExplorerWindows(_lastWindows).ToList();
		if (windows.Count > 1)
		{
			if (_previewIndex == index && DockPreviewHost.IsVisibleFor(Hwnd))
			{
				if (_previewPinned) HidePreview(animate: true);
				else _previewPinned = true;
				return;
			}

			ShowWindowPreview(slot, index, windows.Select(window => window.Handle).ToList(),
				pinned: true, selectionMode: false);
			return;
		}

		HidePreview();
		if (windows.Count == 1)
		{
			var window = windows[0];
			_ = RunWindowActionAsync(slot.Item, token => LaunchService.ToggleExplorerWindowAsync(window.Handle, window.Pid, token));
		}
		else
		{
			// Shell 负责在没有文件夹窗口时打开资源管理器。
			_ = RunWindowActionAsync(slot.Item, token => LaunchService.OpenExplorerAsync(slot.Item, token));
		}
	}

	/// <summary>性能组件在底栏点击：桌面弹层里直接切电源模式，不打开启动器。</summary>
	private void ShowPerformanceDockPanel(int index)
	{
		try
		{
			MainPage.BeginDockAction();
			if (App.Main is { } main)
			{
				// 复用主页按 Y 打开的那块完整性能面板，原样搬进独立桌面窗口
				main.OpenPerformanceFromDock();
				return;
			}
			GetWindowRect(Hwnd, out var rect);
			int anchorX = AnchorXFor(rect, index);
			var state = PerformanceService.GetState();
			int current = (int)state.Level;
			var list = new List<DockPopupEntry>();
			string[] names = ["节能", "均衡", "性能"];
			for (var i = 0; i < names.Length; i++)
			{
				int level = i;
				string label = $"{names[i]}{(current == i ? "（当前）" : "")}";
				list.Add(new DockPopupEntry(label, null, "", null, IsFolder: false, delegate
				{
					ApplyDockPerformanceLevel((PerformanceLevel)level);
				}));
			}
			if (!state.Available)
				list.Add(new DockPopupEntry("当前系统不支持电源模式", null, "", null, IsFolder: false, null));
			DockPopupWindow.ShowMenu("性能控制", list, anchorX, rect.Top);
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 性能面板失败：" + ex.Message);
		}
	}

	private async void ApplyDockPerformanceLevel(PerformanceLevel level)
	{
		try
		{
			var (ok, message) = await Task.Run(() => PerformanceService.ApplyLevel(level));
			FloatingToastService.Show(message, warning: !ok);
		}
		catch (Exception ex)
		{
			FloatingToastService.Show("切换性能模式失败：" + ex.Message, warning: true);
		}
	}

	private void ResetDragVisual(int index)
	{
		if (index >= 0 && index < ItemsPanel.Children.Count && ItemsPanel.Children[index] is FrameworkElement frameworkElement)
		{
			frameworkElement.Translation = new Vector3(0f, 0f, 0f);
			frameworkElement.Opacity = 1.0;
		}
	}

	private int IndexFromClientX(int clientX)
	{
		if (_itemCount <= 0)
		{
			return -1;
		}
		double scale = Scale;
		if (scale <= 0) return -1;
		double x = clientX / scale - ItemsOrigin().X;
		int best = 0;
		double bestDistance = double.MaxValue;
		for (var i = 0; i < _itemCount; i++)
		{
			double center = SlotOffset(i) + _iconSize / 2.0;
			double distance = Math.Abs(x - center);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = i;
			}
		}
		return best;
	}

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(nint hwnd, out RECT rect);

	[DllImport("user32.dll")]
	private static extern bool IsWindowVisible(nint hwnd);

	private void ReorderDock(int from, int to)
	{
		if (from < 0 || to < 0 || from >= _slots.Count || to >= _slots.Count || _slots[from].Start || _slots[to].Start || _slots[from].Item.Kind == LaunchKind.Tray || _slots[to].Item.Kind == LaunchKind.Tray || _slots[from].Dynamic || _slots[to].Dynamic)
		{
			return;
		}
		try
		{
			var source = _slots[from].Item;
			var target = _slots[to].Item;
			var items = ConfigService.Load();
			int sourceIndex = items.FindIndex(item => Matches(item, source));
			int targetIndex = items.FindIndex(item => Matches(item, target));
			if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex) return;

			var moved = items[sourceIndex];
			items.RemoveAt(sourceIndex);
			items.Insert(targetIndex, moved);
			ConfigService.Save(items);
			DockHost.RefreshItems();
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 保存排序失败：" + ex.Message);
		}

		static bool Matches(LaunchItem item, LaunchItem slot) => IsDockItem(item)
			&& item.Kind == slot.Kind && string.Equals(item.Name, slot.Name, StringComparison.Ordinal)
			&& string.Equals(item.Target, slot.Target, StringComparison.OrdinalIgnoreCase);
	}

	private async Task ReapplyLayoutAsync()
	{
		await Task.Delay(30);
		LayoutInvalidated?.Invoke();
	}

	private void UpdateMagnify(int index)
	{
		if (index != _magnifyIndex)
		{
			int magnifyIndex = _magnifyIndex;
			_magnifyIndex = index;
			if (magnifyIndex >= 0 && magnifyIndex < ItemsPanel.Children.Count && ItemsPanel.Children[magnifyIndex] is FrameworkElement frameworkElement)
			{
				Canvas.SetZIndex(frameworkElement, 0);
				ApplyMagnify(frameworkElement, inside: false);
			}
			if (index >= 0 && index < ItemsPanel.Children.Count && ItemsPanel.Children[index] is FrameworkElement frameworkElement2)
			{
				Canvas.SetZIndex(frameworkElement2, 100);
				ApplyMagnify(frameworkElement2, inside: true);
			}
		}
	}

	private void ApplyMagnify(FrameworkElement slot, bool inside)
	{
		float target = ((inside && _magnify) ? IconHoverScale : 1f);
		if (!inside && _pressVisual == slot && _pressFeedback)
		{
			target = 0.92f;
		}
		SetScaleSafe(slot, target);
	}

	private static void SetScaleSafe(FrameworkElement slot, float target)
	{
		Vector3 centerPoint = new Vector3((float)(slot.ActualWidth / 2.0), (float)(slot.ActualHeight / 2.0), 0f);
		try
		{
			Visual elementVisual = ElementCompositionPreview.GetElementVisual(slot);
			elementVisual.StopAnimation("Scale");
			elementVisual.StopAnimation("Opacity");
			elementVisual.CenterPoint = centerPoint;
			elementVisual.Scale = new Vector3(target, target, 1f);
			return;
		}
		catch
		{
		}
		try
		{
			slot.Scale = new Vector3(target, target, 1f);
			slot.CenterPoint = centerPoint;
		}
		catch
		{
		}
	}

	private DispatcherQueueTimer? _padPressTimer;
	private int _padPressIndex = -1;

	/// <summary>手柄 A 的按下反馈：复用鼠标按下的 0.92 缩放，约 110ms 后弹回。</summary>
	private void PlayPadPressFeedback(int index)
	{
		if (!_pressFeedback || index < 0 || index >= ItemsPanel.Children.Count) return;
		if (_padPressTimer is null)
		{
			_padPressTimer = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
			if (_padPressTimer is null) return;
			_padPressTimer.Interval = TimeSpan.FromMilliseconds(110);
			_padPressTimer.IsRepeating = false;
			_padPressTimer.Tick += delegate
			{
				_padPressTimer?.Stop();
				SetPressVisual(_padPressIndex, pressed: false);
				if (_padIndex >= 0) UpdateMagnify(_padIndex);
			};
		}
		_padPressIndex = index;
		SetPressVisual(index, pressed: true);
		_padPressTimer.Stop();
		_padPressTimer.Start();
	}

	private void SetPressVisual(int index, bool pressed)
	{
		if (_pressFeedback && index >= 0 && index < ItemsPanel.Children.Count && ItemsPanel.Children[index] is FrameworkElement frameworkElement)
		{
			_pressVisual = (pressed ? frameworkElement : null);
			SetScaleSafe(frameworkElement, pressed ? 0.92f : 1f);
		}
	}

	/// <summary>
	/// 点击打开应用，必要时在后台请求应用自行恢复托盘窗口。
	/// </summary>
	private Task LaunchAsync(LaunchItem item) =>
		RunWindowActionAsync(item, token => LaunchService.LaunchOrActivateAsync(item, token, fromDock: true));

	private Task ToggleLaunchAsync(LaunchItem item) =>
		RunWindowActionAsync(item, token => LaunchService.ToggleAsync(item, token));

	private async Task RunWindowActionAsync(LaunchItem item, Func<CancellationToken, Task<LaunchResult>> action)
	{
		LightIndicator(item.Target);
		KickScan();
		try
		{
			await DockHost.WindowActions.RunAsync(async token =>
			{
				var result = await action(token);
				if (token.IsCancellationRequested || result.Success || result.Message.Length == 0) return;
				_dispatcher?.TryEnqueue(() =>
				{
					if (token.IsCancellationRequested) return;
					DebugLog.Write("[底栏] 切换应用：" + result.Message);
					FloatingToastService.Show(result.Message, warning: true);
				});
			});
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 切换失败：" + ex.Message);
		}
	}

	private void SetCollapsed(bool collapsed)
	{
		if (collapsed && (DockPopupWindow.IsOpen || DockPreviewHost.IsVisible)) return;
		if (IsCollapsed != collapsed)
		{
			IsCollapsed = collapsed;
			if (collapsed)
			{
				CancelPress();
				_hoverIndex = -1;
				HidePreview();
				ClearGamepadSelection();
			}
			CollapsedChanged?.Invoke();
			UpdateWatch();
		}
	}

	private void UpdateWatch()
	{
		if (!_visible || !_autoHide || !IsCollapsed)
		{
			_watchTimer?.Stop();
			return;
		}
		if ((object)_watchTimer == null)
		{
			_watchTimer = new DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(150.0)
			};
			_watchTimer.Tick += OnWatchTick;
		}
		if (!_watchTimer.IsEnabled) _watchTimer.Start();
	}

	private void OnWatchTick(object? sender, object e)
	{
		if (!_visible || !_autoHide || !IsCollapsed || !GetCursorPos(out var point)) return;
		int num = (int)Math.Round(6.0 * Scale) + 2;
		if (point.X >= _x && point.X <= _x + _w && point.Y >= _y && point.Y <= _y + num)
			SetCollapsed(collapsed: false);
	}

	private void HookDrop()
	{
		DockDropTarget.DockDropTargetHandler = delegate(List<string> files)
		{
			_dispatcher?.TryEnqueue(delegate
			{
				AddDroppedFiles(files);
			});
		};
		Task.Delay(1500).ContinueWith((Task _) => _dispatcher?.TryEnqueue(delegate
		{
			try
			{
				DockDropTarget.Attach(Hwnd);
				DockNativeTouch.Attach(Hwnd);
			}
			catch (Exception ex)
			{
				DebugLog.Write("[底栏] 注册拖放失败：" + ex.Message);
			}
		}));
	}

	private void AddDroppedFiles(List<string> files)
	{
		try
		{
			List<LaunchItem> list = ConfigService.Load();
			int num = 0;
			foreach (string file in files)
			{
				if (string.IsNullOrWhiteSpace(file))
				{
					continue;
				}
				LaunchKind kind;
				if (Directory.Exists(file))
				{
					kind = LaunchKind.Folder;
				}
				else if (file.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
				{
					kind = LaunchKind.Url;
				}
				else
				{
					if (!File.Exists(file))
					{
						continue;
					}
					kind = LaunchKind.App;
				}
				list.Add(new LaunchItem
				{
					Name = Path.GetFileNameWithoutExtension(file),
					Target = file,
					Kind = kind,
					// 拖进底栏的条目只属于底栏，不再出现在启动器主页
					LauncherHidden = true
				});
				num++;
			}
			if (num != 0)
			{
				ConfigService.Save(list);
				RebuildAsync();
				ReapplyLayoutAsync();
				DebugLog.Write($"[底栏] 拖入已添加 {num} 个条目");
			}
		}
		catch (Exception ex)
		{
			DebugLog.Write("[底栏] 处理拖入失败：" + ex.Message);
		}
	}

	private void ApplyChrome()
	{
		nint hwnd = Hwnd;
		if (hwnd != IntPtr.Zero)
		{
			long num = ((IntPtr)GetWindowLongPtr(hwnd, -16)).ToInt64();
			num &= -13565953;
			num |= 0x80000000u;
			SetWindowLongPtr(hwnd, -16, (nint)num);
			long num2 = ((IntPtr)GetWindowLongPtr(hwnd, -20)).ToInt64();
			SetWindowLongPtr(hwnd, -20, (nint)(num2 | 0x80 | 0x8000000));
			SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 55u);
			int value = 2;
			DwmSetWindowAttribute(hwnd, 33, ref value, 4);
			base.SystemBackdrop = new AlwaysActiveAcrylicBackdrop();
		}
	}

	private static nint GetWindowLongPtr(nint hwnd, int index)
	{
		if (IntPtr.Size != 8)
		{
			return GetWindowLong32(hwnd, index);
		}
		return GetWindowLongPtr64(hwnd, index);
	}

	private static nint SetWindowLongPtr(nint hwnd, int index, nint value)
	{
		if (IntPtr.Size != 8)
		{
			return SetWindowLong32(hwnd, index, ((IntPtr)value).ToInt32());
		}
		return SetWindowLongPtr64(hwnd, index, value);
	}

	[DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
	private static extern int GetWindowLong32(nint hwnd, int index);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	private static extern nint GetWindowLongPtr64(nint hwnd, int index);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
	private static extern int SetWindowLong32(nint hwnd, int index, int value);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
	private static extern nint SetWindowLongPtr64(nint hwnd, int index, nint value);

	[DllImport("user32.dll")]
	private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

	[DllImport("dwmapi.dll")]
	private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

	[DllImport("user32.dll")]
	private static extern uint GetDpiForWindow(nint hwnd);

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out POINT point);
}


