using System.Security.Cryptography;
using System.Text;

namespace GitHubTrafficTray;

/// <summary>
/// Speichert den Token verschlüsselt mit Windows DPAPI (Bereich CurrentUser).
/// Nur dasselbe Windows-Benutzerkonto auf demselben PC kann die Datei entschlüsseln.
/// </summary>
internal static class TokenStore
{
    // Programmspezifische Zusatz-Entropie. Sie ist kein Geheimnis, sondern trennt diesen
    // DPAPI-Blob nur von DPAPI-Daten anderer Programme desselben Benutzers.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GitHubTrafficTray-unikum-sol-token-v1");

    public static bool Exists => File.Exists(AppConfig.TokenFile);

    /// <summary>Liest den gespeicherten Token. Gibt null zurück, wenn keiner vorhanden oder lesbar ist.</summary>
    public static string? Load(out string? error)
    {
        error = null;
        string path = AppConfig.TokenFile;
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

    public static void Save(string token)
    {
        string path = AppConfig.TokenFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, blob);
        File.Move(tmp, path, overwrite: true);
    }

    public static void Delete()
    {
        string path = AppConfig.TokenFile;
        if (File.Exists(path)) File.Delete(path);
    }
}
