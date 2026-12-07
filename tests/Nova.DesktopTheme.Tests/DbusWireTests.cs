using System.Text;

namespace Nova.DesktopTheme.Tests;

public sealed class DbusWireTests
{
    [Fact]
    public void BuildMethodCall_Read_RoundTripsSignature()
    {
        byte[] message = DbusWire.BuildMethodCall(
            42,
            "org.freedesktop.portal.Desktop",
            "/org/freedesktop/portal/desktop",
            "org.freedesktop.portal.Settings",
            "Read",
            "ss",
            ["org.freedesktop.appearance", "color-scheme"]);
        Assert.Equal(0x6c, message[0]);
        Assert.Equal(DbusWire.MessageTypeMethodCall, message[1]);
        Assert.Equal(0, message[2]);
        Assert.Equal(1, message[3]);
        uint bodyLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(4, 4));
        uint serial = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(8, 4));
        uint fieldsLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(12, 4));
        Assert.Equal(42u, serial);

        // No duplicate fixed header: offset 16 starts with field code 1 (PATH), not 'l' (0x6c).
        Assert.Equal(DbusWire.HeaderFieldPath, message[16]);

        int bodyStart = 16 + (int)((fieldsLength + 7) & ~7u);
        Assert.Equal(bodyStart + (int)bodyLength, message.Length);

        DbusWire.HeaderFields parsed = DbusWire.ParseHeaderFields(message.AsSpan(16, (int)fieldsLength));
        Assert.Equal("org.freedesktop.portal.Settings", parsed.Interface);
        Assert.Equal("Read", parsed.Member);
        Assert.Equal("ss", parsed.Signature);

        // Decode body strings at exact 8-byte aligned bodyStart.
        int off = bodyStart;
        Assert.Equal("org.freedesktop.appearance", DbusWire.ReadValue(message, ref off, "s"));
        Assert.Equal("color-scheme", DbusWire.ReadValue(message, ref off, "s"));
        Assert.Equal(message.Length, off);
    }

    [Fact]
    public void ParseUnixPath_StripsGuidAndTransportParameters()
    {
        Assert.Equal(
            "/run/user/1000/bus",
            DbusConnection.ParseUnixPath("unix:path=/run/user/1000/bus,guid=deadbeef"));
        Assert.Equal(
            "\0/tmp/dbus-abc",
            DbusConnection.ParseUnixPath("unix:abstract=/tmp/dbus-abc,guid=123456"));
        Assert.Equal(
            "/tmp/my bus/sock",
            DbusConnection.ParseUnixPath("unix:guid=99,path=/tmp/my%20bus/sock"));
    }

    [Fact]
    public async Task MockDbusServer_ReadsPortalBatchAndReceivesPersistentSignals()
    {
        string sockPath = Path.Combine(Path.GetTempPath(), $"nova-dbus-test-{Guid.NewGuid():N}.sock");
        using var listener = new System.Net.Sockets.Socket(
            System.Net.Sockets.AddressFamily.Unix,
            System.Net.Sockets.SocketType.Stream,
            System.Net.Sockets.ProtocolType.Unspecified);
        listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(sockPath));
        listener.Listen(4);

        string busAddress = $"unix:path={sockPath},guid=0123456789abcdef";
        bool sawAddMatch = false;
        using var readyForSignals = new ManualResetEventSlim(false);

        var serverTask = Task.Run(() =>
        {
            // Connection 1: TryReadAppearanceKeys (Hello + Read color-scheme + Read accent-color).
            using (System.Net.Sockets.Socket client = listener.Accept())
            {
                AcceptAuth(client);
                (uint helloSerial, _, _) = ReadServerMessage(client);
                SendMethodReturn(client, helloSerial, EncodeString(":1.42"));

                (uint schemeSerial, _, byte[] schemeBody) = ReadServerMessage(client);
                int off = 0;
                _ = DbusWire.ReadValue(schemeBody, ref off, "s");
                Assert.Equal("color-scheme", DbusWire.ReadValue(schemeBody, ref off, "s"));
                SendMethodReturn(client, schemeSerial, EncodeVariantUInt(1u));

                (uint accentSerial, _, byte[] accentBody) = ReadServerMessage(client);
                off = 0;
                _ = DbusWire.ReadValue(accentBody, ref off, "s");
                Assert.Equal("accent-color", DbusWire.ReadValue(accentBody, ref off, "s"));
                SendMethodReturn(client, accentSerial, EncodeVariantAccent(0.0, 0.5, 1.0));
            }

            // Connection 2: PortalSignalMonitor (Hello + AddMatch + two SettingChanged signals).
            using (System.Net.Sockets.Socket client = listener.Accept())
            {
                AcceptAuth(client);
                (uint helloSerial, _, _) = ReadServerMessage(client);
                SendMethodReturn(client, helloSerial, EncodeString(":1.43"));

                (uint matchSerial, DbusWire.HeaderFields matchFields, _) = ReadServerMessage(client);
                sawAddMatch = matchFields.Member == "AddMatch";
                SendMethodReturn(client, matchSerial, []);

                readyForSignals.Wait(TimeSpan.FromSeconds(5));
                SendSettingChangedSignal(client, "org.freedesktop.appearance", "color-scheme");
                SendSettingChangedSignal(client, "org.freedesktop.appearance", "accent-color");
                Thread.Sleep(150);
            }
        });

        try
        {
            Dictionary<string, object?> batch = DbusConnection.TryReadAppearanceKeys(
                "org.freedesktop.appearance",
                ["color-scheme", "accent-color"],
                busAddress);
            Assert.Equal(1u, batch["color-scheme"]);
            Assert.Equal((0.0, 0.5, 1.0), batch["accent-color"]);

            int signalCount = 0;
            using var gotTwo = new ManualResetEventSlim(false);
            using var monitor = new PortalSignalMonitor(busAddress);
            monitor.AppearanceChanged += (_, _) =>
            {
                if (Interlocked.Increment(ref signalCount) >= 2)
                {
                    gotTwo.Set();
                }
            };
            readyForSignals.Set();
            Assert.True(gotTwo.Wait(TimeSpan.FromSeconds(5)), $"expected 2 signals, got {signalCount}");
            Assert.True(sawAddMatch);
        }
        finally
        {
            await serverTask.ConfigureAwait(true);
            if (File.Exists(sockPath))
            {
                File.Delete(sockPath);
            }
        }
    }

    private static void AcceptAuth(System.Net.Sockets.Socket client)
    {
        byte[] one = new byte[1];
        var sb = new StringBuilder();
        while (true)
        {
            Assert.Equal(1, client.Receive(one));
            if (one[0] == (byte)'\n')
            {
                break;
            }

            sb.Append((char)one[0]);
        }

        Assert.Contains("AUTH EXTERNAL", sb.ToString(), StringComparison.Ordinal);
        _ = client.Send(Encoding.ASCII.GetBytes("OK 0123456789abcdef\r\n"));

        sb.Clear();
        while (true)
        {
            Assert.Equal(1, client.Receive(one));
            if (one[0] == (byte)'\n')
            {
                break;
            }

            sb.Append((char)one[0]);
        }

        Assert.Equal("BEGIN", sb.ToString().TrimEnd('\r'));
    }

    private static (uint Serial, DbusWire.HeaderFields Fields, byte[] Body) ReadServerMessage(System.Net.Sockets.Socket client)
    {
        byte[] hdr = ReadExact(client, 16);
        uint bodyLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(4, 4));
        uint serial = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8, 4));
        uint fieldsLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(12, 4));
        int padded = (int)((fieldsLen + 7) & ~7u);
        byte[] fieldBytes = ReadExact(client, padded);
        DbusWire.HeaderFields fields = DbusWire.ParseHeaderFields(fieldBytes.AsSpan(0, (int)fieldsLen));
        byte[] body = bodyLen > 0 ? ReadExact(client, (int)bodyLen) : [];
        return (serial, fields, body);
    }

    private static byte[] ReadExact(System.Net.Sockets.Socket s, int count)
    {
        byte[] buf = new byte[count];
        int pos = 0;
        while (pos < count)
        {
            int n = s.Receive(buf, pos, count - pos, System.Net.Sockets.SocketFlags.None);
            Assert.True(n > 0);
            pos += n;
        }

        return buf;
    }

    private static void SendMethodReturn(System.Net.Sockets.Socket client, uint replySerial, byte[] body)
    {
        var fields = new MemoryStream();
        fields.WriteByte(DbusWire.HeaderFieldReplySerial);
        fields.WriteByte(1);
        fields.WriteByte((byte)'u');
        fields.WriteByte(0);
        WriteUInt32(fields, replySerial);
        byte[] fieldBytes = fields.ToArray();

        var msg = new MemoryStream();
        msg.WriteByte(0x6c);
        msg.WriteByte(DbusWire.MessageTypeMethodReturn);
        msg.WriteByte(0);
        msg.WriteByte(1);
        WriteUInt32(msg, (uint)body.Length);
        WriteUInt32(msg, replySerial + 100);
        WriteUInt32(msg, (uint)fieldBytes.Length);
        msg.Write(fieldBytes, 0, fieldBytes.Length);
        while ((msg.Position & 7) != 0)
        {
            msg.WriteByte(0);
        }

        msg.Write(body, 0, body.Length);
        _ = client.Send(msg.ToArray());
    }

    private static void SendSettingChangedSignal(System.Net.Sockets.Socket client, string ns, string key)
    {
        var fields = new MemoryStream();
        WriteFieldString(fields, DbusWire.HeaderFieldInterface, "org.freedesktop.portal.Settings");
        WriteFieldString(fields, DbusWire.HeaderFieldMember, "SettingChanged");
        byte[] fieldBytes = fields.ToArray();

        var body = new MemoryStream();
        byte[] nsBytes = Encoding.UTF8.GetBytes(ns);
        WriteUInt32(body, (uint)nsBytes.Length);
        body.Write(nsBytes, 0, nsBytes.Length);
        body.WriteByte(0);
        while ((body.Position & 3) != 0)
        {
            body.WriteByte(0);
        }

        byte[] keyBytes = Encoding.UTF8.GetBytes(key);
        WriteUInt32(body, (uint)keyBytes.Length);
        body.Write(keyBytes, 0, keyBytes.Length);
        body.WriteByte(0);
        byte[] bodyBytes = body.ToArray();

        var msg = new MemoryStream();
        msg.WriteByte(0x6c);
        msg.WriteByte(DbusWire.MessageTypeSignal);
        msg.WriteByte(0);
        msg.WriteByte(1);
        WriteUInt32(msg, (uint)bodyBytes.Length);
        WriteUInt32(msg, 999);
        WriteUInt32(msg, (uint)fieldBytes.Length);
        msg.Write(fieldBytes, 0, fieldBytes.Length);
        while ((msg.Position & 7) != 0)
        {
            msg.WriteByte(0);
        }

        msg.Write(bodyBytes, 0, bodyBytes.Length);
        _ = client.Send(msg.ToArray());
    }

    private static void WriteFieldString(Stream stream, byte code, string value)
    {
        while ((stream.Position & 7) != 0)
        {
            stream.WriteByte(0);
        }

        stream.WriteByte(code);
        stream.WriteByte(1);
        stream.WriteByte((byte)'s');
        stream.WriteByte(0);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt32(stream, (uint)bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
        stream.WriteByte(0);
    }

    private static byte[] EncodeString(string s)
    {
        var ms = new MemoryStream();
        byte[] bytes = Encoding.UTF8.GetBytes(s);
        WriteUInt32(ms, (uint)bytes.Length);
        ms.Write(bytes, 0, bytes.Length);
        ms.WriteByte(0);
        return ms.ToArray();
    }

    private static byte[] EncodeVariantUInt(uint value)
    {
        var ms = new MemoryStream();
        ms.WriteByte(1);
        ms.WriteByte((byte)'v');
        ms.WriteByte(0);
        ms.WriteByte(1);
        ms.WriteByte((byte)'u');
        ms.WriteByte(0);
        while ((ms.Position & 3) != 0)
        {
            ms.WriteByte(0);
        }

        WriteUInt32(ms, value);
        return ms.ToArray();
    }

    private static byte[] EncodeVariantAccent(double r, double g, double b)
    {
        var ms = new MemoryStream();
        ms.WriteByte(5);
        ms.Write(Encoding.ASCII.GetBytes("(ddd)"));
        ms.WriteByte(0);
        while ((ms.Position & 7) != 0)
        {
            ms.WriteByte(0);
        }

        WriteDouble(ms, r);
        WriteDouble(ms, g);
        WriteDouble(ms, b);
        return ms.ToArray();
    }

    [Fact]
    public void ParseVariantReply_UIntVariant_Parses()
    {
        // Reply body for Read → (v): struct at offset 0, variant (g 'u' + uint32 1).
        var body = new MemoryStream();
        body.WriteByte(1);       // 'g' length
        body.WriteByte((byte)'u');
        body.WriteByte(0);
        body.Write(new byte[1]); // pad 'u' to 4
        WriteUInt32(body, 1);
        (string signature, object? value) = DbusWire.ParseVariantReply(body.ToArray());
        Assert.Equal("u", signature);
        Assert.Equal(1u, value);
    }

    [Fact]
    public void ParseVariantReply_AccentStruct_Parses()
    {
        // (v) with signature "(ddd)" and three doubles.
        var body = new MemoryStream();
        body.WriteByte(5);       // signature length "(ddd)"
        body.Write(Encoding.ASCII.GetBytes("(ddd)"));
        body.WriteByte(0);
        body.Write(new byte[1]); // pad '(' to 8
        WriteDouble(body, 0.039215687662363052);
        WriteDouble(body, 0.62745100259780884);
        WriteDouble(body, 0.90196079015731812);
        (string signature, object? value) = DbusWire.ParseVariantReply(body.ToArray());
        Assert.Equal("(ddd)", signature);
        double[] channels = Assert.IsType<double[]>(value);
        Assert.Equal(0.039215687662363052, channels[0]);
        Assert.Equal(0.62745100259780884, channels[1]);
        Assert.Equal(0.90196079015731812, channels[2]);
    }

    [Fact]
    public void ParseVariantReply_UnsupportedSignature_Throws()
    {
        var body = new MemoryStream();
        body.WriteByte(1);
        body.WriteByte((byte)'x');
        body.WriteByte(0);
        _ = Assert.Throws<DbusProtocolException>(() => DbusWire.ParseVariantReply(body.ToArray()));
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteDouble(Stream stream, double value)
    {
        Span<byte> buffer = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(buffer, BitConverter.DoubleToInt64Bits(value));
        stream.Write(buffer);
    }
}
