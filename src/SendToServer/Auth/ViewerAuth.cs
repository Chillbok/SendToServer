using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using SendToServer.Options;

namespace SendToServer.Auth;

/// <summary>
/// Optional single-password protection. When no password is configured the
/// viewer is open, which is intended only for a trusted LAN.
/// </summary>
public sealed class ViewerAuth
{
    public const string CookieName = "sts_viewer";

    private readonly byte[]? _passwordHash;
    private readonly string? _token;

    public ViewerAuth(IOptions<ViewerOptions> options)
    {
        var configured = options.Value;

        if (!string.IsNullOrWhiteSpace(configured.PasswordHash))
        {
            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(configured.PasswordHash);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("Viewer:PasswordHash 값이 올바른 Base64가 아닙니다.", ex);
            }

            if (decoded.Length != 32)
            {
                throw new InvalidOperationException("Viewer:PasswordHash 는 SHA-256(32바이트)의 Base64여야 합니다.");
            }

            _passwordHash = decoded;
        }
        else if (!string.IsNullOrEmpty(configured.Password))
        {
            _passwordHash = Hash(configured.Password);
        }

        if (_passwordHash is not null)
        {
            _token = WebEncoders.Base64UrlEncode(Hash(Encoding.UTF8.GetBytes(
                Convert.ToBase64String(_passwordHash) + ":sts-viewer-v1")));
        }
    }

    public bool Enabled => _passwordHash is not null;

    public bool CheckPassword(string? password)
    {
        if (_passwordHash is null) return true;
        if (string.IsNullOrEmpty(password)) return false;
        var candidate = Hash(password);
        return CryptographicOperations.FixedTimeEquals(candidate, _passwordHash);
    }

    public bool ValidateToken(string? token)
    {
        if (_token is null) return false;
        if (string.IsNullOrEmpty(token)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(token),
            Encoding.UTF8.GetBytes(_token));
    }

    public string? IssueToken() => _token;

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
    private static byte[] Hash(byte[] value) => SHA256.HashData(value);
}
