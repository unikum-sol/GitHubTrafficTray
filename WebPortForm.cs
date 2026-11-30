using System.ComponentModel;

namespace GitHubTrafficTray;

/// <summary>Dialog zum Ändern des Webserver-Ports.</summary>
internal sealed class WebPortForm : Form
{
    private readonly NumericUpDown _numPort;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Port => (int)_numPort.Value;

    public WebPortForm(int currentPort)
    {
        Text = $"{AppConfig.AppName} – Webserver-Port";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 170);

        var lbl = new Label
        {
            Text = $"Port für den Webserver (Standard: {AppConfig.DefaultWebServerPort}):",
            Location = new Point(16, 16),
            AutoSize = true
        };

        _numPort = new NumericUpDown
        {
            Location = new Point(16, 40),
            Width = 120,
            Minimum = 1,
            Maximum = 65535,
            Value = Math.Clamp(currentPort, 1, 65535),
            ThousandsSeparator = false
        };

        var hint = new Label
        {
            Text = "Erreichbar im lokalen Netzwerk unter http://<PC-Name oder IP>:<Port>/\n" +
                   "Beim ersten Start fragt Windows ggf., ob das Programm im Netzwerk erreichbar sein darf.",
            Location = new Point(16, 74),
            Size = new Size(388, 44),
            ForeColor = SystemColors.GrayText
        };

        var ok = new Button { Text = "OK", Location = new Point(212, 126), Size = new Size(92, 30), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Abbrechen", Location = new Point(312, 126), Size = new Size(92, 30), DialogResult = DialogResult.Cancel };

        Controls.AddRange(new Control[] { lbl, _numPort, hint, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
