namespace SendToServer.Options;

/// <summary>
/// Browser-facing settings: optional password protection and how often the
/// remote directory is polled for changes.
/// </summary>
public sealed class ViewerOptions
{
    /// <summary>Plain password. Prefer PasswordHash or the VIEWER__PASSWORD environment variable.</summary>
    public string? Password { get; set; }

    /// <summary>Base64 encoded SHA-256 of the password. Takes precedence over Password.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>Directory poll interval used for live (SSE) updates.</summary>
    public int PollIntervalMs { get; set; } = 2000;

    /// <summary>Largest single file the browser may upload, in bytes.</summary>
    public long MaxUploadBytes { get; set; } = 8L * 1024 * 1024 * 1024;
}
