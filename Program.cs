using Coffer.Infrastructure;

namespace Coffer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        using var host = new AppHost();

        Application.ThreadException += (_, e) => CrashReporter.Report(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashReporter.Report(e.ExceptionObject as Exception);

        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            SelfTest.Run(host);
            return;
        }

        using var mainForm = new MainForm(host);
        int tab = ParseTab(args);
        if (tab > 0)
        {
            mainForm.Shown += (_, _) => mainForm.SelectPage(tab);
        }

        Application.Run(mainForm);
        host.SaveSettings();
    }

    private static int ParseTab(string[] args)
    {
        int index = Array.FindIndex(args, a => a.Equals("--tab", StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out int value))
        {
            return Math.Clamp(value, 0, 3);
        }

        return 0;
    }
}
