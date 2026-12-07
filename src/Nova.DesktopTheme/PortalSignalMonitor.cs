using System.Net.Sockets;

namespace Nova.DesktopTheme;

/// <summary>
/// Listens for the xdg-desktop-portal <c>SettingChanged</c> signal on the session bus and
/// raises <see cref="AppearanceChanged"/> when the <c>org.freedesktop.appearance</c> namespace
/// changes (dark/light or accent). Connects via <see cref="DbusConnection.TryConnect"/>
/// (AUTH EXTERNAL + Hello), subscribes via <c>org.freedesktop.DBus.AddMatch</c>, and stays
/// alive reading framed D-Bus messages until disposed.
/// </summary>
public sealed class PortalSignalMonitor : IDisposable
{
    private const string MatchRule =
        "type='signal',interface='org.freedesktop.portal.Settings',member='SettingChanged'";

    private readonly DbusConnection.Session? _session;
    private readonly Thread? _thread;
    private int _disposed;

    public PortalSignalMonitor()
        : this(busAddress: null)
    {
    }

    internal PortalSignalMonitor(string? busAddress)
    {
        DbusConnection.Session? session = null;
        try
        {
            session = DbusConnection.TryConnect(busAddress);
            if (session is null)
            {
                return;
            }

            if (session.Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "AddMatch", "s", [MatchRule]) is null)
            {
                return;
            }

            session.ClearReceiveTimeout();
            _session = session;
            session = null;
            _thread = new Thread(ListenLoop)
            {
                IsBackground = true,
                Name = "nova-portal-signal"
            };
            _thread.Start();
        }
        finally
        {
            session?.Dispose();
        }
    }

    /// <summary>Raised when the portal reports an appearance setting change.</summary>
    public event EventHandler? AppearanceChanged;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _session?.ShutdownSocket();
        _session?.Dispose();
        _ = _thread?.Join(TimeSpan.FromSeconds(1));
    }

    private void ListenLoop()
    {
        try
        {
            while (_disposed == 0 && _session is not null)
            {
                (byte type, DbusWire.HeaderFields fields, byte[] body) = _session.ReadMessage();
                if (type != DbusWire.MessageTypeSignal)
                {
                    continue;
                }

                if (fields.Interface == "org.freedesktop.portal.Settings"
                    && fields.Member == "SettingChanged"
                    && IsAppearanceNamespace(body))
                {
                    AppearanceChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (DbusProtocolException)
        {
        }
    }

    private static bool IsAppearanceNamespace(byte[] body)
    {
        if (body.Length == 0)
        {
            return true;
        }

        try
        {
            int offset = 0;
            object? ns = DbusWire.ReadValue(body, ref offset, "s");
            return ns is string s && string.Equals(s, "org.freedesktop.appearance", StringComparison.Ordinal);
        }
        catch (DbusProtocolException)
        {
            return false;
        }
    }
}
