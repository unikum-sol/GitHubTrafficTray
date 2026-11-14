using System.ComponentModel;
using System.Net;

namespace GitHubTrafficTray;

/// <summary>
/// Abfrage des Fine-grained Tokens beim Start. Mit „Token merken“ wird er per DPAPI verschlüsselt
/// gespeichert (siehe <see cref="TokenStore"/>), sonst nur im Arbeitsspeicher gehalten.
/// </summary>
internal sealed class TokenForm : Form
{
    private readonly TextBox _txtToken;
    private readonly CheckBox _chkShow;
    private readonly CheckBox _chkRemember;
    private readonly Button _btnOk;
    private readonly Button _btnCancel;
    private readonly Label _lblError;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public GitHubClient? Client { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? UserLogin { get; private set; }

    public TokenForm(string? initialToken = null, string? initialError = null)
    {
        Text = $"{AppConfig.AppName} – Token eingeben";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 276);

        var info = new Label
        {
            Text = $"Fine-grained Personal Access Token für „{AppConfig.Owner}“ eingeben.\n" +
                   "Benötigte Repository-Berechtigung: Administration → Read-only.\n" +
                   "Mit „Token merken“ wird er verschlüsselt (Windows DPAPI) nur für Ihr Windows-Konto\n" +
                   "gespeichert. Ohne Häkchen wird er nur im Arbeitsspeicher gehalten.",
            Location = new Point(16, 14),
            Size = new Size(528, 76)
        };

        _txtToken = new TextBox
        {
            Location = new Point(16, 98),
            Width = 528,
            UseSystemPasswordChar = true,
            Text = initialToken ?? ""
        };

        _chkShow = new CheckBox
        {
            Text = "Token anzeigen",
            Location = new Point(16, 130),
            AutoSize = true
        };
        _chkShow.CheckedChanged += (_, _) => _txtToken.UseSystemPasswordChar = !_chkShow.Checked;

        _chkRemember = new CheckBox
        {
            Text = "Token merken (beim nächsten Start nicht erneut fragen)",
            Location = new Point(16, 154),
            AutoSize = true,
            Checked = true
        };

        _lblError = new Label
        {
            Location = new Point(16, 182),
            Size = new Size(528, 48),
            ForeColor = Color.Firebrick
        };

        _btnOk = new Button { Text = "Starten", Location = new Point(352, 234), Size = new Size(92, 30) };
        _btnCancel = new Button { Text = "Abbrechen", Location = new Point(452, 234), Size = new Size(92, 30), DialogResult = DialogResult.Cancel };
        _btnOk.Click += async (_, _) => await ValidateAsync();

        Controls.AddRange(new Control[] { info, _txtToken, _chkShow, _chkRemember, _lblError, _btnOk, _btnCancel });
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        if (initialError is not null) ShowError(initialError);
    }

    private async Task ValidateAsync()
    {
        string token = _txtToken.Text.Trim();
        if (token.Length == 0)
        {
            _lblError.Text = "Bitte einen Token eingeben.";
            return;
        }

        SetBusy(true);
        _lblError.ForeColor = SystemColors.ControlText;
        _lblError.Text = "Prüfe Token …";

        var client = new GitHubClient(token);
        try
        {
            var user = await client.GetAuthenticatedUserAsync(CancellationToken.None);
            Client = client;
            UserLogin = user.Login;
            ApplyRemember(token);
            DialogResult = DialogResult.OK;
            return;
        }
        catch (GitHubApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            client.Dispose();
            ShowError("Token ungültig oder abgelaufen (401).");
        }
        catch (Exception ex)
        {
            var answer = MessageBox.Show(this,
                $"Der Token konnte nicht geprüft werden:\n\n{TrafficService.Describe(ex)}\n\nTrotzdem mit diesem Token starten?",
                AppConfig.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes)
            {
                Client = client;
                UserLogin = null;
                ApplyRemember(token);
                DialogResult = DialogResult.OK;
                return;
            }
            client.Dispose();
            ShowError("Prüfung fehlgeschlagen: " + TrafficService.Describe(ex));
        }
        SetBusy(false);
    }

    /// <summary>Speichert den Token oder entfernt einen gespeicherten, je nach Häkchen „Token merken“.</summary>
    private void ApplyRemember(string token)
    {
        try
        {
            if (_chkRemember.Checked) TokenStore.Save(token);
            else TokenStore.Delete();
        }
        catch (Exception ex)
        {
            string action = _chkRemember.Checked ? "gespeichert" : "gelöscht";
            MessageBox.Show(this,
                $"Der Token konnte nicht {action} werden:\n\n{ex.Message}\n\nDas Programm startet trotzdem.",
                AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowError(string text)
    {
        _lblError.ForeColor = Color.Firebrick;
        _lblError.Text = text;
    }

    private void SetBusy(bool busy)
    {
        _btnOk.Enabled = !busy;
        _txtToken.Enabled = !busy;
        _chkRemember.Enabled = !busy;
        UseWaitCursor = busy;
    }
}
