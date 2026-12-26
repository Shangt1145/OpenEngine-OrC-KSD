using Kards.Ui.OrcxBridge;

namespace OrC.Studio;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--verify-backend"))
        {
            try
            {
                OrcxStudioBackendSmoke.Run();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("STUDIO_SMOKE FAIL: " + ex);
                return 1;
            }
        }

        ApplicationConfiguration.Initialize();
        if(args.Contains("--verify-workshop"))return StudioMainForm.VerifyWorkshop();
        if (args.Contains("--verify-ui-init"))
        {
            try
            {
                using var form = new StudioMainForm(ReadArgValue(args, "--project"), ReadArgValue(args, "--file"));
                form.SmokeInitialize();
                Console.WriteLine("STUDIO_UI_INIT OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("STUDIO_UI_INIT FAIL: " + ex);
                return 1;
            }
        }
        string? initialProject = ReadArgValue(args, "--project");
        string? initialFile = ReadArgValue(args, "--file");
        Application.Run(new StudioMainForm(initialProject, initialFile));
        return 0;
    }

    private static string? ReadArgValue(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase)) { return args[i + 1]; }
        }
        return null;
    }
}
