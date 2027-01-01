using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace RASLogAggregator.Services;

/// <summary>
/// Validation stricte des noms de serveurs, partages administratifs et chemins
/// relatifs afin d'empêcher les traversées de chemin et entrées malformées.
/// </summary>
public static class InputValidation
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly Regex HostnameRegex = new(
        @"^[A-Za-z0-9](?:[A-Za-z0-9\-_.]{0,253}[A-Za-z0-9])?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex ShareNameRegex = new(
        @"^[A-Za-z0-9._\-$]{1,80}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    public static bool IsValidServerName(string? server)
    {
        if (string.IsNullOrWhiteSpace(server) || server.Length > 255)
            return false;

        foreach (char c in server)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
                return false;
        }

        if (server.Contains('\\') || server.Contains('/') || server.Contains("..") || server.Contains('%'))
            return false;

        if (IPAddress.TryParse(server, out var ip) &&
            ip.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
        {
            return true;
        }

        if (server.Contains(':'))
            return false;

        try
        {
            return HostnameRegex.IsMatch(server);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    public static bool IsValidShareName(string? share)
    {
        if (string.IsNullOrWhiteSpace(share) || share is "." or "..")
            return false;

        try
        {
            return ShareNameRegex.IsMatch(share);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    public static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (path.Contains(':') || path.StartsWith('\\') || path.StartsWith('/') || Path.IsPathRooted(path))
            return false;

        foreach (char c in path)
        {
            if (c == '\0' || char.IsControl(c))
                return false;
        }

        var segments = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;

        foreach (var seg in segments)
        {
            if (seg is "." or "..")
                return false;
        }

        return true;
    }

    public static bool IsPathWithinDirectory(string baseDir, string candidatePath)
    {
        try
        {
            var fullBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir))
                           + Path.DirectorySeparatorChar;
            var fullCandidate = Path.GetFullPath(candidatePath);
            return fullCandidate.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
