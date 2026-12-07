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
    public void GlyphTypeface_GetGlyphOutline_OnLinux_ExtractsRealVectorOutline()
    {
        var typeface = new Typeface(new FontFamily("DejaVu Sans"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out GlyphTypeface? glyphTypeface));
        Assert.NotNull(glyphTypeface);

        ushort glyphIndex = glyphTypeface!.CharacterToGlyphMap['A'];
        System.Windows.Media.Geometry outline = glyphTypeface.GetGlyphOutline(glyphIndex, 32.0, 32.0);
        Assert.False(outline.Bounds.IsEmpty);
        Assert.True(outline.Bounds.Width > 5 && outline.Bounds.Height > 10,
            $"expected real 'A' outline bounds at 32px, got {outline.Bounds}");
    }

    [Fact]
    public void Typeface_BoldAndRegular_ResolveDistinctFontFaces()
    {
        var regular = new Typeface(new FontFamily("DejaVu Sans"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var bold = new Typeface(new FontFamily("DejaVu Sans"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        Assert.True(regular.TryGetGlyphTypeface(out GlyphTypeface? regFace));
        Assert.True(bold.TryGetGlyphTypeface(out GlyphTypeface? boldFace));
        Assert.Equal(FontWeights.Normal, regFace!.Weight);
        Assert.Equal(FontWeights.Bold, boldFace!.Weight);
        Assert.NotEqual(regFace.FontUri, boldFace.FontUri);
    }

    [Fact]
    public void TextBox_SpellCheck_OnLinux_UsesNovaHunspellAndSuggestsCorrections()
    {
        string tempXdg = Directory.CreateTempSubdirectory("nova-wpf-spell-").FullName;
        string hunspellDir = Path.Combine(tempXdg, "hunspell");
        Directory.CreateDirectory(hunspellDir);
        File.WriteAllText(Path.Combine(hunspellDir, "en_US.aff"), "SET UTF-8\nTRY abcdefghijklmnopqrstuvwxyz\n");
        File.WriteAllText(Path.Combine(hunspellDir, "en_US.dic"), "3\nhello\nworld\ntest\n");

        string? prevXdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", tempXdg);
        try
        {
            var box = new System.Windows.Controls.TextBox
            {
                Width = 200,
                Height = 40,
                Text = "hello wrold",
                Language = System.Windows.Markup.XmlLanguage.GetLanguage("en-US")
            };
            System.Windows.Controls.SpellCheck.SetIsEnabled(box, true);

            var window = new Window { Width = 240, Height = 80, Content = box };
            window.Show();
            try
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    () => { },
                    System.Windows.Threading.DispatcherPriority.Background);
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    () => { },
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.Null(box.GetSpellingError(1)); // "hello" is clean
                System.Windows.Controls.SpellingError? error = box.GetSpellingError(7); // "wrold"
                Assert.NotNull(error);
                Assert.Contains("world", error!.Suggestions);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", prevXdg);
            Directory.Delete(tempXdg, recursive: true);
        }
    }

    [Fact]
    public void SystemParameters_IconMetricsCaptionHeightSpiAndAero2CornerRadius_WorkOnLinux()
    {
        Assert.True(SystemParameters.IconHorizontalSpacing > 0);
        Assert.True(SystemParameters.IconVerticalSpacing > 0);
        Assert.True(SystemParameters.IconTitleWrap);
        Assert.Equal(23.0, SystemParameters.WindowCaptionHeight, 1);
        Assert.Equal(400, SystemParameters.MenuShowDelay);
        Assert.Equal(31, SystemParameters.KeyboardSpeed);
        Assert.True(SystemParameters.DropShadow);
        // Under default Aero2 theme, WindowCornerRadius must be non-zero (Aero/Aero2 branch).
        CornerRadius radius = SystemParameters.WindowCornerRadius;
        Assert.True(radius.TopLeft > 0, $"expected non-zero Aero2 WindowCornerRadius, got {radius}");
    }

    [Fact]
    public void LinuxTraps_RtfLoadSoundPlayerMediaPlayerSerializerProviderAndFileDialogWithOwner_DoNotCrashWithWin32Errors()
    {
        // 1. RichTextBox RTF load with \fonttbl must not throw NRE on Registry.LocalMachine.
        var rtb = new System.Windows.Controls.RichTextBox();
        const string rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}Hello RTF}";
        using (var ms = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(rtf)))
        {
            var range = new System.Windows.Documents.TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            range.Load(ms, DataFormats.Rtf);
            Assert.Contains("Hello RTF", range.Text, StringComparison.Ordinal);
        }

        // 2. MediaPlayer.Open must throw PlatformNotSupportedException (not DllNotFoundException for wpfgfx).
        var player = new System.Windows.Media.MediaPlayer();
        _ = Assert.Throws<PlatformNotSupportedException>(() => player.Open(new Uri("test.wav", UriKind.Relative)));

        // 3. SoundPlayerAction must be a safe no-op on Linux (not throw PNSE/DllNotFoundException).
        using var sound = new System.Windows.Controls.SoundPlayerAction { Source = new Uri("pack://application:,,,/missing.wav") };
        Assert.NotNull(sound.Source);

        // 4. SerializerProvider must not throw NRE on Registry.LocalMachine.
        var provider = new System.Windows.Documents.Serialization.SerializerProvider();
        Assert.NotNull(provider.InstalledSerializers);

        // 5. VisualDiagnostics.VisualTreeChanged triggers EnableHelper.GetDevModeFromRegistry (must not throw NRE).
        EventHandler<System.Windows.Diagnostics.VisualTreeChangeEventArgs> noop = (_, _) => { };
        System.Windows.Diagnostics.VisualDiagnostics.VisualTreeChanged += noop;
        System.Windows.Diagnostics.VisualDiagnostics.VisualTreeChanged -= noop;

        // 6. OpenFileDialog.ShowDialog(Window) must route to Linux SDL path (invalid filter completes synchronously -> false, not COM PNSE).
        var window = new Window { Width = 200, Height = 100 };
        window.Show();
        try
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Invalid|bad*pattern" };
            bool? result = dlg.ShowDialog(window);
            Assert.True(result is null or false);
        }
        finally
        {
            window.Close();
        }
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
