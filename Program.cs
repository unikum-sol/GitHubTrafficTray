namespace GitHubTrafficTray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Nur eine Instanz, damit nicht zwei Prozesse dieselbe Datendatei schreiben
        using var mutex = new Mutex(true, @"Local\GitHubTrafficTray-unikum-sol", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("GitHub Traffic Tray läuft bereits (siehe Infobereich).", AppConfig.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) =>
            MessageBox.Show("Unerwarteter Fehler:\n\n" + e.Exception, AppConfig.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);

        // Einstellungen zuerst, weil der Token zum eingestellten Konto gehört
        var settings = Storage.LoadSettings(out string? settingsWarning);
        string owner = settings.Owner;

        // Gespeicherten Token prüfen. Nur wenn das klappt, wird ohne Dialog gestartet.
        var stored = Task.Run(() => StoredToken.TryAsync(owner)).GetAwaiter().GetResult();
        GitHubClient? client = stored.Client;
        string? login = stored.Login;

        if (client is null)
        {
            using var dlg = new TokenForm(owner, stored.Token, stored.Error);
            if (dlg.ShowDialog() != DialogResult.OK || dlg.Client is null) return;
            client = dlg.Client;
            login = dlg.UserLogin;
        }

        using var context = new TrayApplicationContext(client, login, settings, settingsWarning);
        Application.Run(context);
    }
}
