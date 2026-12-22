using System.Security.Cryptography;
using System.Text;
using TrustTunnel.Core.Platform;

namespace TrustTunnel.Platform.Android;

/// <summary>Android Keystore persistence seam (implemented with Android.Security.Keystore on device).</summary>
public interface IAndroidKeystoreBridge
{
    byte[] GetOrCreateMasterKey(string alias);
}

/// <summary>
/// Encrypts secrets at rest using AES-256-GCM backed by an Android Keystore master key
/// (with read compatibility for legacy <c>plain1:</c> entries).
/// </summary>
public sealed class AndroidSecretProtector : ISecretProtector
{
    public const string Prefix = "and1:";
    public const string DefaultKeyAlias = "org.trusttunnel.ui.master_key";

    private readonly IAndroidKeystoreBridge _keystore;
    private readonly Base64SecretProtector _legacy = new();

    public AndroidSecretProtector(IAndroidKeystoreBridge? keystore = null)
    {
        _keystore = keystore ?? new InMemoryKeystoreBridge();
    }

    public string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        try
        {
            var key = _keystore.GetOrCreateMasterKey(DefaultKeyAlias);
            var plaintext = Encoding.UTF8.GetBytes(value);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var ciphertext = new byte[plaintext.Length];
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);

            var payload = new byte[12 + 16 + ciphertext.Length];
            nonce.CopyTo(payload, 0);
            tag.CopyTo(payload, 12);
            ciphertext.CopyTo(payload, 28);
            return Prefix + Convert.ToBase64String(payload);
        }
        catch
        {
            return _legacy.Protect(value);
        }
    }

    public string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            try
            {
                var payload = Convert.FromBase64String(value[Prefix.Length..]);
                if (payload.Length < 28) return "";
                var key = _keystore.GetOrCreateMasterKey(DefaultKeyAlias);
                var plaintext = new byte[payload.Length - 28];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(payload.AsSpan(0, 12), payload.AsSpan(28), payload.AsSpan(12, 16), plaintext);
                return Encoding.UTF8.GetString(plaintext);
            }
            catch
            {
                return "";
            }
        }
        if (value.StartsWith(Base64SecretProtector.Prefix, StringComparison.Ordinal))
            return _legacy.Unprotect(value);
        return "";
    }

    private sealed class InMemoryKeystoreBridge : IAndroidKeystoreBridge
    {
        private readonly Dictionary<string, byte[]> _keys = new();
        public byte[] GetOrCreateMasterKey(string alias)
        {
            if (!_keys.TryGetValue(alias, out var key))
            {
                key = RandomNumberGenerator.GetBytes(32);
                _keys[alias] = key;
            }
            return key;
        }
    }
}
