using System.ComponentModel;

namespace GitHubTrafficTray;

/// <summary>Dialog zum Ändern des GitHub-Kontos (Benutzer oder Organisation).</summary>
internal sealed class AccountForm : Form
{
    private readonly TextBox _txtOwner;
    private readonly Label _lblError;
    private readonly string _currentOwner;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string AccountName => _txtOwner.Text.Trim();

    public AccountForm(string currentOwner)
    {
        _currentOwner = currentOwner;
        Text = $"{AppConfig.AppName} – Konto ändern";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(480, 220);

        var lbl = new Label
        {
            Text = "GitHub-Konto (Benutzer oder Organisation), dessen Repos erfasst werden:",
            Location = new Point(16, 16),
            AutoSize = true
        };

        _txtOwner = new TextBox { Location = new Point(16, 40), Width = 448, Text = currentOwner };

        var hint = new Label
        {
            Text = $"Achtung: Beim Wechsel werden alle gespeicherten Traffic-Daten von „{currentOwner}“ gelöscht.\n" +
                   "Für das neue Konto wird ein passender Token benötigt (Resource owner = neues Konto).\n" +
                   "Ist für das Konto schon ein Token gespeichert, wird er verwendet.",
            Location = new Point(16, 72),
            Size = new Size(448, 64),
            ForeColor = SystemColors.GrayText
        };

        _lblError = new Label
        {
            Location = new Point(16, 140),
            Size = new Size(448, 32),
            ForeColor = Color.Firebrick
        };

        var ok = new Button { Text = "Weiter", Location = new Point(272, 176), Size = new Size(92, 30) };
        var cancel = new Button { Text = "Abbrechen", Location = new Point(372, 176), Size = new Size(92, 30), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => CheckAndClose();

        Controls.AddRange(new Control[] { lbl, _txtOwner, hint, _lblError, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private void CheckAndClose()
    {
        string owner = AccountName;
        if (!AppConfig.IsValidOwner(owner))
        {
            _lblError.Text = "Ungültiger Name. Erlaubt sind Buchstaben, Ziffern und einzelne Bindestriche (max. 39 Zeichen).";
            return;
        }
        if (string.Equals(owner, _currentOwner, StringComparison.OrdinalIgnoreCase))
        {
            _lblError.Text = "Das ist bereits das aktuelle Konto.";
            return;
        }
        DialogResult = DialogResult.OK;
    }
}
