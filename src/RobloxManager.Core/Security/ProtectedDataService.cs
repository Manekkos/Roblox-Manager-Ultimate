using System.Security.Cryptography;
using System.Text;

namespace RobloxManager.Core.Security;

/// <summary>
/// DPAPI (CurrentUser) protection for sensitive data stored on disk: private notes and saved Roblox sessions.
/// Only the same Windows user on the same machine can decrypt it. Roblox passwords are never seen or stored.
/// </summary>
public sealed class ProtectedDataService
{
    private static readonly byte[] NotesEntropy = "RobloxManagerUltimate.v1.ProtectedField"u8.ToArray();
    private static readonly byte[] SessionEntropy = "RobloxManagerUltimate.v1.RobloxSession"u8.ToArray();

    public byte[]? Protect(string? plainText) => ProtectWith(plainText, NotesEntropy);

    public string? Unprotect(byte[]? cipher) => UnprotectWith(cipher, NotesEntropy);

    public byte[]? ProtectSession(string? session) => ProtectWith(session, SessionEntropy);

    public string? UnprotectSession(byte[]? cipher) => UnprotectWith(cipher, SessionEntropy);

    private static byte[]? ProtectWith(string? plainText, byte[] entropy) =>
        string.IsNullOrEmpty(plainText)
            ? null
            : ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), entropy, DataProtectionScope.CurrentUser);

    private static string? UnprotectWith(byte[]? cipher, byte[] entropy)
    {
        if (cipher is null || cipher.Length == 0)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(cipher, entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            return null; // different user/machine or corrupted data: never crash, never expose garbage
        }
    }
}
