using AlgoTrader.Server;
using Microsoft.Web.WebView2.WinForms;

namespace AlgoTrader.Desktop;

internal static class WindowsShell
{
    public static int Run(string[] args)
    {
        var serverArgs = args.Contains("--urls", StringComparer.OrdinalIgnoreCase)
            ? args
            : args.Concat(["--urls", "http://127.0.0.1:5188"]).ToArray();
        var app = ServerHost.Build(serverArgs);
        app.StartAsync().GetAwaiter().GetResult();
        var url = app.Urls.FirstOrDefault() ?? "http://127.0.0.1:5188";

        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

        using var form = new Form
        {
            Text = "AlgoTrader",
            Width = 1440,
            Height = 900,
            StartPosition = FormStartPosition.CenterScreen,
        };
        var web = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(web);
        form.Load += async (_, _) =>
        {
            await web.EnsureCoreWebView2Async();
            web.CoreWebView2.AddHostObjectToScript("algotrader", new CertificatePicker());
            web.Source = new Uri(url);
        };

        System.Windows.Forms.Application.Run(form);
        app.StopAsync().GetAwaiter().GetResult();
        return 0;
    }
}

[System.Runtime.InteropServices.ComVisible(true)]
public sealed class CertificatePicker
{
    public string PickCertificate()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "Certificate (*.pfx;*.p12)|*.pfx;*.p12|All files|*.*",
            Title = "Fubon certificate",
        };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.FileName : "";
    }
}
