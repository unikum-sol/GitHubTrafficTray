using System.Net;
using System.Text.Json;

namespace GitHubTrafficTray;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private GitHubClient _gh;
    private readonly SynchronizationContext _ui;
    private bool _switchingAccount;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly CancellationTokenSource _cts = new();
    private readonly Icon _icon;
    private readonly Font _boldFont;
    private readonly MainForm _main;
    private readonly WebServer _web = new();
    private string? _webError;
    private bool _exiting;

    public TrafficStore Store { get; }
    public AppSettings Settings { get; }
    public AppStatus Status { get; } = new();

    public event Action? DataChanged;
    public event Action? StatusChanged;

    public bool IsSwitchingAccount => _switchingAccount;

    public TrayApplicationContext(GitHubClient gh, string? userLogin, AppSettings settings, string? settingsWarning)
    {
        _gh = gh;
        Status.UserLogin = userLogin;
        Status.TokenState = userLogin is null ? "nicht geprüft (beim Start nicht erreichbar)" : "gültig";

        Store = Storage.LoadStore(out string? storeWarning);
        Settings = settings;

        _icon = IconFactory.Create();
        _menu = new ContextMenuStrip();
        // Für Aufträge aus dem Webserver-Thread (Abruf-Button); das Menü hat den UI-Kontext installiert
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _boldFont = new Font(_menu.Font, FontStyle.Bold);
        _menu.Opening += (_, e) =>
        {
            BuildMenu();
            e.Cancel = false; // Ohne das bricht WinForms bei anfangs leerem Menü ab
        };
        BuildMenu();

        _tray = new NotifyIcon
        {
            Icon = _icon,
            ContextMenuStrip = _menu,
            Visible = true
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowMain();
        };

        _main = new MainForm(this, _icon);

        _timer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _timer.Tick += (_, _) =>
        {
            CheckSchedule();
            OnStatusChanged();
        };
        _timer.Start();

        UpdateTrayText();

        // Webserver: Daten bei jeder Änderung neu bereitstellen, beim Start ggf. einschalten
        DataChanged += () => { if (_web.IsRunning) UpdateWebStore(); };
        _web.FetchRequested = RequestWebFetchAsync;
        if (Settings.WebServerEnabled) TryStartWeb(Settings.WebServerPort, out _);

        foreach (var w in new[] { storeWarning, settingsWarning })
            if (w is not null)
                MessageBox.Show(w, AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);

        _tray.ShowBalloonTip(3000, AppConfig.AppName,
            "Läuft im Infobereich. Linksklick öffnet die Übersicht, Rechtsklick zeigt Status und Beenden.",
            ToolTipIcon.Info);

        if (Settings.WebServerEnabled && !_web.IsRunning)
            _tray.ShowBalloonTip(5000, AppConfig.AppName,
                $"Webserver konnte nicht gestartet werden: {_webError}", ToolTipIcon.Warning);

        // Erste Prüfung kurz nach dem Start (holt einen versäumten Tagesabruf nach)
        var startTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        startTimer.Tick += (_, _) =>
        {
            startTimer.Stop();
            startTimer.Dispose();
            CheckSchedule();
        };
        startTimer.Start();
    }

    // -----------------------------------------------------------------------
    // Zeitplan und Abruf
    // -----------------------------------------------------------------------

    private static string TodayLocalKey() => AppConfig.DateKey(DateTime.Now);

    private void CheckSchedule()
    {
        if (_exiting || Status.IsFetching || _switchingAccount) return;
        var now = DateTime.Now;
        if (Settings.LastScheduledFetchDate == TodayLocalKey()) return;
        if (now.Hour < Settings.FetchHour) return;
        if (Status.NextRetryLocal is DateTime retry && now < retry) return;
        _ = RunFetchAsync(scheduled: true);
    }

    public async Task RunFetchAsync(bool scheduled, string? kind = null)
    {
        if (Status.IsFetching || _exiting || _switchingAccount) return;

        var gh = _gh;
        string owner = Settings.Owner;
        Status.IsFetching = true;
        Status.LastStartLocal = DateTime.Now;
        Status.LastKind = kind ?? (scheduled ? "geplant" : "manuell");
        Status.Progress = "Starte …";
        OnStatusChanged();

        var progress = new Progress<string>(msg =>
        {
            if (_exiting) return;
            Status.Progress = msg;
            OnStatusChanged();
        });

        try
        {
            var result = await TrafficService.FetchAsync(gh, owner, progress, _cts.Token);
            var nowUtc = DateTime.UtcNow;
            var newRepos = Store.Merge(result, nowUtc);
            Storage.SaveStore(Store);

            Status.LastSuccess = true;
            Status.LastError = null;
            Status.RepoErrors = result.Errors;
            Status.NewRepos = newRepos;
            Status.NextRetryLocal = null;
            Status.TokenState = "gültig";

            Settings.LastSuccessfulFetchUtc = nowUtc;
            if (scheduled) Settings.LastScheduledFetchDate = TodayLocalKey();
            Storage.SaveSettings(Settings);

            DataChanged?.Invoke();
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // Programm wird beendet
        }
        catch (Exception ex)
        {
            Status.LastSuccess = false;
            Status.LastError = TrafficService.Describe(ex);
            Status.RepoErrors = new List<string>();
            if (ex is GitHubApiException { StatusCode: HttpStatusCode.Unauthorized })
                Status.TokenState = "ungültig oder abgelaufen (401) – Programm neu starten und Token neu eingeben";
            if (scheduled)
                Status.NextRetryLocal = DateTime.Now.AddMinutes(AppConfig.RetryMinutesAfterError);
        }
        finally
        {
            Status.IsFetching = false;
            Status.Progress = null;
            Status.LastEndLocal = DateTime.Now;
            if (!_exiting) OnStatusChanged();
        }
    }

    public void SetFetchHour(int hour)
    {
        if (hour < 1 || hour > 23) return;
        Settings.FetchHour = hour;
        Storage.SaveSettings(Settings);
        OnStatusChanged();
    }

    /// <summary>Erster Tag (UTC), der beim Löschen erhalten bleibt.</summary>
    public static DateTime PurgeCutoffDateUtc() => DateTime.UtcNow.Date.AddDays(-(AppConfig.PurgeKeepDays - 1));

    public int PurgeOldData()
    {
        int removed = Store.PurgeBefore(AppConfig.DateKey(PurgeCutoffDateUtc()));
        Storage.SaveStore(Store);
        DataChanged?.Invoke();
        OnStatusChanged();
        return removed;
    }

    public string NextFetchText()
    {
        if (Status.IsFetching) return "läuft gerade";
        var now = DateTime.Now;
        string hour = $"{Settings.FetchHour:00}:00";
        if (Settings.LastScheduledFetchDate == TodayLocalKey()) return $"morgen, {hour}";
        if (Status.NextRetryLocal is DateTime retry && now < retry) return $"Wiederholung um {retry:HH:mm}";
        if (now.Hour < Settings.FetchHour) return $"heute, {hour}";
        return "fällig (innerhalb einer Minute)";
    }

    public string LastSuccessText() =>
        Settings.LastSuccessfulFetchUtc is DateTime t ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") : "noch nie";

    public string RateLimitText()
    {
        var rl = _gh.RateLimit;
        return rl is null ? "unbekannt" : $"{rl.Remaining:N0} / {rl.Limit:N0} frei, Reset {rl.ResetLocal:HH:mm}";
    }

    // -----------------------------------------------------------------------
    // Tray und Menü
    // -----------------------------------------------------------------------

    private void OnStatusChanged()
    {
        if (_exiting) return;
        UpdateTrayText();
        if (_web.IsRunning) UpdateWebStatus();
        StatusChanged?.Invoke();
    }

    // -----------------------------------------------------------------------
    // Konto wechseln
    // -----------------------------------------------------------------------

    /// <summary>
    /// Fragt das neue Konto ab, bestätigt das Löschen der Daten, besorgt einen gültigen Token
    /// (gespeichert oder per Dialog) und wechselt erst dann. Bei Abbruch bleibt alles unverändert.
    /// </summary>
    public async Task ChangeAccountAsync(IWin32Window? owner)
    {
        if (_exiting || _switchingAccount) return;
        if (Status.IsFetching)
        {
            MessageBox.Show(owner, "Während eines Abrufs kann das Konto nicht gewechselt werden.\nBitte warten, bis der Abruf fertig ist.",
                AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _switchingAccount = true;
        OnStatusChanged();
        bool switched = false;
        try
        {
            string oldOwner = Settings.Owner;
            string newOwner;
            using (var dlg = new AccountForm(oldOwner))
            {
                if (dlg.ShowDialog(owner) != DialogResult.OK) return;
                newOwner = dlg.AccountName;
            }

            var answer = MessageBox.Show(owner,
                $"Alle gespeicherten Traffic-Daten von „{oldOwner}“ ({Store.Repos.Count} Repos) werden endgültig gelöscht.\n\n" +
                $"Danach werden die Repos von „{newOwner}“ erfasst.\n\nFortfahren?",
                "Konto ändern", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            // Token für das neue Konto: gespeicherten prüfen, sonst Dialog
            var stored = await StoredToken.TryAsync(newOwner);
            GitHubClient? client = stored.Client;
            string? login = stored.Login;
            if (_exiting)
            {
                client?.Dispose();
                return;
            }
            if (client is null)
            {
                using var tokenDlg = new TokenForm(newOwner, stored.Token, stored.Error);
                if (tokenDlg.ShowDialog(owner) != DialogResult.OK || tokenDlg.Client is null) return;
                client = tokenDlg.Client;
                login = tokenDlg.UserLogin;
            }
            if (_exiting)
            {
                client.Dispose();
                return;
            }

            ApplyAccount(newOwner, client, login);
            switched = true;
        }
        finally
        {
            _switchingAccount = false;
            OnStatusChanged();
        }

        // Daten des neuen Kontos gleich holen
        if (switched) await RunFetchAsync(scheduled: false, kind: "nach Kontowechsel");
    }

    private void ApplyAccount(string newOwner, GitHubClient client, string? login)
    {
        var oldClient = _gh;
        _gh = client;
        oldClient.Dispose();

        Store.Repos.Clear();
        Store.LastCompleteRepoListUtc = null;
        Storage.SaveStore(Store);

        Settings.Owner = newOwner;
        Settings.LastScheduledFetchDate = null;
        Settings.LastSuccessfulFetchUtc = null;
        Storage.SaveSettings(Settings);

        Status.Progress = null;
        Status.LastStartLocal = null;
        Status.LastEndLocal = null;
        Status.LastSuccess = null;
        Status.LastKind = null;
        Status.LastError = null;
        Status.RepoErrors = new List<string>();
        Status.NewRepos = new List<string>();
        Status.NextRetryLocal = null;
        Status.UserLogin = login;
        Status.TokenState = login is null ? "nicht geprüft (nicht erreichbar)" : "gültig";

        DataChanged?.Invoke();
    }

    // -----------------------------------------------------------------------
    // Abruf über die Weboberfläche
    // -----------------------------------------------------------------------

    /// <summary>Zeitpunkt (lokal), bis zu dem der Abruf-Button der Weboberfläche gesperrt ist, sonst null.</summary>
    private DateTime? WebFetchBlockedUntil()
    {
        if (Status.LastEndLocal is not DateTime end) return null;
        var until = end.AddMinutes(AppConfig.WebFetchCooldownMinutes);
        return until > DateTime.Now ? until : null;
    }

    /// <summary>Wird vom Webserver-Thread aufgerufen; die Prüfung und der Start laufen auf dem UI-Thread.</summary>
    private Task<WebServer.FetchResponse> RequestWebFetchAsync()
    {
        var tcs = new TaskCompletionSource<WebServer.FetchResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(_ =>
        {
            try { tcs.TrySetResult(StartWebFetch()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }, null);
        return tcs.Task;
    }

    private WebServer.FetchResponse StartWebFetch()
    {
        if (_exiting) return new(503, "Das Programm wird beendet.");
        if (_switchingAccount) return new(409, "Das Konto wird gerade gewechselt.");
        if (Status.IsFetching) return new(409, "Es läuft bereits ein Abruf.");
        if (WebFetchBlockedUntil() is DateTime until)
        {
            int seconds = Math.Max(1, (int)Math.Ceiling((until - DateTime.Now).TotalSeconds));
            return new(429, $"Abruf ist bis {until:HH:mm:ss} gesperrt ({AppConfig.WebFetchCooldownMinutes} Minuten nach dem letzten Abruf).", seconds);
        }
        _ = RunFetchAsync(scheduled: false, kind: "manuell (Web)");
        return new(202, "Abruf gestartet.");
    }

    // -----------------------------------------------------------------------
    // Webserver
    // -----------------------------------------------------------------------

    /// <summary>Startet den Webserver (neu). Gibt false zurück und setzt _webError, wenn das nicht klappt.</summary>
    private bool TryStartWeb(int port, out string? error)
    {
        _web.Stop();
        try
        {
            UpdateWebStore();
            UpdateWebStatus();
            _web.Start(port);
            _webError = null;
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            _webError = WebServer.DescribeStartError(ex, port);
            error = _webError;
            return false;
        }
    }

    private void UpdateWebStore() => _web.SetStoreJson(JsonSerializer.SerializeToUtf8Bytes(Store));

    private void UpdateWebStatus()
    {
        var status = new
        {
            Owner = Settings.Owner,
            Status.IsFetching,
            SwitchingAccount = _switchingAccount,
            FetchBlockedUntilUtc = WebFetchBlockedUntil()?.ToUniversalTime(),
            Status.Progress,
            LastSuccess = LastSuccessText(),
            NextFetch = NextFetchText(),
            RateLimit = RateLimitText(),
            ErrorCount = Status.RepoErrors.Count + (Status.LastError is null ? 0 : 1),
            Settings.FetchHour
        };
        _web.SetStatusJson(JsonSerializer.SerializeToUtf8Bytes(status));
    }

    private string WebServerText()
    {
        if (_web.IsRunning)
        {
            var ips = WebServer.GetLocalIPv4Addresses();
            string addr = $"http://{Environment.MachineName}:{_web.Port}/";
            return ips.Count == 0 ? $"läuft – {addr}" : $"läuft – {addr} ({string.Join(", ", ips)})";
        }
        if (Settings.WebServerEnabled && _webError is not null) return "Fehler – " + _webError;
        return "aus";
    }

    private void ToggleWebServer()
    {
        if (_exiting) return;
        if (Settings.WebServerEnabled)
        {
            _web.Stop();
            _webError = null;
            Settings.WebServerEnabled = false;
            Storage.SaveSettings(Settings);
        }
        else if (TryStartWeb(Settings.WebServerPort, out string? error))
        {
            Settings.WebServerEnabled = true;
            Storage.SaveSettings(Settings);
        }
        else
        {
            MessageBox.Show($"Der Webserver konnte nicht gestartet werden:\n\n{error}", AppConfig.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        OnStatusChanged();
    }

    private void ChangeWebPort()
    {
        if (_exiting) return;
        int oldPort = Settings.WebServerPort;
        int newPort;
        using (var dlg = new WebPortForm(oldPort))
        {
            if (dlg.ShowDialog() != DialogResult.OK) return;
            newPort = dlg.Port;
        }
        if (_exiting) return;

        if (Settings.WebServerEnabled && !(newPort == oldPort && _web.IsRunning))
        {
            if (!TryStartWeb(newPort, out string? error))
            {
                string restart = newPort == oldPort || TryStartWeb(oldPort, out _)
                    ? ""
                    : $"\n\nAuch auf dem bisherigen Port {oldPort} konnte er nicht gestartet werden: {_webError}";
                MessageBox.Show($"Der Webserver konnte auf Port {newPort} nicht gestartet werden:\n\n{error}\n\n" +
                                $"Der bisherige Port {oldPort} bleibt eingestellt.{restart}",
                    AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                OnStatusChanged();
                return;
            }
        }

        Settings.WebServerPort = newPort;
        Storage.SaveSettings(Settings);
        OnStatusChanged();
    }

    private void UpdateTrayText()
    {
        string line2 = Status.IsFetching
            ? "Abruf läuft …"
            : Status.LastSuccess == false
                ? "Letzter Abruf fehlgeschlagen"
                : "Letzter Abruf: " + LastSuccessText();
        string text = $"GitHub Traffic ({Settings.Owner})\n{line2}";
        _tray.Text = text.Length > 127 ? text[..127] : text;
    }

    private (int Clones14, int Views14, long ClonesAll, long ViewsAll) ComputeSums()
    {
        string cutoff = AppConfig.DateKey(DateTime.UtcNow.Date.AddDays(-13));
        int c14 = 0, v14 = 0;
        long cAll = 0, vAll = 0;
        foreach (var rec in Store.Repos.Values)
        {
            foreach (var kv in rec.Clones)
            {
                cAll += kv.Value.Count;
                if (string.CompareOrdinal(kv.Key, cutoff) >= 0) c14 += kv.Value.Count;
            }
            foreach (var kv in rec.Views)
            {
                vAll += kv.Value.Count;
                if (string.CompareOrdinal(kv.Key, cutoff) >= 0) v14 += kv.Value.Count;
            }
        }
        return (c14, v14, cAll, vAll);
    }

    private static string Trunc(string s, int max = 150) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private ToolStripLabel MenuLabel(string text, bool bold = false)
    {
        var l = new ToolStripLabel(Trunc(text)) { Margin = new Padding(4, 2, 4, 2) };
        if (bold) l.Font = _boldFont;
        return l;
    }

    private void BuildMenu()
    {
        var old = _menu.Items.Cast<ToolStripItem>().ToList();
        _menu.Items.Clear();
        foreach (var item in old) item.Dispose();

        var sums = ComputeSums();

        _menu.Items.Add(MenuLabel($"GitHub Traffic – {Settings.Owner}", bold: true));
        _menu.Items.Add(new ToolStripSeparator());

        _menu.Items.Add(MenuLabel(Status.IsFetching
            ? $"Status: Abruf läuft – {Status.Progress}"
            : "Status: bereit"));

        if (Status.LastEndLocal is DateTime end)
        {
            string result = Status.LastSuccess == true
                ? (Status.RepoErrors.Count == 0 ? "erfolgreich" : $"erfolgreich mit {Status.RepoErrors.Count} Fehler(n)")
                : "fehlgeschlagen";
            _menu.Items.Add(MenuLabel($"Letzter Abruf (diese Sitzung): {end:dd.MM.yyyy HH:mm:ss} – {result} ({Status.LastKind})"));
        }
        else
        {
            _menu.Items.Add(MenuLabel("Letzter Abruf (diese Sitzung): noch keiner"));
        }

        _menu.Items.Add(MenuLabel($"Letzter erfolgreicher Abruf: {LastSuccessText()}"));
        _menu.Items.Add(MenuLabel($"Nächster Abruf: {NextFetchText()}  (täglich um {Settings.FetchHour:00}:00)"));
        _menu.Items.Add(MenuLabel($"Erfasste Repos: {Store.Repos.Count}"));

        if (Status.NewRepos.Count > 0)
            _menu.Items.Add(MenuLabel($"Neu beim letzten Abruf: {string.Join(", ", Status.NewRepos)}"));

        string user = Status.UserLogin is null ? "" : $" (Benutzer: {Status.UserLogin})";
        _menu.Items.Add(MenuLabel($"Token: {Status.TokenState}{user}"));
        _menu.Items.Add(MenuLabel($"Rate-Limit: {RateLimitText()}"));
        _menu.Items.Add(MenuLabel($"Clones: {sums.Clones14:N0} (letzte 14 Tage) · {sums.ClonesAll:N0} (gesamt gespeichert)"));
        _menu.Items.Add(MenuLabel($"Views: {sums.Views14:N0} (letzte 14 Tage) · {sums.ViewsAll:N0} (gesamt gespeichert)"));
        _menu.Items.Add(MenuLabel($"Datenordner: {AppConfig.DataDirectory}"));
        _menu.Items.Add(MenuLabel($"Webserver: {WebServerText()}"));

        var errors = new List<string>();
        if (Status.LastError is not null) errors.Add("Abruf: " + Status.LastError);
        errors.AddRange(Status.RepoErrors);

        if (errors.Count == 0)
        {
            _menu.Items.Add(MenuLabel("Fehler: keine"));
        }
        else
        {
            var errMenu = new ToolStripMenuItem($"Fehler beim letzten Abruf ({errors.Count})") { ForeColor = Theme.Danger };
            foreach (var err in errors) errMenu.DropDownItems.Add(MenuLabel(err));
            errMenu.DropDownItems.Add(new ToolStripSeparator());
            errMenu.DropDownItems.Add("Fehler in Zwischenablage kopieren", null, (_, _) =>
            {
                try { Clipboard.SetText(string.Join(Environment.NewLine, errors)); } catch { /* Zwischenablage belegt */ }
            });
            _menu.Items.Add(errMenu);
        }

        _menu.Items.Add(new ToolStripSeparator());

        var open = new ToolStripMenuItem("Übersicht öffnen", null, (_, _) => ShowMain()) { Font = _boldFont };
        _menu.Items.Add(open);

        var fetch = new ToolStripMenuItem("Jetzt abrufen", null, async (_, _) => await RunFetchAsync(scheduled: false))
        {
            Enabled = !Status.IsFetching
        };
        _menu.Items.Add(fetch);

        var web = new ToolStripMenuItem("Webserver");
        web.DropDownItems.Add(new ToolStripMenuItem("Aktiv", null, (_, _) => ToggleWebServer())
        {
            Checked = Settings.WebServerEnabled
        });
        web.DropDownItems.Add(new ToolStripMenuItem($"Port … ({Settings.WebServerPort})", null, (_, _) => ChangeWebPort()));
        _menu.Items.Add(web);

        _menu.Items.Add(new ToolStripMenuItem($"Konto ändern … ({Settings.Owner})", null, async (_, _) => await ChangeAccountAsync(null))
        {
            Enabled = !Status.IsFetching && !_switchingAccount
        });

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Gespeicherten Token löschen", null, (_, _) => DeleteSavedToken())
        {
            Enabled = TokenStore.Exists(Settings.Owner)
        });
        _menu.Items.Add(new ToolStripMenuItem("Beenden", null, (_, _) => ExitApp()));
    }

    private void DeleteSavedToken()
    {
        if (_exiting) return;
        var answer = MessageBox.Show(
            $"Den gespeicherten Token für „{Settings.Owner}“ wirklich löschen?\n\n" +
            "Das Programm läuft mit dem Token im Arbeitsspeicher weiter. Beim nächsten Start wird der Token erneut abgefragt.",
            AppConfig.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        try
        {
            TokenStore.Delete(Settings.Owner);
            MessageBox.Show("Der gespeicherte Token wurde gelöscht.", AppConfig.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Der gespeicherte Token konnte nicht gelöscht werden:\n\n{ex.Message}\n\nDatei: {TokenStore.FileFor(Settings.Owner)}",
                AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowMain()
    {
        if (_exiting) return;
        _main.RefreshAll();
        if (!_main.Visible) _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        _main.Activate();
    }

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _cts.Cancel();
        _timer.Stop();
        _web.Stop();
        _tray.Visible = false;
        _main.AllowClose = true;
        if (_main.IsHandleCreated) _main.Close();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _web.Dispose();
            _tray.Dispose();
            _menu.Dispose();
            _main.Dispose();
            _boldFont.Dispose();
            _gh.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
