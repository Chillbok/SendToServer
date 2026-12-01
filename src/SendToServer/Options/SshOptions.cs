namespace SendToServer.Options;

/// <summary>
/// SSH/SFTP connection settings. Values come from configuration or environment
/// variables (for example SSH__HOST, SSH__USERNAME, SSH__PRIVATEKEYPATH).
/// </summary>
public sealed class SshOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string Username { get; set; } = string.Empty;
    public string? Password { get; set; }
    public string? PrivateKeyPath { get; set; }
    public string? PrivateKeyPassphrase { get; set; }

    /// <summary>Remote directory the browser is allowed to browse. Must be absolute.</summary>
    public string RootPath { get; set; } = "/";

    public int ConnectTimeoutSeconds { get; set; } = 10;
    public int OperationTimeoutSeconds { get; set; } = 15;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Host) &&
        !string.IsNullOrWhiteSpace(Username) &&
        (!string.IsNullOrWhiteSpace(Password) || !string.IsNullOrWhiteSpace(PrivateKeyPath));
}
