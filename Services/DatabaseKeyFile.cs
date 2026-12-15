using System.Security.Cryptography;
using System.Text;
using FindHistory.Localization;

namespace FindHistory.Services;

/// <summary>
/// Per-database SQLCipher key stored next to the database. The key is protected with Windows DPAPI
/// for the current user; copying the database file also requires copying this sidecar key file.
/// </summary>
public static class DatabaseKeyFile
{
    private const string FileHeader = "FindHistory.Key.v1";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FindHistory.DatabaseKey.v1");
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string GetKeyPath(string databasePath) =>
        Path.GetFullPath(databasePath) + ".key";

    public static string CreatePassword() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public static bool Exists(string databasePath) => File.Exists(GetKeyPath(databasePath));

    public static void Save(string databasePath, string password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("DB 암호화 키가 비어 있습니다."), nameof(password));
        }

        var protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser);
        var keyPath = GetKeyPath(databasePath);
        var directory = Path.GetDirectoryName(keyPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = keyPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath,
                FileHeader + "\n" + Convert.ToBase64String(protectedBytes), Utf8NoBom);
            File.Move(temporaryPath, keyPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public static string Load(string databasePath)
    {
        var keyPath = GetKeyPath(databasePath);
        string content;
        try
        {
            content = File.ReadAllText(keyPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Format(
                "암호화 키 파일을 찾을 수 없습니다: {0}",
                "Encryption key file not found: {0}", Path.GetFileName(keyPath)), ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Format(
                "암호화 키 파일을 읽을 수 없습니다: {0}",
                "Could not read the encryption key file: {0}", Path.GetFileName(keyPath)), ex);
        }

        var separatorIndex = content.IndexOf('\n');
        if (separatorIndex < 0 ||
            !string.Equals(content[..separatorIndex].Trim(), FileHeader, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("암호화 키 파일 형식이 올바르지 않습니다."));
        }

        try
        {
            var protectedBytes = Convert.FromBase64String(content[(separatorIndex + 1)..].Trim());
            var passwordBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            var password = Encoding.UTF8.GetString(passwordBytes);
            if (string.IsNullOrWhiteSpace(password))
            {
                throw new InvalidDataException(
                    LocalizationManager.Instance.Translate("암호화 키가 비어 있습니다."));
            }
            return password;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate(
                    "암호화 키를 해독하지 못했습니다. 같은 Windows 사용자 계정에서 실행해야 합니다."), ex);
        }
    }

    public static void Delete(string databasePath)
    {
        var keyPath = GetKeyPath(databasePath);
        try
        {
            if (File.Exists(keyPath))
            {
                File.Delete(keyPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The database is already plaintext; a stale protected key file is harmless.
        }
    }
}
