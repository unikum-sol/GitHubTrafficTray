using System.Security.Cryptography;
using System.Text;

namespace GitHubTrafficTray;

/// <summary>
/// Speichert Tokens verschlüsselt mit Windows DPAPI (Bereich CurrentUser), je GitHub-Konto eine Datei.
/// Nur dasselbe Windows-Benutzerkonto auf demselben PC kann die Dateien entschlüsseln.
/// </summary>
internal static class TokenStore
{
    // Programmspezifische Zusatz-Entropie. Sie ist kein Geheimnis, sondern trennt diese
    // DPAPI-Blobs nur von DPAPI-Daten anderer Programme desselben Benutzers.
    // Der Wert bleibt unverändert, damit bereits gespeicherte Tokens lesbar bleiben.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GitHubTrafficTray-unikum-sol-token-v1");

    /// <summary>Datei vor der Umstellung auf „ein Token je Konto“ (gehörte zu <see cref="AppConfig.DefaultOwner"/>).</summary>
    private static string LegacyFile => Path.Combine(AppConfig.DataDirectory, "token.bin");

    /// <summary>Kontonamen sind durch <see cref="AppConfig.IsValidOwner"/> dateinamen-sicher.</summary>
    public static string FileFor(string owner) =>
        Path.Combine(AppConfig.DataDirectory, $"token-{owner.ToLowerInvariant()}.bin");

    public static bool Exists(string owner)
    {
        MigrateLegacy(owner);
        return File.Exists(FileFor(owner));
    }

    /// <summary>Liest den gespeicherten Token des Kontos. Gibt null zurück, wenn keiner vorhanden oder lesbar ist.</summary>
    public static string? Load(string owner, out string? error)
    {
        error = null;
        MigrateLegacy(owner);
        string path = FileFor(owner);
        if (!File.Exists(path)) return null;
        try
        {
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            string token = Encoding.UTF8.GetString(plain).Trim();
            if (token.Length == 0)
            {
                error = "Der gespeicherte Token ist leer.";
                return null;
            }
            return token;
        }
        catch (Exception ex)
        {
            error = $"Der gespeicherte Token konnte nicht gelesen werden ({ex.Message}).";
            return null;
        }
    }

    public static void Save(string owner, string token)
    {
        string path = FileFor(owner);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, blob);
        File.Move(tmp, path, overwrite: true);
    }

    public static void Delete(string owner)
    {
        MigrateLegacy(owner);
        string path = FileFor(owner);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Übernimmt die alte token.bin (V1.2/V1.3) als Token von <see cref="AppConfig.DefaultOwner"/>.</summary>
    private static void MigrateLegacy(string owner)
    {
        if (!string.Equals(owner, AppConfig.DefaultOwner, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            string target = FileFor(owner);
            if (File.Exists(LegacyFile) && !File.Exists(target)) File.Move(LegacyFile, target);
        }
        catch
        {
            // Beim nächsten Zugriff erneut versuchen; bis dahin gilt der Token als nicht gespeichert
        }
    }
}
