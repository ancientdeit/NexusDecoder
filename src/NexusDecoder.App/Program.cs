using System.Windows.Forms;

namespace NexusDecoder.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (args is ["--smoke-test", var marker]) return RunSmokeTest(marker);
        if (args.Length != 0) return 2;

        using var form = new MainForm(restoreLastGame: true);
        Application.Run(form);
        return 0;
    }

    private static int RunSmokeTest(string marker)
    {
        var exitCode = 1;
        using var form = new MainForm(restoreLastGame: false);
        form.Shown += (_, _) => form.BeginInvoke(() =>
        {
            try
            {
                using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(stream);
                writer.WriteLine("NexusDecoder.MainForm shown");
                writer.Flush();
                exitCode = 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
            }
            finally
            {
                form.Close();
            }
        });
        Application.Run(form);
        return exitCode;
    }
}
