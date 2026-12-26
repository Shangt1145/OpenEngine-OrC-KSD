using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class StartupIntro
{
    internal static void Play()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "web", "collection", "startup");
        if (!File.Exists(Path.Combine(assets, "OpenEngine.webm"))) return;

        var bounds = Screen.FromPoint(Cursor.Position).Bounds;
        using var form = new Form
        {
            Text = "OpenEngine",
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Bounds = bounds,
            BackColor = Color.Black,
            KeyPreview = true,
            ShowInTaskbar = false,
        };
        using var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
        using var timeout = new System.Windows.Forms.Timer { Interval = 8000 };
        timeout.Tick += (_, _) => form.Close();
        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) form.Close();
        };
        form.Controls.Add(view);
        form.Shown += async (_, _) =>
        {
            timeout.Start();
            try
            {
                var profile = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "OrC-KSD", "StartupWebView");
                var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                if (form.IsDisposed) return;
                await view.EnsureCoreWebView2Async(environment);
                if (form.IsDisposed) return;

                var core = view.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.SetVirtualHostNameToFolderMapping("intro.orc.local", assets, CoreWebView2HostResourceAccessKind.Deny);
                core.WebMessageReceived += (_, e) =>
                {
                    var status = e.TryGetWebMessageAsString();
                    Console.WriteLine("OPENENGINE_INTRO " + status);
                    if (status is "ended" or "error") form.Close();
                };
                core.NavigationCompleted += (_, e) =>
                {
                    if (!e.IsSuccess) form.Close();
                };
                core.ProcessFailed += (_, _) => form.Close();
                core.Navigate("https://intro.orc.local/index.html");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("OpenEngine intro: " + ex.Message);
                if (!form.IsDisposed) form.Close();
            }
        };
        form.ShowDialog();
    }
}
