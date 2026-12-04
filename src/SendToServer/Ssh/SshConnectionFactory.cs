using Renci.SshNet;
using SendToServer.Options;

namespace SendToServer.Ssh;

/// <summary>Builds SSH.NET connection settings shared by the listing and upload clients.</summary>
public static class SshConnectionFactory
{
    public static Renci.SshNet.ConnectionInfo Create(SshOptions options)
    {
        var methods = new List<AuthenticationMethod>();

        if (!string.IsNullOrWhiteSpace(options.PrivateKeyPath))
        {
            try
            {
                var key = string.IsNullOrEmpty(options.PrivateKeyPassphrase)
                    ? new PrivateKeyFile(options.PrivateKeyPath)
                    : new PrivateKeyFile(options.PrivateKeyPath, options.PrivateKeyPassphrase);
                methods.Add(new PrivateKeyAuthenticationMethod(options.Username, key));
            }
            catch (Exception ex)
            {
                throw new RemoteFileException("SSH 개인 키를 읽지 못했습니다. SSH__PRIVATEKEYPATH 경로를 확인하세요.", ex);
            }
        }

        if (!string.IsNullOrEmpty(options.Password))
        {
            methods.Add(new PasswordAuthenticationMethod(options.Username, options.Password));
        }

        if (methods.Count == 0) throw new SshNotConfiguredException();

        return new Renci.SshNet.ConnectionInfo(
            options.Host,
            options.Port <= 0 ? 22 : options.Port,
            options.Username,
            methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, options.ConnectTimeoutSeconds)),
        };
    }
}
