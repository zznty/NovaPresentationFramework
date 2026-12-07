using System.Windows;
using System.Windows.Controls;
using Nova.Sdl;
using Nova.SdlSource;
using Silk.NET.Core;
using SdlApi = Silk.NET.SDL.Sdl;

namespace Nova.Framework.Tests;

/// <summary>
/// Fifth source file of <see cref="WindowTextBlockTests"/> (same partial class keeps xunit's
/// per-class collection serialized — concurrent SDL window creation races the offscreen driver).
///
/// Regression test for the window-manager close button: SDL delivers
/// <c>SDL_EVENT_WINDOW_CLOSE_REQUESTED</c> for the window, and <c>CompositionFrame.ProcessEvent</c>
/// consumed it as "this frame is closing" and returned false WITHOUT handing the event to the
/// source — so <c>SdlPresentationSource.Dispatch</c> never routed WM_CLOSE into the WPF window and
/// no <c>Closing</c>/<c>Close</c> ever ran. The pump then idled on the closing frame, which is why
/// clicking X did nothing at all (the compositor reports the window as not responding).
///
/// RED before the fix (offscreen driver): <c>Closing</c> never fires and the source is never
/// disposed. GREEN after: the request runs the window's close path and drains the Duce bindings.
/// </summary>
public sealed partial class WindowTextBlockTests
{
    [Fact]
    public void WindowCloseRequest_FromWindowManager_RunsTheWindowClosePath()
    {
        var window = new Window
        {
            Width = 240,
            Height = 120,
            Content = new TextBlock { Text = "close me" },
        };
        window.Show();
        try
        {
            var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));

            var closingRan = false;
            var closedRan = false;
            window.Closing += (_, _) => closingRan = true;
            window.Closed += (_, _) => closedRan = true;

            PushCloseRequest(source);
            while (source.TryPump(out SdlEvent ev))
            {
                source.Dispatch(ev);
            }

            Assert.True(closingRan);
            Assert.True(closedRan);
            Assert.True(source.IsDisposed);
            Assert.Equal(0, CountBindings());
            Assert.Equal(0, CountChannelMappings());
        }
        finally
        {
            // No-op when the close request already closed the window.
            window.Close();
        }
    }

    [Fact]
    public void Window_CloseAndQuit_RaiseClosedEventOnce()
    {
        var window = new Window
        {
            Width = 200,
            Height = 100,
            Content = new TextBlock { Text = "quit me" },
        };
        window.Show();
        int closedCount = 0;
        window.Closed += (_, _) => closedCount++;

        var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));
        var quit = new Silk.NET.SDL.Event
        {
            Quit = new Silk.NET.SDL.QuitEvent
            {
                Type = Silk.NET.SDL.EventType.Quit,
                Timestamp = 0,
            },
        };
        Assert.True(SdlApi.PushEvent(new Ref<Silk.NET.SDL.Event>(ref quit)));

        while (source.TryPump(out SdlEvent ev))
        {
            source.Dispatch(ev);
        }

        Assert.Equal(1, closedCount);
        Assert.True(source.IsDisposed);
    }

    [Fact]
    public void Window_WindowMoved_UpdatesLocationAndRaisesLocationChanged()
    {
        var window = new Window
        {
            Width = 200,
            Height = 100,
            Content = new TextBlock { Text = "move me" },
        };
        window.Show();
        try
        {
            var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));
            bool locationChanged = false;
            window.LocationChanged += (_, _) => locationChanged = true;

            source.Dispatch(new SdlEvent(
                SdlEventKind.WindowMoved,
                new WindowHandle(source.Handle),
                new Nova.Geometry.Point(140, 220),
                Nova.Geometry.Vector.Zero,
                Nova.Sdl.MouseButton.None,
                0,
                null));

            Assert.True(locationChanged);
            Assert.Equal(140, window.Left, 1);
            Assert.Equal(220, window.Top, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void WindowCloseRequest_CanceledInClosing_KeepsPumpAliveForSubsequentEvents()
    {
        var window = new Window
        {
            Width = 200,
            Height = 100,
            Content = new TextBlock { Text = "cancel close" },
        };
        int closingCalls = 0;
        bool cancelClose = true;
        window.Closing += (_, e) =>
        {
            closingCalls++;
            e.Cancel = cancelClose;
        };

        window.Show();
        try
        {
            var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));
            while (source.TryPump(out _))
            {
            }

            PushCloseRequest(source);
            while (source.TryPump(out SdlEvent ev))
            {
                source.Dispatch(ev);
            }

            Assert.Equal(1, closingCalls);
            Assert.False(source.IsDisposed);
            Assert.False(source.IsClosing);

            // Push a subsequent event: pump must still deliver it instead of idling dead.
            int mouseUps = 0;
            window.MouseLeftButtonUp += (_, _) => mouseUps++;
            PushMouseUp(source, 50, 50);
            while (source.TryPump(out SdlEvent ev))
            {
                source.Dispatch(ev);
            }

            Assert.Equal(1, mouseUps);
        }
        finally
        {
            cancelClose = false;
            window.Close();
        }
    }

    [Fact]
    public void Window_FocusGainedAndLost_ToggleIsActiveEventsAndKeyboardActiveSource()
    {
        var window = new Window
        {
            Width = 200,
            Height = 100,
            Content = new TextBlock { Text = "activate me" },
        };
        int activated = 0;
        int deactivated = 0;
        window.Activated += (_, _) => activated++;
        window.Deactivated += (_, _) => deactivated++;

        window.Show();
        try
        {
            var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));

            source.Dispatch(new SdlEvent(
                SdlEventKind.WindowFocusGained,
                new WindowHandle(source.Handle),
                default,
                Nova.Geometry.Vector.Zero,
                Nova.Sdl.MouseButton.None,
                0,
                null));

            Assert.True(window.IsActive);
            Assert.Equal(1, activated);
            Assert.Same(source, System.Windows.Input.Keyboard.PrimaryDevice.ActiveSource);

            source.Dispatch(new SdlEvent(
                SdlEventKind.WindowFocusLost,
                new WindowHandle(source.Handle),
                default,
                Nova.Geometry.Vector.Zero,
                Nova.Sdl.MouseButton.None,
                0,
                null));

            Assert.False(window.IsActive);
            Assert.Equal(1, deactivated);
            Assert.Null(System.Windows.Input.Keyboard.PrimaryDevice.ActiveSource);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Window_RestoreBounds_PreservesNormalSizeWhileMaximized()
    {
        var window = new Window
        {
            Width = 320,
            Height = 200,
            Content = new TextBlock { Text = "restore bounds" },
        };
        window.Show();
        try
        {
            var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));
            source.SetBounds(50, 60, 320, 200, move: true, resize: true);

            // Maximize and grow window bounds as compositor would.
            source.Dispatch(new SdlEvent(SdlEventKind.WindowMaximized, new WindowHandle(source.Handle), default, Nova.Geometry.Vector.Zero, Nova.Sdl.MouseButton.None, 0, null));
            source.SetBounds(0, 0, 1280, 720, move: false, resize: true);

            Assert.Equal(WindowState.Maximized, window.WindowState);
            Rect restore = window.RestoreBounds;
            Assert.Equal(320, restore.Width, 1);
            Assert.Equal(200, restore.Height, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Window_InteractiveWindowResized_UpdatesWindowWidthAndHeight()
    {
        var window = new Window
        {
            Width = 240,
            Height = 160,
            Content = new TextBlock { Text = "resize me" },
        };
        window.Show();
        try
        {
            var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));
            source.SetBounds(0, 0, 420, 300, move: false, resize: true);
            source.Dispatch(new SdlEvent(SdlEventKind.WindowResized, new WindowHandle(source.Handle), default, new Nova.Geometry.Vector(420, 300), Nova.Sdl.MouseButton.None, 0, null));

            Assert.Equal(420, window.Width, 1);
            Assert.Equal(300, window.Height, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Window_ShowInTaskbarFalse_DoesNotCreateExtraPresentationSource()
    {
        int before = PresentationSource.CurrentSources.Cast<PresentationSource>().Count();
        var window = new Window
        {
            Width = 200,
            Height = 100,
            ShowInTaskbar = false,
            Content = new TextBlock { Text = "no taskbar" },
        };
        window.Show();
        try
        {
            Assert.Equal(before + 1, PresentationSource.CurrentSources.Cast<PresentationSource>().Count());
        }
        finally
        {
            window.Close();
        }
    }

    private static unsafe void PushMouseUp(SdlPresentationSource source, float x, float y)
    {
        var sdlWindow = new Silk.NET.SDL.WindowHandle((void*)source.Handle);
        var up = new Silk.NET.SDL.Event
        {
            Button = new Silk.NET.SDL.MouseButtonEvent
            {
                Type = Silk.NET.SDL.EventType.MouseButtonUp,
                Timestamp = 0,
                WindowID = SdlApi.GetWindowID(sdlWindow),
                Button = 1,
                X = x,
                Y = y,
            },
        };

        Assert.True(SdlApi.PushEvent(new Ref<Silk.NET.SDL.Event>(ref up)));
    }

    private static unsafe void PushCloseRequest(SdlPresentationSource source)
    {
        var sdlWindow = new Silk.NET.SDL.WindowHandle((void*)source.Handle);
        var close = new Silk.NET.SDL.Event
        {
            Window = new Silk.NET.SDL.WindowEvent
            {
                Type = Silk.NET.SDL.EventType.WindowCloseRequested,
                Timestamp = 0,
                WindowID = SdlApi.GetWindowID(sdlWindow),
            },
        };

        Assert.True(SdlApi.PushEvent(new Ref<Silk.NET.SDL.Event>(ref close)));
    }
}
