using System.Text;

namespace SendToServer.Ssh;

public sealed class PathEscapeException : Exception
{
    public PathEscapeException(string message) : base(message) { }
}

/// <summary>
/// POSIX path handling for remote paths. Browsers may only reach paths inside
/// the configured root; anything that resolves outside it is rejected.
/// </summary>
public static class RemotePath
{
    public static string NormalizeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "/";
        if (root.Contains('\0')) throw new ArgumentException("root contains a null character", nameof(root));
        if (!root.StartsWith('/')) throw new ArgumentException("root must be an absolute path", nameof(root));
        return NormalizeAbsolute(root);
    }

    /// <summary>
    /// Resolves a browser-supplied path against the configured root.
    /// Absolute paths are accepted only when they are inside the root.
    /// </summary>
    public static string Resolve(string root, string? requested)
    {
        root = NormalizeRoot(root);
        if (string.IsNullOrEmpty(requested)) return root;
        if (requested.Contains('\0')) throw new PathEscapeException("path contains a null character");
        // "/" always means the viewer root, never the remote filesystem root.
        if (requested == "/") return root;

        var candidate = requested.StartsWith('/')
            ? NormalizeAbsolute(requested)
            : NormalizeAbsolute(root + "/" + requested);

        if (!IsWithin(root, candidate))
        {
            throw new PathEscapeException("path is outside the configured root");
        }

        return candidate;
    }

    public static string NormalizeAbsolute(string path)
    {
        if (string.IsNullOrEmpty(path)) return "/";
        if (path.Contains('\0')) throw new PathEscapeException("path contains a null character");

        var segments = new List<string>();
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }

        return "/" + string.Join('/', segments);
    }

    public static bool IsWithin(string root, string path)
    {
        root = NormalizeRoot(root);
        if (root == "/") return path.StartsWith('/');
        return path == root || path.StartsWith(root + "/", StringComparison.Ordinal);
    }

    /// <summary>Parent of path, or null when path is the root itself.</summary>
    public static string? TryParent(string root, string path)
    {
        root = NormalizeRoot(root);
        path = Resolve(root, path);
        if (path == root) return null;

        var index = path.LastIndexOf('/');
        var parent = index <= 0 ? "/" : path[..index];
        return parent == path ? null : parent;
    }

    /// <summary>Path relative to the root, used for breadcrumbs. Root itself is "/".</summary>
    public static string ToDisplay(string root, string path)
    {
        root = NormalizeRoot(root);
        path = Resolve(root, path);
        if (path == root) return "/";
        if (root == "/") return path;
        return path[root.Length..];
    }

    /// <summary>Joins a directory and a single entry name.</summary>
    public static string Combine(string directory, string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\0'))
        {
            throw new ArgumentException("invalid entry name", nameof(name));
        }
        return directory == "/" ? "/" + name : directory + "/" + name;
    }

    /// <summary>
    /// Returns a safe single path segment for an uploaded file. Browsers may send
    /// a full client path, so only the last segment is kept.
    /// </summary>
    public static string ValidateFileName(string? name)
    {
        if (string.IsNullOrEmpty(name)) throw new PathEscapeException("file name is empty");

        var normalized = name.Replace('\\', '/');
        var leaf = normalized[(normalized.LastIndexOf('/') + 1)..];

        if (leaf.Length == 0 || leaf == "." || leaf == "..")
        {
            throw new PathEscapeException("invalid file name");
        }

        foreach (var ch in leaf)
        {
            if (ch == '\0' || char.IsControl(ch))
            {
                throw new PathEscapeException("file name contains a control character");
            }
        }

        if (!string.Equals(leaf, leaf.Trim(), StringComparison.Ordinal))
        {
            throw new PathEscapeException("file name has leading or trailing whitespace");
        }

        if (Encoding.UTF8.GetByteCount(leaf) > 255)
        {
            throw new PathEscapeException("file name is too long");
        }

        return leaf;
    }

    public static string SanitizeForLog(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.IsControl(ch) ? '?' : ch);
        }
        return builder.ToString();
    }
}
