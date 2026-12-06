using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Nova.Framework.Tests;

public sealed partial class WindowTextBlockTests
{
    private sealed record ClipboardPayload(string Name, int Value);

    [Fact]
    public void Clipboard_SetDataAsJson_AndTryGetData_RoundTripsWithoutOle()
    {
        var window = new Window { Width = 120, Height = 80 };
        window.Show();
        try
        {
            const string format = "Nova.CustomPayload";
            var expected = new ClipboardPayload("alpha", 42);

            Clipboard.SetDataAsJson(format, expected);
            Assert.True(Clipboard.ContainsData(format));
            Assert.True(Clipboard.TryGetData(format, out ClipboardPayload? actual));
            Assert.Equal(expected, actual);

            Assert.True(Clipboard.TryGetData(format, static _ => typeof(ClipboardPayload), out ClipboardPayload? resolved));
            Assert.Equal(expected, resolved);

            Assert.False(Clipboard.TryGetData("Nova.MissingFormat", out ClipboardPayload? missing));
            Assert.Null(missing);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Clipboard_Audio_RoundTripsThroughSdlMime()
    {
        var window = new Window { Width = 120, Height = 80 };
        window.Show();
        try
        {
            byte[] wav = [82, 73, 70, 70, 36, 0, 0, 0, 87, 65, 86, 69];
            Clipboard.SetAudio(wav);
            Assert.True(Clipboard.ContainsAudio());
            using Stream? read = Clipboard.GetAudioStream();
            Assert.NotNull(read);
            using MemoryStream ms = new();
            read!.CopyTo(ms);
            Assert.Equal(wav, ms.ToArray());
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Window_TaskbarItemInfo_OnLinux_DoesNotActivateWin32Com()
    {
        var window = new Window
        {
            Width = 160,
            Height = 100,
            TaskbarItemInfo = new TaskbarItemInfo
            {
                ProgressState = TaskbarItemProgressState.Normal,
                ProgressValue = 0.5,
                Description = "Building"
            }
        };
        window.Show();
        try
        {
            window.TaskbarItemInfo.ProgressValue = 0.75;
            Assert.Equal(0.75, window.TaskbarItemInfo.ProgressValue);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void HwndHost_OnLinux_ThrowsPlatformNotSupported()
    {
        var host = new StubHwndHost();
        var window = new Window
        {
            Width = 160,
            Height = 100,
            Content = host
        };
        try
        {
            _ = Assert.Throws<PlatformNotSupportedException>(() => window.Show());
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void GlyphTypeface_GetGlyphOutline_OnLinux_ThrowsPlatformNotSupportedInsteadOfDllNotFound()
    {
        var typeface = new Typeface(new FontFamily("DejaVu Sans"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (!typeface.TryGetGlyphTypeface(out GlyphTypeface? glyphTypeface) || glyphTypeface is null)
        {
            return;
        }

        ushort glyphIndex = glyphTypeface.CharacterToGlyphMap.TryGetValue('A', out ushort g) ? g : (ushort)0;
        _ = Assert.Throws<PlatformNotSupportedException>(() => glyphTypeface.GetGlyphOutline(glyphIndex, 16.0, 16.0));
    }

    private sealed class StubHwndHost : HwndHost
    {
        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            return new HandleRef(this, IntPtr.Zero);
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
        }
    }
}
