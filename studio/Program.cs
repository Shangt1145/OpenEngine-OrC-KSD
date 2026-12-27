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

        if (args.Contains("--verify-new-card-write"))
        {
            try
            {
                var svc = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot());
                var id = "zz_write_probe_" + Guid.NewGuid().ToString("N")[..6];
                var path = svc.CreateCardInSource(svc.UserCardsDir, id, svc.BuildCardTemplateSource(id, "unit"));
                Console.WriteLine("NEW_CARD_WRITE OK " + path);
                File.Delete(path);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("NEW_CARD_WRITE FAIL: " + ex);
                return 1;
            }
        }

        ApplicationConfiguration.Initialize();
        if(args is ["--verify-faces",var example])return FaceEditor.Verify(example);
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
