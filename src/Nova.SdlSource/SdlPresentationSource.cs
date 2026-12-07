using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using JetBrains.Annotations;
using Nova.Geometry;
using Nova.Host;
using Nova.Mil;
using Nova.Sdl;
using Nova.Vulkan;

namespace Nova.SdlSource;

/// <summary>
/// SDL3 <see cref="PresentationSource"/>. Constructed from
/// <see cref="HwndSourceParameters"/> so <c>Window.CreateSourceWindow</c>
/// can swap <c>new HwndSource</c> for this type.
/// </summary>
/// <summary>
/// The chrome hit-test classification for a window point, mirroring the SDL hit-test
/// regions (drag, the 8 resize edges/corners, normal). Declared here so PresentationFramework
/// (which cannot reference Nova.Sdl under Arcade's disabled transitive project refs) can
/// drive <see cref="SdlPresentationSource.ConfigureChrome"/>.
/// </summary>
public enum ChromeHitTestRegion
{
    Normal = 0,
    Draggable = 1,
    ResizeTopLeft = 2,
    ResizeTop = 3,
    ResizeTopRight = 4,
    ResizeRight = 5,
    ResizeBottomRight = 6,
    ResizeBottom = 7,
    ResizeBottomLeft = 8,
    ResizeLeft = 9,
}

[PublicAPI]
public sealed class SdlPresentationSource : PresentationSource, IDisposable, IMouseInputProvider, IKeyboardInputProvider
{
    private const int WM_ACTIVATE = 0x0006;
    private const int WM_ACTIVATEAPP = 0x001C;
    private const int SdlKeyEscape = 27;

    /// <summary>
    /// Raised when process-wide application activation changes (mirroring Win32
    /// <c>WM_ACTIVATEAPP</c> delivered to <c>Application</c>'s parking window on Windows).
    /// </summary>
    public static event EventHandler<AppActivationEventArgs>? AppActivationChanged;

    private SizeToContent StoredSizeToContent { get; set; } = SizeToContent.Manual;

    private InputProviderSite? InputSite { get; set; }

    private readonly List<HwndSourceHook> _hooks = [];
    private List<string>? _pendingDropFiles;
    private string? _pendingDropText;
    private Nova.Geometry.Point _lastDropPosition;
    private SdlTextComposition? _activeComposition;
    private static IntraAppDragContext? s_activeIntraAppDrag;

    private DpiScale _currentDpiScale = new(1, 1);
    private bool _isMaximizedOrMinimized;
    private (int X, int Y, int Width, int Height)? _restoreBounds;
    private bool _dragMoveActive;
    private Nova.Geometry.Point _dragMoveLastGlobal;
    private bool _dragMoveCaptured;

    /// <summary>Raised when SDL3 delivers an IME composition/preedit update (<c>SDL_EVENT_TEXT_EDITING</c>).</summary>
    public event EventHandler<TextEditingEventArgs>? TextEditing;

    private System.Windows.Size? _lastAutoResizedDeviceSize;

    private static readonly Lock s_registryGate = new();
    private static readonly Dictionary<IntPtr, SdlPresentationSource> s_sourcesByWindow = [];

    // Process-wide application activation (WM_ACTIVATEAPP semantics): true while some
    // window of this process holds keyboard focus. Driven by SDL focus events + the
    // SDL_GetKeyboardFocus query — see the WindowFocusGained/Lost dispatch cases.
    private static bool s_appActivated;

    // Debounced deactivation (see WindowFocusLost): a pending check that no window of
    // this process holds focus. Cancelled by any WindowFocusGained; fires ~100ms after
    // the last FOCUS_LOST if focus genuinely left the process (a real app switch).
    private static DispatcherTimer? s_deactivationTimer;
    private static SdlPresentationSource? s_deactivationSource;

    static SdlPresentationSource()
    {
        // Register the Linux dispatcher message-loop hooks once. WindowsBase's
        // Dispatcher cannot reference Nova.SdlSource (reference cycle), so the
        // step (block on SDL + dispatch), the present action (render every
        // attached frame), and the wake signal (SDL user event pushed on
        // cross-thread BeginInvoke) are injected at type-load. Until this type
        // loads (the first window is created), the Dispatcher falls back to its
        // BCL wake event, which is fine — the window is created by a queued
        // operation before the first pump matters.
        if (!OperatingSystem.IsWindows())
        {
            Dispatcher.RegisterLinuxEventLoop(
                static timeoutMs => PumpStep(timeoutMs),
                static () => PresentAll(),
                static () => SdlHost.PushWakeEvent());

            RegisterDragLoop();
        }
    }

    // The managed intra-app drag loop (DragDrop.DoDragDrop on Linux, patch
    // 0050): PresentationCore cannot reference Nova.SdlSource, so the loop is
    // injected here.
    private static void RegisterDragLoop()
    {
        System.Windows.DragDrop.LinuxDragLoop = RunManagedDragLoop;
    }

    private static DragDropEffects RunManagedDragLoop(DependencyObject dragSource, IDataObject data, DragDropEffects allowedEffects)
    {
        return PresentationSource.FromDependencyObject(dragSource) is not SdlPresentationSource source ||
               source.CompositionTarget.RootVisual is not System.Windows.UIElement root
            ? DragDropEffects.None
            : source.RunIntraAppDragLoop(root, dragSource, data, allowedEffects);
    }

    private DragDropEffects RunIntraAppDragLoop(System.Windows.UIElement root, DependencyObject dragSource, IDataObject data, DragDropEffects allowedEffects)
    {
        var frame = new DispatcherFrame();
        var context = new IntraAppDragContext(this, root, dragSource, data, allowedEffects, frame);
        s_activeIntraAppDrag = context;
        bool captured = Frame.Window is not null && !Frame.Window.IsMouseCaptured;
        if (captured)
        {
            Frame.Window!.CaptureMouse(true);
        }

        try
        {
            // Re-enter the dispatcher message loop (the registered PumpStep) for
            // the drag: subsequent SDL mouse events arrive at Dispatch and are
            // routed to the active context instead of the input pipeline.
            Dispatcher.PushFrame(frame);
            return context.Effect;
        }
        finally
        {
            if (captured)
            {
                Frame.Window?.CaptureMouse(false);
            }

            if (ReferenceEquals(s_activeIntraAppDrag, context))
            {
                s_activeIntraAppDrag = null;
            }
        }
    }

    public SdlPresentationSource(HwndSourceParameters parameters)
        : this(CreateWindowFrame(parameters))
    {
        // The Window puts its WindowFilterMessage (WM_CLOSE → Closing/Close) into the
        // parameters; HwndSource registers it during creation. The SDL source must do
        // the same or the close-requested hook chain is empty and the compositor's
        // close button never reaches the WPF window.
        if (parameters.HwndSourceHook is { } hook)
        {
            AddHook(hook);
        }

        if (!parameters.HasAssignedSize)
        {
            // Mirror HwndSource: a source created without an assigned size sizes itself to
            // its root visual and raises AutoResized as layout changes it.
            StoredSizeToContent = SizeToContent.WidthAndHeight;
        }
    }

    /// <summary>
    /// Creates an SDL popup window (menu or tooltip) parented to <paramref name="owner"/>'s
    /// window, sharing its SDL host and Vulkan device. Used by <c>PopupSecurityHelper</c>
    /// on Linux in place of <c>new HwndSource(param)</c>. The <c>bool</c> overload exists so
    /// PresentationFramework (which cannot reference <c>Nova.Sdl</c> under Arcade's disabled
    /// transitive project references) can build popups without naming <see cref="PopupKind"/>.
    /// </summary>
    /// <param name="parameters">Popup window parameters; <c>PositionX/PositionY</c> are screen coordinates.</param>
    /// <param name="owner">The presentation source of the window the popup is attached to (placement target's source).</param>
    /// <param name="tooltip"><c>true</c> for a tooltip popup (input pass-through), <c>false</c> for a menu popup.</param>
    public SdlPresentationSource(HwndSourceParameters parameters, SdlPresentationSource owner, bool tooltip)
        : this(parameters, owner, tooltip ? PopupKind.Tooltip : PopupKind.PopupMenu)
    {
    }

    /// <summary>
    /// Creates an SDL popup window (menu or tooltip) parented to <paramref name="owner"/>'s
    /// window, sharing its SDL host and Vulkan device. Used by <c>PopupSecurityHelper</c>
    /// on Linux in place of <c>new HwndSource(param)</c>.
    /// </summary>
    /// <param name="parameters">Popup window parameters; <c>PositionX/PositionY</c> are screen coordinates.</param>
    /// <param name="owner">The presentation source of the window the popup is attached to (placement target's source).</param>
    /// <param name="popupKind">Popup window kind; <see cref="PopupKind.Tooltip"/> is inherently input pass-through.</param>
    public SdlPresentationSource(HwndSourceParameters parameters, SdlPresentationSource owner, PopupKind popupKind)
        : this(CreatePopupFrame(parameters, owner, popupKind))
    {
        ArgumentNullException.ThrowIfNull(owner);
        Owner = owner;
        if (parameters.HwndSourceHook is { } hook)
        {
            AddHook(hook);
        }

        if (!parameters.HasAssignedSize)
        {
            StoredSizeToContent = SizeToContent.WidthAndHeight;
        }
    }

    internal SdlPresentationSource(CompositionFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Frame = frame;
        if (Frame.Window is { DisplayScale: > 0 } initWindow)
        {
            _currentDpiScale = new DpiScale(initWindow.DisplayScale, initWindow.DisplayScale);
        }

        CompositionTarget = new SdlCompositionTarget(Frame);
        Handle = Frame.Window?.Handle.Value ?? IntPtr.Zero;
        if (Handle != IntPtr.Zero)
        {
            RegisterSource(this);
        }

        IsActive = Frame.Window is not null;
        AddSource();
        InputSite = InputManager.Current.RegisterInputProvider(this);

    }

    /// <summary>
    /// Backing composition frame. Internal so PresentationFramework does not need a
    /// <c>Nova.Host</c> reference (Arcade disables transitive project refs).
    /// </summary>
    internal CompositionFrame Frame { get; private set; }

    /// <summary>
    /// The source this popup is parented to, or <c>null</c> for a top-level source.
    /// </summary>
    public SdlPresentationSource? Owner { get; }

    public IntPtr Handle { get; private set; }

    public bool IsActive { get; private set; }

    public int PixelLeft => Frame.Window is { } window ? (int)window.Position.X : 0;

    public int PixelTop => Frame.Window is { } window ? (int)window.Position.Y : 0;

    public int PixelWidth => Frame.Window?.PixelSize.Width ?? 0;

    public int PixelHeight => Frame.Window?.PixelSize.Height ?? 0;

    /// <summary>
    /// Whether this source's window was created with per-pixel opacity
    /// (<c>HwndSourceParameters.UsesPerPixelOpacity</c>, set by
    /// <c>Window.AllowsTransparency</c>): the SDL window carries
    /// <c>SDL_WINDOW_TRANSPARENT</c> and the swapchain composites with a non-opaque
    /// (premultiplied) alpha mode. Mirrors <see cref="HwndSource.UsesPerPixelOpacity"/>.
    /// </summary>
    public bool UsesPerPixelOpacity => Frame.Window?.Options.Transparent ?? false;

    public void SetBounds(int x, int y, int width, int height, bool move, bool resize)
    {
        SdlWindow? window = Frame.Window;
        if (window is null)
        {
            return;
        }

        if (move)
        {
            window.SetPosition(x, y);
        }

        if (resize && width > 0 && height > 0)
        {
            window.SetPixelSize(width, height);
            // The swapchain presenter tracks the window size; without this the presenter
            // keeps the size it was created at (1×1 for popups, whose HwndSourceParameters
            // default width/height is 1). The main window relies on SDL WindowResized
            // events; popups are positioned programmatically via SetBounds.
            Frame.ResizePresenter(window.PixelSize);
            if (IsLayoutActive() && StoredSizeToContent != SizeToContent.WidthAndHeight)
            {
                SetLayoutSize();
            }
        }

        if (!_isMaximizedOrMinimized && GetPlacement(out int rx, out int ry, out int rw, out int rh))
        {
            _restoreBounds = (rx, ry, rw, rh);
        }
    }

    public bool GetRestorePlacement(out int x, out int y, out int width, out int height)
    {
        if (_isMaximizedOrMinimized && _restoreBounds is { } saved)
        {
            (x, y, width, height) = saved;
            return true;
        }

        return GetPlacement(out x, out y, out width, out height);
    }

    public void SetRestorePlacement(int x, int y, int width, int height)
    {
        _restoreBounds = (x, y, width, height);
        if (!_isMaximizedOrMinimized)
        {
            SetBounds(x, y, width, height, move: true, resize: true);
        }
    }

    public void BeginDragMove()
    {
        if (DisposedFlag || Frame.Window is not { } window)
        {
            return;
        }

        _dragMoveActive = true;
        _dragMoveLastGlobal = Frame.Host?.GetGlobalMousePosition() ?? window.Position;
        if (!window.IsMouseCaptured)
        {
            window.CaptureMouse(true);
            _dragMoveCaptured = true;
        }
    }

    private void EndDragMove()
    {
        if (!_dragMoveActive)
        {
            return;
        }

        _dragMoveActive = false;
        if (_dragMoveCaptured)
        {
            _dragMoveCaptured = false;
            Frame.Window?.CaptureMouse(false);
        }
    }

    public void Show()
    {
        Frame.Window?.Show();
    }

    /// <summary>
    /// Registers a virtual message hook, mirroring <c>HwndSource.AddHook</c>. Hooks are
    /// invoked in reverse registration order when a window event is translated to a
    /// Win32-style message (<see cref="DispatchMessageHook"/>). Popup uses this for
    /// <c>WM_ACTIVATEAPP</c> (close on app deactivate) and <c>WM_WINDOWPOSCHANGING</c>.
    /// </summary>
    public void AddHook(HwndSourceHook hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ObjectDisposedException.ThrowIf(DisposedFlag, this);
        _hooks.Add(hook);
    }

    /// <summary>Removes a hook added with <see cref="AddHook"/>.</summary>
    public void RemoveHook(HwndSourceHook hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        _ = _hooks.Remove(hook);
    }

    /// <summary>
    /// Invokes the registered hooks for a Win32-style message, mirroring
    /// <c>HwndSource</c>'s hook dispatch. Returns the first non-zero result; hooks may
    /// mark the message handled.
    /// </summary>
    public IntPtr DispatchMessageHook(int message, IntPtr wParam, IntPtr lParam)
    {
        return DispatchMessageHookCore(message, wParam, lParam, out _);
    }

    internal IntPtr DispatchMessageHookCore(int message, IntPtr wParam, IntPtr lParam, out bool handled)
    {
        IntPtr result = IntPtr.Zero;
        handled = false;
        HwndSourceHook[] snapshot = [.. _hooks];
        for (int i = snapshot.Length - 1; i >= 0; i--)
        {
            bool hookHandled = false;
            IntPtr hookResult = snapshot[i](Handle, message, wParam, lParam, ref hookHandled);
            if (hookResult != IntPtr.Zero)
            {
                result = hookResult;
            }

            if (hookHandled)
            {
                handled = true;
                break;
            }
        }

        return result;
    }

    public void Hide()
    {
        Frame.Window?.Hide();
    }

    /// <summary>
    /// Starts the deactivation debounce: report WM_ACTIVATEAPP(0) only if, ~100ms from
    /// now, no window of this process still holds keyboard focus. The grace window covers
    /// an intra-process focus hand-off (owner → just-opened popup) whose focus-lost and
    /// focus-gained arrive in separate compositor round-trips; a genuine switch to
    /// another application leaves no window focused and is reported after the window.
    /// </summary>
    private static void ScheduleDeactivation(SdlPresentationSource source)
    {
        if (s_deactivationTimer is not null)
        {
            return;
        }

        s_deactivationSource = source;
        s_deactivationTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        s_deactivationTimer.Tick += static (_, _) => ConfirmDeactivation();
        s_deactivationTimer.Start();
    }

    /// <summary>Cancels a pending deactivation report (some window of this process regained focus).</summary>
    private static void CancelDeactivation()
    {
        s_deactivationTimer?.Stop();
        s_deactivationTimer = null;
        s_deactivationSource = null;
    }

    private static void ConfirmDeactivation()
    {
        SdlPresentationSource? source = s_deactivationSource;
        s_deactivationTimer = null;
        s_deactivationSource = null;
        if (!s_appActivated || source is null)
        {
            return;
        }

        // Deliver on the source that lost focus; if it was disposed meanwhile (the menu
        // closed by another path), fall back to any live source so Application.OnDeactivated
        // and popup auto-close still see the app-level deactivation.
        SdlPresentationSource? deliver = source.DisposedFlag ? FirstLiveSource() : source;
        if (deliver is null)
        {
            s_appActivated = false;
            return;
        }

        if (deliver.Frame.Host is not { } host)
        {
            s_appActivated = false;
            return;
        }

        // Confirm: still no window of this process holds focus.
        if (host.HasKeyboardFocus())
        {
            return;
        }

        s_appActivated = false;

        // Windows delivers WM_ACTIVATEAPP to EVERY top-level window of the process:
        // popups register their close-on-deactivate hook (PopupFilterMessage) on their
        // own SDL source, and child-popup security hooks live on the owner's source —
        // delivering only to the focus-losing window leaves an open popup behind.
        List<SdlPresentationSource> live = [];
        lock (s_registryGate)
        {
            foreach (SdlPresentationSource candidate in s_sourcesByWindow.Values)
            {
                if (!candidate.DisposedFlag)
                {
                    live.Add(candidate);
                }
            }
        }

        foreach (SdlPresentationSource recipient in live)
        {
            _ = recipient.DispatchMessageHook(WM_ACTIVATEAPP, IntPtr.Zero, IntPtr.Zero);
        }

        // Popups that survive the deactivation (StaysOpen=true) must still stop
        // floating above the other application: hide the popup surfaces with the
        // rest of the window group (Windows stacking parity — see SetPopupsVisible).
        SetPopupsVisible(false);
        AppActivationChanged?.Invoke(null, new AppActivationEventArgs(isActivated: false));
    }

    private static SdlPresentationSource? FirstLiveSource()
    {
        lock (s_registryGate)
        {
            foreach (SdlPresentationSource source in s_sourcesByWindow.Values)
            {
                if (!source.DisposedFlag && !source.IsClosing)
                {
                    return source;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The source that should own a modal dialog: the keyboard-focused window's source, or
    /// any live source. Returns <see langword="null"/> when no window exists (a dialog
    /// cannot run then — the SDL dialog callback needs the event pump, which only a live
    /// window drives).
    /// </summary>
    public static SdlPresentationSource? FromActiveWindow()
    {
        lock (s_registryGate)
        {
            foreach (SdlPresentationSource source in s_sourcesByWindow.Values)
            {
                if (source.DisposedFlag)
                {
                    continue;
                }

                if (source.Frame.Host?.HasKeyboardFocus() == true)
                {
                    return source;
                }
            }
        }

        return FirstLiveSource();
    }

    /// <summary>
    /// One pass of the Linux dispatcher message loop (registered via
    /// <see cref="Dispatcher.RegisterLinuxEventLoop"/>): block up to
    /// <paramref name="timeoutMs"/> (negative = unbounded) for SDL input and
    /// dispatch queued events to their sources. Presenting is the dispatcher
    /// loop's job — it calls the registered present action only after a drain
    /// that ran Render-priority+ work — so an idle app performs no presents.
    /// Always returns true — the loop exits only when
    /// <c>DispatcherFrame.Continue</c> goes false (Application shutdown), never
    /// from a pump-side condition.
    /// </summary>
    private static bool PumpStep(int timeoutMs)
    {
        SdlPresentationSource? source = FirstLiveSource();
        if (source is null)
        {
            // No window yet (or all disposed): nothing to wait on. The dispatcher
            // drains the queue each pass; a bounded yield keeps the pre-window
            // phase responsive without spinning.
            System.Threading.Thread.Sleep(timeoutMs < 0 ? 15 : Math.Min(timeoutMs, 15));
            return true;
        }

        if (source.Frame.WaitEventTimeout(timeoutMs, out SdlEvent ev))
        {
            // Dispatch each queued event against a FRESH layout: a fast drag batches
            // several motion events per loop pass, and the stock layout update runs in
            // the render message — a control whose next event consumes positions
            // against the previous event's un-applied arrange (the Slider thumb's
            // drag-delta feedback) oscillates: the WPFGallery "simple slider" value
            // flickered 100<->0 on fast drags. UpdateLayout is a no-op when the
            // LayoutManager has nothing pending.
            while (true)
            {
                source.Dispatch(ev);

                // If dispatching closed/disposed this source, switch to any remaining
                // live source so queued events for other windows continue pumping.
                if (source.DisposedFlag || source.IsClosing)
                {
                    source = FirstLiveSource();
                    if (source is null)
                    {
                        break;
                    }
                }
                else if (source.CompositionTarget.RootVisual is System.Windows.UIElement root)
                {
                    root.UpdateLayout();
                }

                if (!source.TryPump(out SdlEvent next))
                {
                    break;
                }

                ev = next;
            }
        }
        else if (source.IsClosing)
        {
            // A quit or this window's close-requested was consumed: there is
            // nothing left to pump from this frame. Yield (never busy-spin).
            System.Threading.Thread.Sleep(timeoutMs < 0 ? 15 : Math.Min(timeoutMs, 15));
        }

        return true;
    }

    /// <summary>
    /// Brings the window above other windows and requests input focus. No-op when the SDL video
    /// driver does not implement it (e.g. offscreen). Named <c>BringToFront</c> because CA1030
    /// flags any public method whose name starts with "raise".
    /// </summary>
    public void BringToFront()
    {
        Frame.Window?.BringToFront();
    }

    /// <summary>Requests that the window be minimized. No-op when the SDL video driver does not implement it.</summary>
    public void Minimize()
    {
        Frame.Window?.Minimize();
    }

    /// <summary>Requests that the window be maximized. No-op when the SDL video driver does not implement it.</summary>
    public void Maximize()
    {
        Frame.Window?.Maximize();
    }

    /// <summary>Requests that a minimized or maximized window be restored. No-op when the SDL video driver does not implement it.</summary>
    public void Restore()
    {
        Frame.Window?.Restore();
    }

    /// <summary>
    /// Sets the owner (parent) of this window; <c>null</c> removes the owner. Maps to
    /// <c>SDL_SetWindowParent</c> on the backing window.
    /// </summary>
    public void SetOwner(SdlPresentationSource? owner)
    {
        Frame.Window?.SetParent(owner?.Frame.Window);
    }

    /// <summary>
    /// Gets the window placement (screen position and pixel size) from the backing SDL window.
    /// Returns <c>false</c> when there is no backing window.
    /// </summary>
    public bool GetPlacement(out int x, out int y, out int width, out int height)
    {
        if (Frame.Window is { } window)
        {
            x = (int)window.Position.X;
            y = (int)window.Position.Y;
            width = window.PixelSize.Width;
            height = window.PixelSize.Height;
            return true;
        }

        x = 0;
        y = 0;
        width = 0;
        height = 0;
        return false;
    }

    /// <summary>Current global mouse position in screen coordinates from the SDL host, or (0,0) with no host.</summary>
    public System.Windows.Point GetGlobalMousePosition()
    {
        Nova.Geometry.Point position = Frame.Host?.GetGlobalMousePosition() ?? Nova.Geometry.Point.Origin;
        return new System.Windows.Point(position.X, position.Y);
    }

    /// <summary>True when the backing window is an SDL popup (menu/tooltip) rather than a regular window.</summary>
    public bool IsPopupWindow => Frame.Window?.IsPopup ?? false;

    /// <summary>The composition target resource handle this source's frame rasterizes (diagnostic).</summary>
    public uint FrameTargetHandle => Frame.TargetHandle;

    /// <summary>True after SDL quit or close-requested.</summary>
    public bool IsClosing => Frame.Closing;

    /// <summary>Pump one SDL event and map it. Returns false when the queue is empty or closing.</summary>
    public bool TryPump(out SdlEvent ev)
    {
        return Frame.TryPump(out ev);
    }

    /// <summary>
    /// Rasterizes ONLY this source's own frame onto its presenter. A popup/child source is
    /// a separate frame; presenting the main source does not render popups. To render every
    /// live frame in one pass — the app-loop contract — call the static
    /// <see cref="PresentAll"/> instead. <c>Present</c> is kept frame-local so a
    /// multi-window loop that presents each source in turn renders every frame exactly once
    /// per iteration (a loop of N sources calling <c>Present()</c> must not multiply GPU
    /// work by N).
    /// </summary>
    public void Present()
    {
        ObjectDisposedException.ThrowIf(DisposedFlag, this);
        Frame.Present();
    }

    /// <summary>
    /// Rasterizes every live composition frame attached to the shared channel set — this
    /// source's window, any popup/tooltip windows, and any other top-level windows in the
    /// process. The host/app loop calls this ONCE per iteration (typically with the main
    /// source's <c>TryPump</c>/<c>Dispatch</c> loop), instead of calling each source's
    /// <see cref="Present"/> in turn; the popup frames' present callbacks are only
    /// reachable through the shared DuceRuntime binding table, so a loop that presents only
    /// the main source would leave popups unrendered.
    /// </summary>
    public static void PresentAll()
    {
        DuceRuntime.Present();
    }

    /// <summary>
    /// Opts this window's presenter into pixel readback (see
    /// <c>IVulkanPresenter.EnableReadback</c>). A no-op for offscreen presenters.
    /// </summary>
    public void EnableReadback()
    {
        Frame.Presenter.EnableReadback();
    }

    /// <summary>Returns the most recently rendered frame as R,G,B,A bytes (see <c>IVulkanPresenter.ReadbackRgba</c>).</summary>
    public ReadOnlyMemory<byte> ReadbackRgba()
    {
        return Frame.Presenter.ReadbackRgba();
    }

    public event EventHandler? Disposed;

    public event EventHandler? SizeToContentChanged;

    /// <summary>Mirrors <c>HwndSource.AutoResized</c>: raised when the source resizes itself to its content.</summary>
    public event AutoResizedEventHandler? AutoResized;

    /// <summary>Mirrors <c>HwndSource.DpiChanged</c>: raised when the window's display scale changes.</summary>
    public event HwndDpiChangedEventHandler? DpiChanged;

    public SizeToContent SizeToContent
    {
        get => StoredSizeToContent;
        set
        {
            if (StoredSizeToContent == value)
            {
                return;
            }

            StoredSizeToContent = value;
            SizeToContentChanged?.Invoke(this, EventArgs.Empty);
            if (IsLayoutActive())
            {
                SetLayoutSize();
            }
        }
    }

    private bool DisposedFlag { get; set; }

    private Visual? StoredRoot { get; set; }

    public override bool IsDisposed => DisposedFlag;

    public override Visual RootVisual
    {
        get => StoredRoot ?? null!;
        set
        {
            if (StoredRoot == value)
            {
                return;
            }

            Visual? old = StoredRoot;
            if (value is not null)
            {
                StoredRoot = value;
                if (value is UIElement newRoot)
                {
                    newRoot.LayoutUpdated += OnLayoutUpdated;
                }

                CompositionTarget.RootVisual = value;
                UIElement.PropagateResumeLayout(null, value);
            }
            else
            {
                StoredRoot = null;
                CompositionTarget.RootVisual = null;
            }

            if (old is not null)
            {
                if (old is UIElement oldRoot)
                {
                    oldRoot.LayoutUpdated -= OnLayoutUpdated;
                }

                UIElement.PropagateSuspendLayout(old);
            }

            RootChanged(old, StoredRoot);
            if (IsLayoutActive())
            {
                SetLayoutSize();
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new DispatcherOperationCallback(FireContentRendered), this);
            }
            else
            {
                InputManager.SafeCurrentNotifyHitTestInvalidated();
            }
        }
    }

    public new SdlCompositionTarget CompositionTarget { get; private set; }

    protected override CompositionTarget GetCompositionTargetCore()
    {
        return CompositionTarget;
    }

    internal override IInputProvider GetInputProvider(Type inputDevice)
    {
        return inputDevice == typeof(MouseDevice) || inputDevice == typeof(KeyboardDevice)
            ? this
            : null!;
    }

    private bool IsLayoutActive()
    {
        return StoredRoot is UIElement && !CompositionTarget.IsDisposed;
    }

    private void SetLayoutSize()
    {
        if (StoredRoot is not UIElement root)
        {
            return;
        }

        root.InvalidateMeasure();
        System.Windows.Size constraint;
        if (StoredSizeToContent == SizeToContent.WidthAndHeight)
        {
            constraint = new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity);
        }
        else
        {
            System.Windows.Size fromSource = SizeFromSource();
            constraint = new System.Windows.Size(
                StoredSizeToContent == SizeToContent.Width ? double.PositiveInfinity : fromSource.Width,
                StoredSizeToContent == SizeToContent.Height ? double.PositiveInfinity : fromSource.Height);
        }

        root.Measure(constraint);
        System.Windows.Size arrange;
        if (StoredSizeToContent == SizeToContent.WidthAndHeight)
        {
            arrange = root.DesiredSize;
        }
        else
        {
            System.Windows.Size fromSource = SizeFromSource();
            arrange = StoredSizeToContent switch
            {
                SizeToContent.Manual => fromSource,
                SizeToContent.Width => new System.Windows.Size(root.DesiredSize.Width, fromSource.Height),
                SizeToContent.Height => new System.Windows.Size(fromSource.Width, root.DesiredSize.Height),
                SizeToContent.WidthAndHeight => root.DesiredSize,
                _ => fromSource
            };
        }

        root.Arrange(new System.Windows.Rect(new System.Windows.Point(), arrange));
        root.UpdateLayout();

        if (Frame.Window is { } layoutWindow && layoutWindow.Options.Popup != PopupKind.None)
        {
            // Popups are created hidden and must be mapped at their content size: Wayland
            // xdg_popup sizes are decided when the surface is mapped, and the WPF popup
            // machinery never applies a size on Linux (SetPopupPos is position-only). Size
            // the SDL window and its presenter to the laid-out content synchronously, so
            // Popup.ShowWindow maps a correctly-sized popup with no oversized flash. This
            // covers the real popup AND the plain-window fallback used by drivers without
            // popup support (the fallback keeps Popup in its WindowOptions).
            System.Windows.Point desiredDevice = CompositionTarget.TransformToDevice.Transform((System.Windows.Point)arrange);
            int popupWidth = Math.Max(1, (int)Math.Round(desiredDevice.X));
            int popupHeight = Math.Max(1, (int)Math.Round(desiredDevice.Y));
            if (popupWidth != layoutWindow.PixelSize.Width || popupHeight != layoutWindow.PixelSize.Height)
            {
                layoutWindow.SetPixelSize(popupWidth, popupHeight);
                Frame.ResizePresenter(layoutWindow.PixelSize);
            }
        }
        else if (Frame.Window is { } topWindow && StoredSizeToContent != SizeToContent.Manual)
        {
            // Top-level Window SizeToContent: WPF's Window pushes its SizeToContent value
            // here via SourceWindowHelper (HwndSourceSizeToContent → _sourceWindow.
            // SizeToContent), and on Windows HwndSource resizes the HWND from the same
            // arrange size. On Linux nothing resized the SDL window, so a SizeToContent
            // window stayed at the CreateWindowFrame fallback (800×600 — an STC window
            // has NaN Width/Height, so the parameter size is always 0). Resize the SDL
            // window and its presenter to the laid-out content, in device pixels.
            System.Windows.Point desiredDevice = CompositionTarget.TransformToDevice.Transform((System.Windows.Point)arrange);
            int topWidth = Math.Max(1, (int)Math.Round(desiredDevice.X));
            int topHeight = Math.Max(1, (int)Math.Round(desiredDevice.Y));
            if (topWidth != topWindow.PixelSize.Width || topHeight != topWindow.PixelSize.Height)
            {
                topWindow.SetPixelSize(topWidth, topHeight);
                Frame.ResizePresenter(topWindow.PixelSize);
            }
        }
    }

    private System.Windows.Size SizeFromSource()
    {
        int width = PixelWidth > 0 ? PixelWidth : 800;
        int height = PixelHeight > 0 ? PixelHeight : 600;
        var device = new System.Windows.Point(width, height);
        System.Windows.Point logical = CompositionTarget.TransformFromDevice.Transform(device);
        return new System.Windows.Size(logical.X, logical.Y);
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!IsLayoutActive() || StoredSizeToContent == SizeToContent.Manual)
        {
            return;
        }

        if (StoredRoot is not UIElement root)
        {
            return;
        }

        System.Windows.Point desiredDevice = CompositionTarget.TransformToDevice.Transform((System.Windows.Point)root.DesiredSize);
        var deviceSize = new System.Windows.Size(Math.Max(0, desiredDevice.X), Math.Max(0, desiredDevice.Y));
        if (_lastAutoResizedDeviceSize is { } last && last == deviceSize)
        {
            return;
        }

        _lastAutoResizedDeviceSize = deviceSize;
        SetLayoutSize();
        AutoResized?.Invoke(this, new AutoResizedEventArgs(deviceSize));
    }

    public void Dispose()
    {
        if (DisposedFlag)
        {
            return;
        }

        // Flag first, reports second. The flag rejects NEW work during teardown
        // (CaptureMouse/AddHook/Present fail fast) while the reports below still reach
        // MouseDevice — they do not consult IsDisposed, and MouseDevice clears its capture
        // state from them without calling back into this provider.
        DisposedFlag = true;

        EndDragMove();
        CancelActiveComposition();
        if (s_activeIntraAppDrag is { } activeDrag && ReferenceEquals(activeDrag.Source, this))
        {
            activeDrag.Cancel();
        }

        // Report deactivation while the source can still be identified: MouseDevice
        // clears _inputSource and releases any capture held through this source. The
        // report is honored when this source is the active input source, and — after the
        // MouseDevice capture-ownership gate — also when this source merely holds mouse
        // capture (a menu closed by keyboard/programmatically, or dismissed by the
        // compositor, while the active source is elsewhere). Without it the mouse stays
        // bound to the dead popup and the remaining windows go deaf.
        Report(new RawMouseInputReport(
            InputMode.Foreground,
            Environment.TickCount,
            this,
            RawMouseActions.Deactivate,
            0,
            0,
            0,
            IntPtr.Zero));

        // Synthesize WM_DESTROY so hooked WPF windows run WmDestroy -> InternalDispose ->
        // OnClosed(EventArgs.Empty). Dispatched after DisposedFlag=true to reject re-entrant
        // AddHook/CaptureMouse/Present, but before Handle/CompositionTarget/Frame teardown.
        _ = DispatchMessageHook(0x0002 /* WM_DESTROY */, IntPtr.Zero, IntPtr.Zero);

        if (Handle != IntPtr.Zero)
        {
            UnregisterSource(this);
        }

        InputSite?.Dispose();
        InputSite = null;
        RemoveSource();
        CompositionTarget.Dispose();
        Frame.Dispose();
        Disposed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispatch(SdlEvent ev)
    {
        // Multi-window routing: SDL events carry the window they were delivered to. Events
        // for a different window are forwarded to that window's source so mouse/keyboard
        // reports reach the right PresentationSource. Events without a window (offscreen
        // frames, synthetic tests) stay local.
        if (ev.Window.IsValid && ev.Window.Value != Handle)
        {
            if (TryGetSource(ev.Window.Value, out SdlPresentationSource? target) && !ReferenceEquals(target, this))
            {
                target.Dispatch(ev);
            }

            return;
        }

        switch (ev.Kind)
        {
            case SdlEventKind.WindowFocusGained:
                IsActive = true;
                _ = DispatchMessageHook(WM_ACTIVATE, new IntPtr(1), IntPtr.Zero);
                Report(new RawKeyboardInputReport(
                    this,
                    InputMode.Foreground,
                    Environment.TickCount,
                    RawKeyboardActions.Activate,
                    0,
                    isExtendedKey: false,
                    isSystemKey: false,
                    0,
                    IntPtr.Zero));
                // WM_ACTIVATEAPP is PROCESS-level activation, not per-window focus: Win32
                // sends it when the whole application is activated/deactivated on the
                // desktop. SDL only gives per-window focus events, so derive the transition
                // from SDL_GetKeyboardFocus / WindowFocusGained: any of our windows gaining
                // focus cancels a pending deactivation and, on the app-inactive → app-active
                // transition, reports activation promptly.
                CancelDeactivation();
                if (!s_appActivated)
                {
                    s_appActivated = true;
                    SetPopupsVisible(true);
                    _ = DispatchMessageHook(WM_ACTIVATEAPP, new IntPtr(1), IntPtr.Zero);
                    AppActivationChanged?.Invoke(null, new AppActivationEventArgs(isActivated: true));
                }

                break;
            case SdlEventKind.WindowFocusLost:
                IsActive = false;
                EndDragMove();
                CancelActiveComposition();
                _ = DispatchMessageHook(WM_ACTIVATE, IntPtr.Zero, IntPtr.Zero);
                if (Keyboard.PrimaryDevice.ActiveSource == this)
                {
                    Report(new RawKeyboardInputReport(
                        this,
                        InputMode.Foreground,
                        Environment.TickCount,
                        RawKeyboardActions.Deactivate,
                        0,
                        isExtendedKey: false,
                        isSystemKey: false,
                        0,
                        IntPtr.Zero));
                }

                if (ReferenceEquals(Mouse.PrimaryDevice.ActiveSource, this))
                {
                    Report(new RawMouseInputReport(
                        InputMode.Foreground,
                        Environment.TickCount,
                        this,
                        RawMouseActions.Deactivate,
                        0,
                        0,
                        0,
                        IntPtr.Zero));
                }

                if (s_activeIntraAppDrag is { } focusLostDrag && Frame.Host?.HasKeyboardFocus() != true)
                {
                    focusLostDrag.Cancel();
                }

                // See WindowFocusGained: report deactivation only when NO window of this
                // process holds focus anymore. The check is DEBOUNCED, not synchronous:
                // on a real compositor the focus hand-off between two windows of the same
                // process (the owner losing focus to a just-opened popup) is not atomic —
                // Wayland delivers keyboard_leave and keyboard_enter as separate protocol
                // callbacks, so SDL_GetKeyboardFocus() can transiently return null between
                // them. A single synchronous sample here would fire a spurious
                // WM_ACTIVATEAPP(0) and close the just-opened menu. Only report
                // deactivation if, ~100ms later, no window of the process holds focus
                // (a genuine switch to another application).
                if (s_appActivated && Frame.Host?.HasKeyboardFocus() != true)
                {
                    ScheduleDeactivation(this);
                }

                break;
            case SdlEventKind.MouseLeft:
                if (s_activeIntraAppDrag is null
                    && Frame.Window?.IsMouseCaptured != true
                    && ReferenceEquals(Mouse.PrimaryDevice.ActiveSource, this))
                {
                    Report(new RawMouseInputReport(
                        InputMode.Foreground,
                        Environment.TickCount,
                        this,
                        RawMouseActions.Deactivate,
                        0,
                        0,
                        0,
                        IntPtr.Zero));
                }

                break;
            case SdlEventKind.WindowDisplayChanged:
            case SdlEventKind.WindowDisplayScaleChanged:
                ApplyDisplayScaleChange();
                break;
            case SdlEventKind.WindowPixelSizeChanged:
                if (Frame.Window is { } resizedWin && !resizedWin.PixelSize.IsEmpty)
                {
                    Frame.ResizePresenter(resizedWin.PixelSize);
                    if (IsLayoutActive() && StoredSizeToContent != SizeToContent.WidthAndHeight)
                    {
                        SetLayoutSize();
                    }
                }

                break;
            case SdlEventKind.MouseMoved:
                if (_dragMoveActive && Frame.Window is { } dragWin)
                {
                    Nova.Geometry.Point currentGlobal = Frame.Host?.GetGlobalMousePosition()
                        ?? new Nova.Geometry.Point(dragWin.Position.X + ev.Position.X, dragWin.Position.Y + ev.Position.Y);
                    int dx = (int)Math.Round(currentGlobal.X - _dragMoveLastGlobal.X);
                    int dy = (int)Math.Round(currentGlobal.Y - _dragMoveLastGlobal.Y);
                    if (dx != 0 || dy != 0)
                    {
                        _dragMoveLastGlobal = currentGlobal;
                        dragWin.SetPosition((int)Math.Round(dragWin.Position.X) + dx, (int)Math.Round(dragWin.Position.Y) + dy);
                    }

                    break;
                }

                if (s_activeIntraAppDrag is { } moveDrag)
                {
                    // Mid-drag moves feed the drag loop, not the input pipeline
                    // (Windows: OLE consumes them the same way).
                    moveDrag.OnMove(this, DevicePixelsToDip(ev.Position));
                    break;
                }

                goto case SdlEventKind.MouseButtonDown;
            case SdlEventKind.MouseButtonDown:
            case SdlEventKind.MouseButtonUp:
            case SdlEventKind.MouseWheel:
                if (ev.Kind == SdlEventKind.MouseButtonUp && ev.MouseButton == Nova.Sdl.MouseButton.Left && _dragMoveActive)
                {
                    EndDragMove();
                }

                if (ev.Kind == SdlEventKind.MouseButtonUp && ev.MouseButton == Nova.Sdl.MouseButton.Left && s_activeIntraAppDrag is { } upDrag)
                {
                    upDrag.OnDrop(this, DevicePixelsToDip(ev.Position));

                    // Fall through: report the release so MouseDevice's button
                    // state stays honest after the drag loop consumed the moves.
                }

                if (ev.Kind == SdlEventKind.MouseWheel && ev.Delta.Y != 0 && ev.Delta.X != 0)
                {
                    // Diagonal scroll (touchpad): emit both vertical and horizontal reports so neither axis is lost.
                    RawMouseActions vActions = RawMouseActions.AbsoluteMove | RawMouseActions.VerticalWheelRotate;
                    if (!ReferenceEquals(Mouse.PrimaryDevice.ActiveSource, this))
                    {
                        vActions |= RawMouseActions.Activate;
                    }

                    Report(new RawMouseInputReport(
                        InputMode.Foreground,
                        Environment.TickCount,
                        this,
                        vActions,
                        (int)ev.Position.X,
                        (int)ev.Position.Y,
                        (int)Math.Round(ev.Delta.Y * 120),
                        IntPtr.Zero));
                    Report(new RawMouseInputReport(
                        InputMode.Foreground,
                        Environment.TickCount,
                        this,
                        RawMouseActions.AbsoluteMove | RawMouseActions.HorizontalWheelRotate,
                        (int)ev.Position.X,
                        (int)ev.Position.Y,
                        (int)Math.Round(ev.Delta.X * 120),
                        IntPtr.Zero));
                    break;
                }

                RawMouseActions actions = MapMouseActions(ev);
                if (!ReferenceEquals(Mouse.PrimaryDevice.ActiveSource, this))
                {
                    // MouseDevice switches _inputSource only on an Activate report. A sticky
                    // per-source bool goes stale when another window activates in between
                    // (popup over main): the main window's later reports would carry no
                    // Activate and be silently dropped. Activate whenever this source is not
                    // currently the mouse device's active source.
                    actions |= RawMouseActions.Activate;
                }

                Report(new RawMouseInputReport(
                    InputMode.Foreground,
                    Environment.TickCount,
                    this,
                    actions,
                    (int)ev.Position.X,
                    (int)ev.Position.Y,
                    WheelDelta(ev),
                    IntPtr.Zero));
                break;
            case SdlEventKind.KeyDown:
                if (s_activeIntraAppDrag is { } escapeDrag && ev.KeyScanCode == SdlKeyEscape)
                {
                    escapeDrag.Cancel();
                    break;
                }

                goto case SdlEventKind.KeyUp;
            case SdlEventKind.KeyUp:
                {
                    int wpfKey = MapSdlKeyToWpfKey((int)ev.KeyScanCode);
                    int scanCode = ev.HardwareScanCode != 0 ? (int)ev.HardwareScanCode : wpfKey;
                    bool isExtended = IsExtendedSdlKey((int)ev.KeyScanCode);
                    bool isSystem = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
                    Report(new RawKeyboardInputReport(
                        this,
                        InputMode.Foreground,
                        Environment.TickCount,
                        ev.Kind == SdlEventKind.KeyDown ? RawKeyboardActions.KeyDown : RawKeyboardActions.KeyUp,
                        scanCode,
                        isExtendedKey: isExtended,
                        isSystemKey: isSystem,
                        wpfKey,
                        IntPtr.Zero));
                    break;
                }
            case SdlEventKind.TextInput:
                if (!string.IsNullOrEmpty(ev.Text))
                {
                    if (_activeComposition is not null)
                    {
                        SdlTextComposition committed = _activeComposition;
                        _activeComposition = null;
                        committed.Update(text: ev.Text, compositionText: string.Empty);
                        _ = TextCompositionManager.CompleteComposition(committed);
                    }
                    else
                    {
                        foreach (char ch in ev.Text)
                        {
                            Report(new RawTextInputReport(
                                this,
                                InputMode.Foreground,
                                Environment.TickCount,
                                isDeadCharacter: false,
                                isSystemCharacter: false,
                                isControlCharacter: char.IsControl(ch),
                                ch));
                        }
                    }
                }

                break;
            case SdlEventKind.TextEditing:
                {
                    string preedit = ev.Text ?? string.Empty;
                    int start = (int)ev.Position.X;
                    int length = (int)ev.Position.Y;
                    TextEditing?.Invoke(this, new TextEditingEventArgs(preedit, start, length));
                    HandleTextEditingComposition(preedit);
                    break;
                }
            case SdlEventKind.DropBegin:
                _pendingDropFiles?.Clear();
                _pendingDropText = null;
                break;
            case SdlEventKind.DropFile:
                if (!string.IsNullOrEmpty(ev.Text))
                {
                    _pendingDropFiles ??= [];
                    _pendingDropFiles.Add(ev.Text);
                }

                break;
            case SdlEventKind.DropComplete:
                // The compositor delivered a file or text drop: raise the WPF drag events at
                // the drop position in root DIPs (patch 0047).
                if (CompositionTarget.RootVisual is System.Windows.UIElement dropRoot)
                {
                    Nova.Geometry.Point rawPos = ev.Position != Nova.Geometry.Point.Origin ? ev.Position : _lastDropPosition;
                    System.Windows.Point dipPosition = DevicePixelsToDip(rawPos);
                    if (_pendingDropFiles is { Count: > 0 } files)
                    {
                        MS.Internal.DragDropInterop.RaiseFileDrop(dropRoot, [.. files], dipPosition);
                    }
                    else if (!string.IsNullOrEmpty(_pendingDropText))
                    {
                        var textData = new TextDropDataObject(_pendingDropText);
                        DependencyObject target = dropRoot.InputHitTest(dipPosition) as DependencyObject ?? dropRoot;
                        System.Windows.Point targetPosition = MS.Internal.DragDropInterop.TranslateFromRoot(dropRoot, target, dipPosition);
                        _ = MS.Internal.DragDropInterop.RaiseDrop(target, textData, targetPosition, DragDropEffects.Copy);
                    }
                }

                _pendingDropFiles?.Clear();
                _pendingDropText = null;
                break;
            case SdlEventKind.DropPosition:
                _lastDropPosition = ev.Position;
                break;
            case SdlEventKind.DropText:
                if (!string.IsNullOrEmpty(ev.Text))
                {
                    _pendingDropText = ev.Text;
                }

                break;
            case SdlEventKind.Quit:
                {
                    List<SdlPresentationSource> live;
                    lock (s_registryGate)
                    {
                        live = [.. s_sourcesByWindow.Values.Where(s => !s.DisposedFlag && !s.IsPopupWindow)];
                    }

                    if (live.Count == 0 && !DisposedFlag)
                    {
                        live.Add(this);
                    }

                    foreach (SdlPresentationSource recipient in live)
                    {
                        if (!recipient.DisposedFlag)
                        {
                            _ = recipient.DispatchMessageHookCore(0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero, out bool canceled);
                            if (!canceled && !recipient.DisposedFlag)
                            {
                                recipient.Frame.RequestClose();
                            }
                        }
                    }

                    break;
                }
            case SdlEventKind.WindowCloseRequested:
                {
                    // Route WM_CLOSE through the WPF window's hook chain (Window.WmClose ->
                    // Closing/Closed). WmClose returns handled=true when Closing sets e.Cancel=true,
                    // in which case the window stays open and the frame must NOT be marked closing.
                    _ = DispatchMessageHookCore(0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero, out bool canceled);
                    if (!canceled && !DisposedFlag)
                    {
                        Frame.RequestClose();
                    }

                    break;
                }
            case SdlEventKind.WindowMaximized:
                if (!_isMaximizedOrMinimized && GetPlacement(out int mx, out int my, out int mw, out int mh))
                {
                    _restoreBounds = (mx, my, mw, mh);
                }

                _isMaximizedOrMinimized = true;
                // WM_SIZE wParam = SIZE_MAXIMIZED (2): Window.WmSizeChanged raises StateChanged
                // and tracks IsMaximized, so the WPF window state follows the WM's maximize.
                _ = DispatchMessageHook(0x0005 /* WM_SIZE */, new IntPtr(2), IntPtr.Zero);
                break;
            case SdlEventKind.WindowMinimized:
                if (!_isMaximizedOrMinimized && GetPlacement(out int nx, out int ny, out int nw, out int nh))
                {
                    _restoreBounds = (nx, ny, nw, nh);
                }

                _isMaximizedOrMinimized = true;
                _ = DispatchMessageHook(0x0005 /* WM_SIZE */, new IntPtr(1), IntPtr.Zero); // SIZE_MINIMIZED
                break;
            case SdlEventKind.WindowRestored:
                _isMaximizedOrMinimized = false;
                _ = DispatchMessageHook(0x0005 /* WM_SIZE */, IntPtr.Zero, IntPtr.Zero); // SIZE_RESTORED
                break;
            case SdlEventKind.WindowResized:
                if (!_isMaximizedOrMinimized)
                {
                    if (GetPlacement(out int rx, out int ry, out int rw, out int rh))
                    {
                        _restoreBounds = (rx, ry, rw, rh);
                    }

                    IntPtr sizeLParam = new(((PixelHeight & 0xFFFF) << 16) | (PixelWidth & 0xFFFF));
                    _ = DispatchMessageHook(0x0005 /* WM_SIZE */, IntPtr.Zero, sizeLParam);
                }

                if (IsLayoutActive() && StoredSizeToContent != SizeToContent.WidthAndHeight)
                {
                    SetLayoutSize();
                }

                break;
            case SdlEventKind.WindowExposed:
                // The Wayland backend throttles interactive-resize configures to the
                // frame-callback cadence and uses the exposure event to nudge the client
                // to commit a frame ("ensure forward progress"). Re-lay out (which
                // schedules the render pass; the normal drain then presents) instead of
                // presenting the recorded frame directly: a blind PresentAll races the
                // swapchain recreation and flashes black.
                if (IsLayoutActive())
                {
                    SetLayoutSize();
                }

                break;
            case SdlEventKind.WindowMoved:
                Frame.Window?.SetObservedPosition(ev.Position);
                if (!_isMaximizedOrMinimized && GetPlacement(out int mvx, out int mvy, out int mvw, out int mvh))
                {
                    _restoreBounds = (mvx, mvy, mvw, mvh);
                }

                _ = DispatchMessageHook(
                    0x0003 /* WM_MOVE */,
                    IntPtr.Zero,
                    new IntPtr(((PixelTop & 0xFFFF) << 16) | (PixelLeft & 0xFFFF)));
                break;
            default:
                break;
        }
    }

    private static void Report(InputReport report)
    {
        var args = new InputReportEventArgs(null, report)
        {
            RoutedEvent = InputManager.PreviewInputReportEvent
        };
        _ = InputManager.Current.ProcessInput(args);
    }

    private static void RegisterSource(SdlPresentationSource source)
    {
        lock (s_registryGate)
        {
            s_sourcesByWindow[source.Handle] = source;
        }
    }

    private static void UnregisterSource(SdlPresentationSource source)
    {
        lock (s_registryGate)
        {
            _ = s_sourcesByWindow.Remove(source.Handle);
        }
    }

    private static bool TryGetSource(IntPtr windowHandle, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SdlPresentationSource? source)
    {
        lock (s_registryGate)
        {
            return s_sourcesByWindow.TryGetValue(windowHandle, out source);
        }
    }

    /// <summary>
    /// Shows or hides every live popup window (menus, dropdowns, tooltips). Windows
    /// popups are owned windows: when the app deactivates (alt-tab) the whole window
    /// group — popups included — stacks behind the other application, and the popups
    /// come back with the app. SDL popup windows are separate top-level surfaces and
    /// would keep floating above the other app after the focus switch, so the runtime
    /// hides them on app deactivation and shows them again on reactivation. The WPF
    /// Popup state is untouched — a hidden popup is still open and simply not visible.
    /// Popups that CLOSE on deactivation (StaysOpen=false, the WM_ACTIVATEAPP hook)
    /// dispose their source, so the registry only ever contains live popups here.
    /// </summary>
    private static void SetPopupsVisible(bool visible)
    {
        lock (s_registryGate)
        {
            foreach (SdlPresentationSource source in s_sourcesByWindow.Values)
            {
                if (!source.DisposedFlag && source.Frame.Window is { IsPopup: true } window)
                {
                    if (visible)
                    {
                        window.Show();
                    }
                    else
                    {
                        window.Hide();
                    }
                }
            }
        }
    }

    /// <summary>
    /// The Vulkan validation mode for window and popup frames. Defaults to
    /// <see cref="ValidationMode.Disabled"/>: the Khronos validation layer is a
    /// development tool with substantial per-frame CPU cost, and on the Xe/MESA Linux
    /// stack its dispatch cache aborts the process under device create/destroy churn —
    /// a shipping app must never pay either cost implicitly.
    /// Set <c>NOVA_VULKAN_VALIDATION=1</c> to enable validation on every window this
    /// process creates (a deliberate validation run of the window path).
    /// This product switch is deliberately distinct from the test-only
    /// <c>NOVA_TEST_VULKAN_VALIDATION</c> consumed by <c>NovaTestVulkan</c>: a deployed
    /// app can enable validation without implying test machinery, and suites that create
    /// many devices keep their own opt-out. The popup path shares the main window's
    /// Vulkan device, so this single decision covers popup frames too.
    /// </summary>
    private static ValidationMode WindowValidationMode()
    {
        return Environment.GetEnvironmentVariable("NOVA_VULKAN_VALIDATION") == "1"
            ? ValidationMode.Enabled
            : ValidationMode.Disabled;
    }

    private static CompositionFrame CreateWindowFrame(HwndSourceParameters parameters)
    {
        int width = parameters.Width > 0 ? parameters.Width : 800;
        int height = parameters.Height > 0 ? parameters.Height : 600;
        return new CompositionFrame(
            new WindowOptions
            {
                Title = parameters.WindowName ?? "Nova",
                Size = new PixelSize(width, height),
                Hidden = true,
                Resizable = true,
                // Window.AllowsTransparency → CreateHwndSourceParameters sets
                // UsesPerPixelOpacity; without this read the flag died here and the
                // window was silently opaque. It becomes SDL_WINDOW_TRANSPARENT +
                // premultiplied swapchain composite alpha.
                Transparent = parameters.UsesPerPixelOpacity
            },
            new VulkanDeviceOptions
            {
                Validation = WindowValidationMode()
            });
    }

    private static CompositionFrame CreatePopupFrame(HwndSourceParameters parameters, SdlPresentationSource owner, PopupKind popupKind)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(owner.Frame.Host);
        ArgumentNullException.ThrowIfNull(owner.Frame.Device);
        SdlWindow ownerWindow = owner.Frame.Window ?? throw new InvalidOperationException("The popup owner has no SDL window.");

        // HwndSourceParameters("") defaults to 1×1; a 1×1 window constrains layout so the
        // menu content can never measure to its real size. Start at a generous size; the
        // window is CREATED HIDDEN and SetLayoutSize resizes it to the measured content
        // before Popup.ShowWindow maps it (Popup's own AutoResized → SetPopupPos path only
        // repositions — it never applies a size on Linux, so without the synchronous sizing
        // the popup would be shown at this placeholder size and stay there, which is the
        // reported "popup not sized to the context menu" bug).
        int width = parameters.Width > 1 ? parameters.Width : 800;
        int height = parameters.Height > 1 ? parameters.Height : 600;
        // Shares the owner's Vulkan device, so the popup's validation mode is the main
        // window's (see WindowValidationMode) — no separate device decision here.
        // SDL popup window coordinates are PARENT-RELATIVE. The parameters carry SCREEN
        // coordinates (the Popup's placement origin, which may be the persisted positionInfo
        // on reopens); convert to parent-relative here exactly like SdlWindow.SetPosition's
        // ToPopupOffset, so the rebuilt popup lands at the right screen position even when
        // Popup later skips SetPopupPos (placement unchanged => no reposition).
        return new CompositionFrame(
            owner.Frame.Host,
            owner.Frame.Device,
            new WindowOptions
            {
                Title = parameters.WindowName ?? "Nova",
                Size = new PixelSize(width, height),
                Hidden = true,
                Resizable = false,
                Popup = popupKind,
                Parent = ownerWindow,
                // Popup content carries its own alpha (rounded Fluent corners, drop
                // shadows): the popup window must composite per-pixel or the rounded
                // corners show as a black square behind the content.
                Transparent = true,
                X = parameters.PositionX - (int)ownerWindow.Position.X,
                Y = parameters.PositionY - (int)ownerWindow.Position.Y
            });
    }

    /// <summary>
    /// Maps an SDL3 keycode (SDLK_*) to the Win32 virtual-key code WPF's
    /// <see cref="KeyInterop.KeyFromVirtualKey"/> expects. ASCII punctuation and unmapped
    /// SDL keycodes must never pass through verbatim: e.g. '.' (46) collides with
    /// VK_DELETE, '\'' (39) with VK_RIGHT, '-' (45) with VK_INSERT, and '[' (91) with VK_LWIN.
    /// </summary>
    internal static int MapSdlKeyToWpfKey(int sdlKey)
    {
        return sdlKey switch
        {
            // Direct ASCII == Win32 VK matches: Back(8), Tab(9), Return(13), Escape(27), Space(32), '0'..'9'(48..57), 'A'..'Z'(65..90).
            8 or 9 or 13 or 27 or 32 => sdlKey,
            >= '0' and <= '9' => sdlKey,
            >= 'A' and <= 'Z' => sdlKey,
            // SDLK_a..SDLK_z (97-122) -> VK_A..VK_Z (65-90).
            >= 'a' and <= 'z' => sdlKey - 32,
            // ASCII punctuation -> Win32 VK_OEM_* (US layout standard mapping).
            ';' or ':' => 0xBA, // VK_OEM_1 (OemSemicolon)
            '=' or '+' => 0xBB, // VK_OEM_PLUS (OemPlus)
            ',' or '<' => 0xBC, // VK_OEM_COMMA (OemComma)
            '-' or '_' => 0xBD, // VK_OEM_MINUS (OemMinus)
            '.' or '>' => 0xBE, // VK_OEM_PERIOD (OemPeriod)
            '/' or '?' => 0xBF, // VK_OEM_2 (OemQuestion)
            '`' or '~' => 0xC0, // VK_OEM_3 (OemTilde)
            '[' or '{' => 0xDB, // VK_OEM_4 (OemOpenBrackets)
            '\\' or '|' => 0xDC, // VK_OEM_5 (OemPipe)
            ']' or '}' => 0xDD, // VK_OEM_6 (OemCloseBrackets)
            '\'' or '"' => 0xDE, // VK_OEM_7 (OemQuotes)
            127 => 0x2E, // SDLK_DELETE -> VK_DELETE
            // Navigation / editing / lock / special keys (SDLK_SCANCODE_MASK = 0x40000000).
            0x40000039 => 0x14, // SDLK_CAPSLOCK -> VK_CAPITAL
            >= 0x4000003A and <= 0x40000045 => sdlKey - 0x4000003A + 0x70, // F1-F12 -> VK_F1..VK_F12
            0x40000046 => 0x2C, // SDLK_PRINTSCREEN -> VK_SNAPSHOT
            0x40000047 => 0x91, // SDLK_SCROLLLOCK -> VK_SCROLL
            0x40000048 => 0x13, // SDLK_PAUSE -> VK_PAUSE
            0x40000049 => 0x2D, // SDLK_INSERT -> VK_INSERT
            0x4000004A => 0x24, // SDLK_HOME -> VK_HOME
            0x4000004B => 0x21, // SDLK_PAGEUP -> VK_PRIOR
            0x4000004D => 0x23, // SDLK_END -> VK_END
            0x4000004E => 0x22, // SDLK_PAGEDOWN -> VK_NEXT
            0x4000004F => 0x27, // SDLK_RIGHT -> VK_RIGHT
            0x40000050 => 0x25, // SDLK_LEFT -> VK_LEFT
            0x40000051 => 0x28, // SDLK_DOWN -> VK_DOWN
            0x40000052 => 0x26, // SDLK_UP -> VK_UP
            0x40000053 => 0x90, // SDLK_NUMLOCKCLEAR -> VK_NUMLOCK
            0x40000054 => 0x6F, // SDLK_KP_DIVIDE -> VK_DIVIDE
            0x40000055 => 0x6A, // SDLK_KP_MULTIPLY -> VK_MULTIPLY
            0x40000056 => 0x6D, // SDLK_KP_MINUS -> VK_SUBTRACT
            0x40000057 => 0x6B, // SDLK_KP_PLUS -> VK_ADD
            0x40000058 => 0x0D, // SDLK_KP_ENTER -> VK_RETURN
            >= 0x40000059 and <= 0x40000061 => sdlKey - 0x40000059 + 0x61, // SDLK_KP_1..9 -> VK_NUMPAD1..9
            0x40000062 => 0x60, // SDLK_KP_0 -> VK_NUMPAD0
            0x40000063 => 0x6E, // SDLK_KP_PERIOD -> VK_DECIMAL
            0x40000065 => 0x5D, // SDLK_APPLICATION -> VK_APPS
            >= 0x40000068 and <= 0x40000073 => sdlKey - 0x40000068 + 0x7C, // F13-F24 -> VK_F13..VK_F24
            0x400000E0 => 0xA2, // SDLK_LCTRL -> VK_LCONTROL
            0x400000E1 => 0xA0, // SDLK_LSHIFT -> VK_LSHIFT
            0x400000E2 => 0xA4, // SDLK_LALT -> VK_LMENU
            0x400000E3 => 0x5B, // SDLK_LGUI -> VK_LWIN
            0x400000E4 => 0xA3, // SDLK_RCTRL -> VK_RCONTROL
            0x400000E5 => 0xA1, // SDLK_RSHIFT -> VK_RSHIFT
            0x400000E6 => 0xA5, // SDLK_RALT -> VK_RMENU
            0x400000E7 => 0x5C, // SDLK_RGUI -> VK_RWIN
            _ => 0, // Never pass unknown SDL keycodes through into Win32 VK space.
        };
    }

    bool IInputProvider.ProvidesInputForRootVisual(Visual v)
    {
        return StoredRoot == v;
    }

    void IInputProvider.NotifyDeactivate()
    {
        IsActive = false;
    }

    /// <summary>
    /// Sets the window icon from BGRA rows. Called by Window.UpdateIcon on Linux in place
    /// of the Win32 WM_SETICON/ExtractIconEx path.
    /// </summary>
    public void SetWindowIcon(int width, int height, int stride, ReadOnlySpan<byte> bgraPixels)
    {
        Frame.Window?.SetWindowIcon(width, height, stride, bgraPixels);
    }

    /// <summary>
    /// Shows a synchronous native message box (SDL3; the zenity backend on Linux) owned by
    /// this window. Returns the pressed button's id, or <see langword="null"/> when the box
    /// could not be shown. Called by MessageBox.ShowCore on Linux in place of the Win32
    /// MessageBox.
    /// </summary>
    public int? ShowMessageBox(
        string? title,
        string message,
        MessageBoxIconKind icon,
        IReadOnlyList<MessageBoxButtonDefinition> buttons)
    {
        return Nova.Sdl.SdlMessageBox.Show(
            Frame.Window,
            title,
            message,
            (Nova.Sdl.MessageBoxIconKind)icon,
            [.. buttons.Select(b => new Nova.Sdl.MessageBoxButtonDefinition(b.Id, b.Label, b.IsDefault, b.IsEscape))]);
    }

    /// <summary>
    /// The source whose synthetic handle equals <paramref name="handle"/> (a WindowInteropHelper
    /// handle on the SDL runtime), or the focused window's source, or any live source.
    /// </summary>
    public static SdlPresentationSource? FromHandleOrActive(IntPtr handle)
    {
        lock (s_registryGate)
        {
            if (handle != IntPtr.Zero && s_sourcesByWindow.TryGetValue(handle, out SdlPresentationSource? byHandle))
            {
                return byHandle;
            }
        }

        return FromActiveWindow();
    }

    /// <summary>
    /// Starts a native file/folder dialog (the XDG Desktop Portal via SDL3) owned by this
    /// window and returns its result channel. The caller keeps the dispatcher pumping until
    /// <see cref="FileDialogSession.Completed"/> fires. Called by CommonDialog on Linux in
    /// place of the Win32 common-item dialog.
    /// </summary>
    public FileDialogSession ShowFileDialog(
        FileDialogKind kind,
        FileDialogFilter[]? filters,
        string? initialDirectory,
        bool allowMany)
    {
        Nova.Sdl.FileDialogSession inner = Nova.Sdl.SdlFileDialog.Show(
            (Nova.Sdl.FileDialogKind)kind,
            Frame.Window,
            filters is null ? null : [.. filters.Select(f => new Nova.Sdl.FileDialogFilter(f.Name, f.Pattern))],
            string.IsNullOrEmpty(initialDirectory) ? null : initialDirectory,
            allowMany);
        var session = new FileDialogSession(inner);
        inner.Completed += (_, e) => session.RaiseCompleted();
        return session;
    }

    /// <summary>
    /// Applies a custom chrome geometry: the window becomes borderless and the resolver
    /// classifies each pointer point as a drag region, a resize edge/corner or the client
    /// area. Called by WindowChromeWorker on Linux in place of the Win32 WM_NCHITTEST
    /// machinery; <see langword="null"/> resolver restores the normal compositor chrome.
    /// </summary>
    public void ConfigureChrome(Func<System.Windows.Point, ChromeHitTestRegion>? resolver)
    {
        if (Frame.Window is not { } window)
        {
            return;
        }

        window.SetBordered(resolver is null);
        window.SetHitTest(resolver is null ? null : p => (Nova.Sdl.HitTestRegion)resolver(WindowCoordToDip(p)));
    }

    internal System.Windows.Point WindowCoordToDip(Nova.Geometry.Point windowPoint)
    {
        double density = Frame.Window?.PixelDensity is > 0 and double d ? d : 1.0;
        return CompositionTarget.TransformFromDevice.Transform(
            new System.Windows.Point(windowPoint.X * density, windowPoint.Y * density));
    }

    private void ApplyDisplayScaleChange()
    {
        Frame.Window?.RefreshMetrics();
        double scale = Frame.Window?.DisplayScale ?? 1.0;
        CompositionTarget.ApplyScale(scale);
        if (Math.Abs(scale - _currentDpiScale.DpiScaleX) > double.Epsilon)
        {
            DpiScale oldDpi = _currentDpiScale;
            _currentDpiScale = new DpiScale(scale, scale);
            System.Windows.Rect suggested = GetPlacement(out int x, out int y, out int w, out int h)
                ? new System.Windows.Rect(x, y, w, h)
                : System.Windows.Rect.Empty;
            DpiChanged?.Invoke(this, new HwndDpiChangedEventArgs(oldDpi, _currentDpiScale, suggested));
        }

        if (Frame.Window is { } window && !window.PixelSize.IsEmpty)
        {
            Frame.ResizePresenter(window.PixelSize);
        }

        if (IsLayoutActive())
        {
            SetLayoutSize();
        }
    }

    public bool SetCursor(Cursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (Frame.Window is { } window)
        {
            window.SetCursor(ToSystemCursor(cursor));
        }

        return true;
    }

    bool IMouseInputProvider.SetCursor(Cursor cursor)
    {
        return SetCursor(cursor);
    }

    private static SystemCursorKind? ToSystemCursor(Cursor cursor)
    {
        // Custom cursors loaded from a .cur/.ani file or stream leave CursorType == None on
        // Linux (patch 0028); only the stock Cursors.None sentinel should hide the pointer.
        if (cursor.CursorType == CursorType.None)
        {
            return ReferenceEquals(cursor, Cursors.None) ? null : SystemCursorKind.Default;
        }

        return cursor.CursorType switch
        {
            CursorType.No => SystemCursorKind.NotAllowed,
            CursorType.Arrow => SystemCursorKind.Default,
            CursorType.AppStarting => SystemCursorKind.Progress,
            CursorType.Cross => SystemCursorKind.Crosshair,
            CursorType.Help => SystemCursorKind.Hand,
            CursorType.IBeam => SystemCursorKind.Text,
            CursorType.SizeAll => SystemCursorKind.Move,
            CursorType.SizeNESW => SystemCursorKind.ResizeNesw,
            CursorType.SizeNS => SystemCursorKind.ResizeNs,
            CursorType.SizeNWSE => SystemCursorKind.ResizeNwse,
            CursorType.SizeWE => SystemCursorKind.ResizeEw,
            CursorType.UpArrow => SystemCursorKind.ResizeN,
            CursorType.Wait => SystemCursorKind.Wait,
            CursorType.Hand => SystemCursorKind.Hand,
            CursorType.Pen => SystemCursorKind.Crosshair,
            CursorType.ScrollNS => SystemCursorKind.ResizeNs,
            CursorType.ScrollWE => SystemCursorKind.ResizeEw,
            CursorType.ScrollAll => SystemCursorKind.Move,
            CursorType.ScrollN => SystemCursorKind.ResizeN,
            CursorType.ScrollS => SystemCursorKind.ResizeS,
            CursorType.ScrollW => SystemCursorKind.ResizeW,
            CursorType.ScrollE => SystemCursorKind.ResizeE,
            CursorType.ScrollNW => SystemCursorKind.ResizeNw,
            CursorType.ScrollNE => SystemCursorKind.ResizeNe,
            CursorType.ScrollSW => SystemCursorKind.ResizeSw,
            CursorType.ScrollSE => SystemCursorKind.ResizeSe,
            CursorType.ArrowCD => SystemCursorKind.Default,
            _ => SystemCursorKind.Default,
        };
    }

    /// <summary>
    /// Captures the mouse at the SDL level so events keep flowing to this window while the
    /// pointer is outside it — what WPF menus rely on for click-outside-to-dismiss. The
    /// offscreen driver treats it as a no-op; a windowing driver really captures.
    /// </summary>
    public bool CaptureMouse()
    {
        if (IsDisposed)
        {
            return false;
        }

        Frame.Window?.CaptureMouse(true);
        return true;
    }

    bool IMouseInputProvider.CaptureMouse()
    {
        return CaptureMouse();
    }

    /// <summary>
    /// Toggles input pass-through for popups. The SDL popup window kind (tooltip vs menu) is
    /// decided ONCE at creation from <c>Popup.HitTestable</c> (see the 0009 BuildWindow
    /// mapping): SDL has no way to flip a popup kind in place, and recreating the window
    /// mid-show destroys the popup's composition target, whose out-of-band resource release
    /// used to clobber the shared channel graph. Popup.SetHitTestable still toggles the
    /// managed <c>_popupRoot.IsHitTestVisible</c>; the window kind itself never needs to
    /// change. Regular windows are always hit-testable. Kept as a method so the
    /// PopupSecurityHelper hook stays source-compatible.
    /// </summary>
    public void SetHitTestable(bool hitTestable)
    {
        _ = hitTestable;
        if (Frame.Window is not { IsPopup: true })
        {
            return;
        }

        // The popup kind was fixed at creation; nothing to flip in place.
    }

    void IMouseInputProvider.ReleaseMouseCapture()
    {
        // Deliberately NO IsDisposed guard: PopupSecurityHelper.DestroyWindow disposes the
        // popup source BEFORE Popup.ReleasePopupCapture runs (DestroyWindowImpl first, then
        // ReleasePopupCapture), so this can be called while or after teardown. MouseDevice
        // clears its capture state from the CancelCapture report without calling back into
        // the provider (ChangeMouseCapture mutates its own fields), so reporting from a
        // disposing source is safe — and is exactly what releases a capture that would
        // otherwise stay pinned to the dead popup, hijacking every later mouse event.
        if (Frame.Window is { } window && !window.IsDisposed)
        {
            window.CaptureMouse(false);
        }

        Report(new RawMouseInputReport(
            InputMode.Foreground,
            Environment.TickCount,
            this,
            RawMouseActions.CancelCapture,
            0,
            0,
            0,
            IntPtr.Zero));
    }

    int IMouseInputProvider.GetIntermediatePoints(IInputElement relativeTo, System.Windows.Point[] points)
    {
        _ = relativeTo;
        _ = points;
        return -1;
    }

    bool IKeyboardInputProvider.AcquireFocus(bool checkOnly)
    {
        _ = checkOnly;
        return !IsDisposed;
    }

    internal static RawMouseActions MapMouseActions(SdlEvent ev)
    {
        return ev.Kind switch
        {
            SdlEventKind.MouseMoved => RawMouseActions.AbsoluteMove,
            SdlEventKind.MouseButtonDown => RawMouseActions.AbsoluteMove | ButtonPress(ev.MouseButton),
            SdlEventKind.MouseButtonUp => RawMouseActions.AbsoluteMove | ButtonRelease(ev.MouseButton),
            SdlEventKind.MouseWheel => RawMouseActions.AbsoluteMove |
                (ev.Delta.Y == 0 && ev.Delta.X != 0
                    ? RawMouseActions.HorizontalWheelRotate
                    : RawMouseActions.VerticalWheelRotate),
            _ => RawMouseActions.None
        };
    }

    private static bool IsExtendedSdlKey(int sdlKey)
    {
        return sdlKey is 127 // Delete
            or 0x40000049 or 0x4000004A or 0x4000004B or 0x4000004D or 0x4000004E // Ins/Home/PgUp/End/PgDn
            or 0x4000004F or 0x40000050 or 0x40000051 or 0x40000052 // Arrows
            or 0x40000054 or 0x40000058 // KP Divide / KP Enter
            or 0x400000E3 or 0x400000E4 or 0x400000E6 or 0x400000E7; // LWin/RWin/RCtrl/RAlt
    }

    public void SetAlwaysOnTop(bool alwaysOnTop)
    {
        Frame.Window?.SetAlwaysOnTop(alwaysOnTop);
    }

    public void SetMinMaxSize(int minWidth, int minHeight, int maxWidth, int maxHeight)
    {
        if (Frame.Window is not { } window)
        {
            return;
        }

        window.SetMinimumSize(minWidth, minHeight);
        window.SetMaximumSize(maxWidth, maxHeight);
    }

    public void SetTextInputArea(int x, int y, int width, int height, int cursorOffset)
    {
        Frame.Window?.SetTextInputArea(x, y, width, height, cursorOffset);
    }

    private static RawMouseActions ButtonPress(Sdl.MouseButton button)
    {
        return button switch
        {
            Sdl.MouseButton.None => RawMouseActions.None,
            Sdl.MouseButton.Left => RawMouseActions.Button1Press,
            Sdl.MouseButton.Middle => RawMouseActions.Button3Press,
            Sdl.MouseButton.Right => RawMouseActions.Button2Press,
            Sdl.MouseButton.X1 => RawMouseActions.Button4Press,
            Sdl.MouseButton.X2 => RawMouseActions.Button5Press,
            _ => RawMouseActions.None
        };
    }

    private static RawMouseActions ButtonRelease(Sdl.MouseButton button)
    {
        return button switch
        {
            Sdl.MouseButton.None => RawMouseActions.None,
            Sdl.MouseButton.Left => RawMouseActions.Button1Release,
            Sdl.MouseButton.Middle => RawMouseActions.Button3Release,
            Sdl.MouseButton.Right => RawMouseActions.Button2Release,
            Sdl.MouseButton.X1 => RawMouseActions.Button4Release,
            Sdl.MouseButton.X2 => RawMouseActions.Button5Release,
            _ => RawMouseActions.None
        };
    }

    private static int WheelDelta(SdlEvent ev)
    {
        if (ev.Kind != SdlEventKind.MouseWheel)
        {
            return 0;
        }

        return ev.Delta.Y == 0 && ev.Delta.X != 0
            ? (int)Math.Round(ev.Delta.X * 120)
            : (int)Math.Round(ev.Delta.Y * 120);
    }

    private System.Windows.Point DevicePixelsToDip(Nova.Geometry.Point devicePoint)
    {
        return CompositionTarget.TransformFromDevice.Transform(new System.Windows.Point(devicePoint.X, devicePoint.Y));
    }

    private void HandleTextEditingComposition(string preedit)
    {
        IInputElement? target = Keyboard.FocusedElement ?? CompositionTarget.RootVisual as IInputElement;
        if (target is null)
        {
            CancelActiveComposition();
            return;
        }

        if (string.IsNullOrEmpty(preedit))
        {
            CancelActiveComposition();
            return;
        }

        UpdateTextInputAreaForElement(target as System.Windows.UIElement);
        if (_activeComposition is null)
        {
            var composition = new SdlTextComposition(InputManager.Current, target, preedit);
            _activeComposition = composition;
            _ = TextCompositionManager.StartComposition(composition);
        }
        else
        {
            _activeComposition.Update(text: string.Empty, compositionText: preedit);
            _ = TextCompositionManager.UpdateComposition(_activeComposition);
        }
    }

    private void CancelActiveComposition()
    {
        if (_activeComposition is null)
        {
            return;
        }

        SdlTextComposition active = _activeComposition;
        _activeComposition = null;
        active.Update(text: string.Empty, compositionText: string.Empty);
        _ = TextCompositionManager.CompleteComposition(active);
    }

    private void UpdateTextInputAreaForElement(System.Windows.UIElement? element)
    {
        if (element is null || CompositionTarget.RootVisual is not System.Windows.UIElement root || !root.IsAncestorOf(element))
        {
            return;
        }

        System.Windows.Point topLeftDip = element.TranslatePoint(new System.Windows.Point(0, 0), root);
        System.Windows.Point bottomRightDip = element.TranslatePoint(new System.Windows.Point(element.RenderSize.Width, element.RenderSize.Height), root);
        System.Windows.Point topLeftPx = CompositionTarget.TransformToDevice.Transform(topLeftDip);
        System.Windows.Point bottomRightPx = CompositionTarget.TransformToDevice.Transform(bottomRightDip);
        int x = (int)Math.Round(topLeftPx.X);
        int y = (int)Math.Round(topLeftPx.Y);
        int w = Math.Max(1, (int)Math.Round(bottomRightPx.X - topLeftPx.X));
        int h = Math.Max(1, (int)Math.Round(bottomRightPx.Y - topLeftPx.Y));
        SetTextInputArea(x, y, w, h, 0);
    }

    private sealed class SdlTextComposition : TextComposition
    {
        internal SdlTextComposition(InputManager inputManager, IInputElement source, string compositionText)
            : base(inputManager, source, string.Empty, TextCompositionAutoComplete.Off)
        {
            CompositionText = compositionText;
        }

        internal void Update(string text, string compositionText)
        {
            Text = text;
            CompositionText = compositionText;
        }
    }

    /// <summary>
    /// The state of one managed intra-app drag (DragDrop.DoDragDrop on Linux).
    /// Tracks the hit-tested target, negotiates effects through the routed
    /// drag events, and completes the pushed dispatcher frame on drop/cancel.
    /// </summary>
    private sealed class IntraAppDragContext
    {
        private readonly SdlPresentationSource _source;
        private readonly System.Windows.UIElement _root;
        private readonly DependencyObject _dragSource;
        private readonly IDataObject _data;
        private readonly DragDropEffects _allowedEffects;
        private readonly DispatcherFrame _frame;
        private System.Windows.UIElement? _targetRoot;
        private DependencyObject? _target;
        private bool _entered;
        private bool _completed;

        internal IntraAppDragContext(SdlPresentationSource source, System.Windows.UIElement root, DependencyObject dragSource, IDataObject data, DragDropEffects allowedEffects, DispatcherFrame frame)
        {
            _source = source;
            _root = root;
            _dragSource = dragSource;
            _data = data;
            _allowedEffects = allowedEffects;
            _frame = frame;
            Effect = allowedEffects;
        }

        internal SdlPresentationSource Source => _source;

        internal DragDropEffects Effect { get; private set; }

        internal void OnMove(SdlPresentationSource pointerSource, System.Windows.Point rootDipPosition)
        {
            // The pump drains the queue in batches: after a cancel/drop completes
            // the frame, a same-batch trailing event must not re-enter the loop.
            if (_completed)
            {
                return;
            }

            // QueryContinueDrag lets handlers veto or cancel mid-drag (Windows
            // parity); raised at the drag source (the window root) like OLE does.
            var query = new QueryContinueDragEventArgs(escapePressed: false, DragDropKeyStates.LeftMouseButton)
            {
                RoutedEvent = DragDrop.QueryContinueDragEvent
            };
            if (_dragSource is UIElement uiElement)
            {
                uiElement.RaiseEvent(query);
            }
            else if (_dragSource is ContentElement contentElement)
            {
                contentElement.RaiseEvent(query);
            }
            else if (_dragSource is UIElement3D uiElement3D)
            {
                uiElement3D.RaiseEvent(query);
            }
            if (query.Action == DragAction.Cancel)
            {
                Cancel();
                return;
            }

            System.Windows.UIElement hitRoot = pointerSource.CompositionTarget.RootVisual as System.Windows.UIElement ?? _root;
            DependencyObject target = hitRoot.InputHitTest(rootDipPosition) as DependencyObject ?? hitRoot;
            System.Windows.Point targetPosition = MS.Internal.DragDropInterop.TranslateFromRoot(hitRoot, target, rootDipPosition);
            if (!ReferenceEquals(target, _target))
            {
                if (_target is not null)
                {
                    System.Windows.Point leavePos = _targetRoot is not null
                        ? MS.Internal.DragDropInterop.TranslateFromRoot(_targetRoot, _target, rootDipPosition)
                        : new System.Windows.Point(0, 0);
                    MS.Internal.DragDropInterop.RaiseDragLeave(_target, _data, leavePos, Effect);
                }

                _targetRoot = hitRoot;
                _target = target;
                Effect = MS.Internal.DragDropInterop.RaiseDragEnter(target, _data, targetPosition, _allowedEffects);
                _entered = true;
            }
            else if (_entered)
            {
                Effect = MS.Internal.DragDropInterop.RaiseDragOver(target, _data, targetPosition, Effect);
            }

            RaiseGiveFeedback();
        }

        // Windows parity: OLE renders the effect cursor during the drag. The
        // managed loop raises GiveFeedback and applies the default cursor unless
        // a handler opted into custom cursors (UseDefaultCursors = false).
        private void RaiseGiveFeedback()
        {
            var feedback = new GiveFeedbackEventArgs(Effect, useDefaultCursors: true)
            {
                RoutedEvent = DragDrop.GiveFeedbackEvent
            };
            if (_dragSource is UIElement uiElement)
            {
                uiElement.RaiseEvent(feedback);
            }
            else if (_dragSource is ContentElement contentElement)
            {
                contentElement.RaiseEvent(feedback);
            }
            else if (_dragSource is UIElement3D uiElement3D)
            {
                uiElement3D.RaiseEvent(feedback);
            }

            if (feedback.UseDefaultCursors)
            {
                Cursor cursor = Effect switch
                {
                    DragDropEffects.Copy => Cursors.Cross,
                    DragDropEffects.Move => Cursors.Arrow,
                    DragDropEffects.Link => Cursors.Hand,
                    DragDropEffects.Scroll => Cursors.Arrow,
                    DragDropEffects.All => Cursors.Arrow,
                    DragDropEffects.None => Cursors.No,
                    _ => Cursors.Arrow
                };
                _ = ((IMouseInputProvider)_source).SetCursor(cursor);
            }
        }

        internal void OnDrop(SdlPresentationSource pointerSource, System.Windows.Point rootDipPosition)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            Mouse.UpdateCursor();
            System.Windows.UIElement hitRoot = pointerSource.CompositionTarget.RootVisual as System.Windows.UIElement ?? _root;
            DependencyObject target = hitRoot.InputHitTest(rootDipPosition) as DependencyObject ?? hitRoot;
            System.Windows.Point targetPosition = MS.Internal.DragDropInterop.TranslateFromRoot(hitRoot, target, rootDipPosition);
            if (!ReferenceEquals(target, _target))
            {
                if (_target is not null)
                {
                    System.Windows.Point leavePos = _targetRoot is not null
                        ? MS.Internal.DragDropInterop.TranslateFromRoot(_targetRoot, _target, rootDipPosition)
                        : new System.Windows.Point(0, 0);
                    MS.Internal.DragDropInterop.RaiseDragLeave(_target, _data, leavePos, Effect);
                }

                _targetRoot = hitRoot;
                _target = target;
                Effect = MS.Internal.DragDropInterop.RaiseDragEnter(target, _data, targetPosition, _allowedEffects);
                _entered = true;
            }

            if (_entered && _target is not null)
            {
                Effect = MS.Internal.DragDropInterop.RaiseDrop(_target, _data, targetPosition, Effect);
            }

            _frame.Continue = false;
        }

        internal void Cancel()
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            if (_entered && _target is not null)
            {
                MS.Internal.DragDropInterop.RaiseDragLeave(_target, _data, new System.Windows.Point(0, 0), Effect);
            }

            Effect = DragDropEffects.None;
            Mouse.UpdateCursor();
            _frame.Continue = false;
        }
    }
}

/// <summary>Event arguments for process-wide application activation transitions.</summary>
[PublicAPI]
public sealed class AppActivationEventArgs(bool isActivated) : EventArgs
{
    public bool IsActivated { get; } = isActivated;
}

/// <summary>Event arguments for SDL3 IME composition/preedit updates.</summary>
[PublicAPI]
public sealed class TextEditingEventArgs(string text, int start, int length) : EventArgs
{
    public string Text { get; } = text;

    public int Start { get; } = start;

    public int Length { get; } = length;
}

internal sealed class TextDropDataObject(string text) : IDataObject
{
    public object? GetData(string format) => GetData(format, autoConvert: true);

    public object? GetData(Type format) => format == typeof(string) ? text : null;

    public object? GetData(string format, bool autoConvert) =>
        format == DataFormats.UnicodeText || format == DataFormats.Text || format == DataFormats.StringFormat ? text : null;

    public bool GetDataPresent(string format) => GetDataPresent(format, autoConvert: true);

    public bool GetDataPresent(Type format) => format == typeof(string);

    public bool GetDataPresent(string format, bool autoConvert) =>
        format == DataFormats.UnicodeText || format == DataFormats.Text || format == DataFormats.StringFormat;

    public string[] GetFormats() => [DataFormats.UnicodeText, DataFormats.Text];

    public string[] GetFormats(bool autoConvert) => GetFormats();

    public void SetData(object? data) { }

    public void SetData(string format, object? data) { }

    public void SetData(Type format, object? data) { }

    public void SetData(string format, object? data, bool autoConvert) { }
}
