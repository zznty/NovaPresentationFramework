namespace System.Windows.Forms.Integration;

/// <summary>
/// Platform-unsupported stub for WinForms interop host on non-Windows runtimes.
/// </summary>
public class WindowsFormsHost
{
    public WindowsFormsHost()
    {
        throw new PlatformNotSupportedException("WinForms interop (WindowsFormsHost) is only supported on Windows.");
    }
}

/// <summary>
/// Platform-unsupported stub for WinForms WPF element host on non-Windows runtimes.
/// </summary>
public class ElementHost
{
    public ElementHost()
    {
        throw new PlatformNotSupportedException("WinForms interop (ElementHost) is only supported on Windows.");
    }
}
