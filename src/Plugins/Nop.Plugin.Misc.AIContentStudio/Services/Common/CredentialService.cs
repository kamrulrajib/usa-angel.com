using Nop.Services.Security;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Common;

/// <summary>
/// Encrypts and decrypts API keys with nopCommerce's encryption key (SecuritySettings.EncryptionKey).
/// Decrypted values only live in memory for the duration of a request to the provider; they are never
/// sent to a browser, logged, or written back to the database in plain text.
/// </summary>
public class CredentialService
{
    private readonly IEncryptionService _encryptionService;

    public CredentialService(IEncryptionService encryptionService)
    {
        _encryptionService = encryptionService;
    }

    public string Protect(string plainText) =>
        string.IsNullOrWhiteSpace(plainText) ? null : _encryptionService.EncryptText(plainText.Trim());

    public string Unprotect(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText))
            return null;

        try
        {
            return _encryptionService.DecryptText(cipherText);
        }
        catch
        {
            //the encryption key was changed after the secret was saved
            return null;
        }
    }

    /// <summary>For display: shows that a key is set without revealing it</summary>
    public static string Mask(string cipherText) => string.IsNullOrEmpty(cipherText) ? string.Empty : "•••••••• (saved)";
}
