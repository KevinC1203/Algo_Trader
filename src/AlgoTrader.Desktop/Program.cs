namespace AlgoTrader.Desktop;

/// <summary>
/// Windows WebView2 shell. On Linux the project still builds so CI can compile the
/// solution; the shell itself starts only on Windows, where it hosts the local server
/// and points WebView2 at that server (the React dist, when present).
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("AlgoTrader.Desktop is the Windows WebView2 shell.");
            Console.WriteLine("This build is running on a non-Windows host, so the window is not started.");
            Console.WriteLine("Run the local server instead: dotnet run --project src/AlgoTrader.Server");
            return 0;
        }

#if WINDOWS_DESKTOP
        return WindowsShell.Run(args);
#else
        Console.WriteLine("WebView2 host was not compiled into this build.");
        return 0;
#endif
    }
}
