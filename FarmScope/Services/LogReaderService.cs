using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using RASLogAggregator.Models;

namespace RASLogAggregator.Services;

/// <summary>
/// Lit les fichiers de log RAS sur les partages admin (\\serveur\C$\ProgramData\Parallels\RASLogs)
/// et les transforme en entrées agrégées.
/// </summary>
public class LogReaderService
{
    private const string DefaultTimestampRegex = @"(?<ts>\d{2}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:[.,]\d{1,3})?)";
    private const string DefaultSeverityRegex = @"\b(?<sev>FATAL|CRITICAL|CRIT|ERROR|ERR|WARNING|WARN|NOTICE|INFO|DEBUG|TRACE|VERBOSE)\b";
    private const string DefaultLineStartRegex = @"^\[(?<sev>[A-Za-z])[\s/]";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex AltMsRegex = new(@"(\d{2}:\d{2}:\d{2}):(\d{1,3})$", RegexOptions.Compiled, RegexTimeout);

    private const int MaxMessageChars = 64 * 1024;

    private readonly AppConfig _cfg;
    private readonly string _adminShare;
    private readonly string _logSubPath;
    private readonly int _maxLines;
    private readonly long _maxBytes;
    private readonly Regex _tsRegex;
    private readonly Regex _sevRegex;
    private readonly Regex _lineStartRegex;
    private readonly Encoding _enc;

    // Noms et IP identifiant la machine locale (calculés une fois à la construction).
    private readonly HashSet<string> _localNames;
    private readonly HashSet<string> _localIps;
    private readonly ConcurrentDictionary<string, bool> _localCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _forceLocal;

    public LogReaderService(AppConfig cfg)
    {
        _cfg = cfg;
        _adminShare = InputValidation.IsValidShareName(cfg.AdminShare) ? cfg.AdminShare : "C$";
        _logSubPath = InputValidation.IsSafeRelativePath(cfg.LogSubPath)
            ? cfg.LogSubPath
            : @"ProgramData\Parallels\RASLogs";
        _maxLines = Math.Clamp(cfg.MaxLinesPerFile, 100, 200_000);
        _maxBytes = Math.Clamp(cfg.MaxBytesPerFile, 64L * 1024, 128L * 1024 * 1024);

        _tsRegex = CompileRegex(cfg.TimestampRegex, DefaultTimestampRegex, RegexOptions.Compiled);
        _sevRegex = CompileRegex(cfg.SeverityRegex, DefaultSeverityRegex, RegexOptions.Compiled | RegexOptions.IgnoreCase);
        _lineStartRegex = CompileRegex(cfg.LineStartRegex, DefaultLineStartRegex, RegexOptions.Compiled);
        _enc = cfg.GetEncoding();
        _forceLocal = cfg.ForceLocal;
        (_localNames, _localIps) = BuildLocalIdentity(cfg.ExtraLocalNames);
    }

    private static Regex CompileRegex(string? pattern, string fallback, RegexOptions options)
    {
        if (!string.IsNullOrEmpty(pattern))
        {
            try { return new Regex(pattern, options, RegexTimeout); }
            catch (ArgumentException) { /* repli sur la regex par défaut */ }
        }
        return new Regex(fallback, options, RegexTimeout);
    }

    public enum FileStatus { Read, Absent, Failed }

    public record FileResult(string Server, string Role, string File, FileStatus Status, string? Error = null);

    private static (HashSet<string> names, HashSet<string> ips) BuildLocalIdentity(string[] extra)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "localhost", "127.0.0.1", "::1", "." };
        var ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "127.0.0.1", "::1" };
        foreach (var e in extra ?? Array.Empty<string>())
            if (!string.IsNullOrWhiteSpace(e)) names.Add(e.Trim());
        try
        {
            names.Add(Environment.MachineName);
            var host = Dns.GetHostName();
            names.Add(host);
            var entry = Dns.GetHostEntry(host);
            if (!string.IsNullOrEmpty(entry.HostName))
            {
                names.Add(entry.HostName);
                names.Add(entry.HostName.Split('.')[0]);
            }
            foreach (var a in entry.Aliases) names.Add(a);
            foreach (var ip in entry.AddressList) ips.Add(ip.ToString());
        }
        catch { /* best effort */ }
        return (names, ips);
    }

    /// <summary>
    /// Vrai si le serveur désigne la machine locale : par nom (FQDN, hostname court, alias,
    /// noms épinglés) ou par IP (le nom est résolu et comparé aux IP locales — couvre les
    /// CNAME/FQDN qui diffèrent du hostname Windows). Résultat mis en cache.
    /// Forçable via config (ForceLocal).
    /// </summary>
    public bool IsLocal(string server)
    {
        if (_forceLocal) return true;
        if (string.IsNullOrWhiteSpace(server)) return false;

        return _localCache.GetOrAdd(server, s =>
        {
            if (_localNames.Contains(s)) return true;
            if (_localNames.Contains(s.Split('.')[0])) return true;
            try
            {
                foreach (var a in Dns.GetHostAddresses(s))
                {
                    if (IPAddress.IsLoopback(a)) return true;
                    if (_localIps.Contains(a.ToString())) return true;
                }
            }
            catch { /* résolution impossible : on considère distant */ }
            return false;
        });
    }

    /// <summary>
    /// Chemin d'accès à un fichier de log : local direct si le composant est sur cette
    /// machine (évite le loopback UNC bloqué par Windows), sinon partage admin UNC.
    /// Valide le serveur, le chemin relatif et l'appartenance au dossier de logs.
    /// </summary>
    public string BuildPath(string server, string file)
    {
        if (!InputValidation.IsValidServerName(server))
            throw new ArgumentException(Loc.T("err_invalid_server"), nameof(server));
        if (!InputValidation.IsSafeRelativePath(file))
            throw new ArgumentException(Loc.T("err_invalid_path"), nameof(file));

        string baseDir;
        if (IsLocal(server))
        {
            var drive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            baseDir = Path.Combine(drive + "\\", _logSubPath);
        }
        else
        {
            baseDir = $@"\\{server}\{_adminShare}\{_logSubPath}";
        }

        var candidate = Path.Combine(baseDir, file);
        if (!InputValidation.IsPathWithinDirectory(baseDir, candidate))
            throw new ArgumentException(Loc.T("err_invalid_path"), nameof(file));

        return Path.GetFullPath(candidate);
    }

    /// <summary>
    /// Lit l'ensemble des logs, serveur par serveur et en parallèle, avec le compte prévu par
    /// <paramref name="plan"/>. Si ce compte ne peut pas ouvrir C$, le serveur est signalé en
    /// erreur et n'est pas lu avec un autre compte.
    /// <paramref name="report"/> reçoit le statut de chaque fichier (appels sérialisés).
    /// </summary>
    public List<LogEntry> ReadAll(IReadOnlyCollection<RasComponent> components, CredentialPlan plan,
                                  Action<FileResult>? report = null, IProgress<string>? progress = null,
                                  CancellationToken ct = default)
    {
        var slots = plan.ResolveServers(components);
        var entries = new List<LogEntry>();
        var gate = new object();

        Parallel.ForEach(components.GroupBy(c => c.Server, StringComparer.OrdinalIgnoreCase),
            new ParallelOptions { MaxDegreeOfParallelism = _cfg.ParallelServers, CancellationToken = ct },
            g =>
            {
                var results = new List<FileResult>();
                var read = new List<LogEntry>();
                ReadServer(g.Key, g.ToList(), plan.Get(slots[g.Key]), read, results, progress, ct);
                lock (gate)
                {
                    entries.AddRange(read);
                    foreach (var r in results) report?.Invoke(r);
                }
            });

        // Tri global par horodatage (les entrées sans timestamp parsé vont à la fin).
        entries.Sort((a, b) =>
        {
            if (a.Timestamp.HasValue && b.Timestamp.HasValue) return a.Timestamp.Value.CompareTo(b.Timestamp.Value);
            if (a.Timestamp.HasValue) return -1;
            if (b.Timestamp.HasValue) return 1;
            return 0;
        });
        return entries;
    }

    private void ReadServer(string server, List<RasComponent> comps, AdminCredential? cred,
                            List<LogEntry> entries, List<FileResult> results,
                            IProgress<string>? progress, CancellationToken ct)
    {
        const int perFileTimeoutMs = 8000;
        const int mountTimeoutMs = 20000;

        var files = comps.Select(c => c.Role).Distinct()
            .SelectMany(role => _cfg.RoleLogFiles.TryGetValue(role, out var f)
                ? f.Select(file => (role, file)) : Enumerable.Empty<(string role, string file)>())
            .ToList();
        if (files.Count == 0) return;

        void FailAll(string error)
        {
            foreach (var (role, file) in files)
                results.Add(new FileResult(server, role, file, FileStatus.Failed, error));
        }

        if (!InputValidation.IsValidServerName(server)) { FailAll(Loc.T("err_invalid_server")); return; }

        // Sonde TCP 445 avant tout accès : un hôte injoignable est signalé au lieu de bloquer.
        bool local = IsLocal(server);
        if (!local && !IsSmbReachable(server, 445, 2500)) { FailAll(Loc.T("err_unreachable")); return; }

        // Par adresse IP, Windows n'utilise pas Kerberos : le compte partirait en NTLM.
        if (!local && cred != null && !_cfg.AllowNtlm && IPAddress.TryParse(server, out _))
        {
            FailAll(Loc.T("err_ntlm_ip"));
            return;
        }

        IDisposable? mount = null;
        if (!local && cred != null)
        {
            var open = RunBounded<IDisposable>(() => new NetworkConnection($@"\\{server}\{_adminShare}", cred));
            try
            {
                if (!open.Wait(mountTimeoutMs, ct))
                {
                    // Si l'ouverture aboutit plus tard, la session est refermée aussitôt.
                    open.ContinueWith(t => t.Result.Dispose(), CancellationToken.None,
                        TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                    FailAll(Loc.T("err_mount_timeout"));
                    return;
                }
                mount = open.Result;
            }
            catch (AggregateException ex)
            {
                FailAll(Loc.F("err_mount", cred.User, ex.GetBaseException().Message));
                return;
            }
        }

        try
        {
            foreach (var roleFiles in files.GroupBy(f => f.role))
            {
                int start = results.Count;
                foreach (var (role, file) in roleFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!InputValidation.IsSafeRelativePath(file))
                    {
                        results.Add(new FileResult(server, role, file, FileStatus.Failed, Loc.T("err_invalid_path")));
                        continue;
                    }

                    var path = BuildPath(server, file);
                    progress?.Report(Loc.F("st_reading_file", server, file));

                    // Lecture bornée par un timeout : un accès bloqué ne fige pas l'application.
                    var work = RunBounded(() => ReadFile(path, server, role, file));
                    if (!work.Wait(perFileTimeoutMs, ct))
                    {
                        results.Add(new FileResult(server, role, file, FileStatus.Failed, Loc.T("err_timeout")));
                        continue;
                    }
                    var (status, error, read) = work.Result;
                    entries.AddRange(read);
                    results.Add(new FileResult(server, role, file, status, error));
                }

                // Un fichier absent est normal ; tous absents signifie mauvais dossier ou agent non installé.
                if (results.Skip(start).All(r => r.Status == FileStatus.Absent))
                    results.Add(new FileResult(server, roleFiles.Key, "*", FileStatus.Failed,
                        Loc.F("err_no_logs", _logSubPath)));
            }
        }
        finally { mount?.Dispose(); }
    }

    /// <summary>Exécute une opération potentiellement bloquante sur un thread dédié (hors pool).</summary>
    private static Task<T> RunBounded<T>(Func<T> f) =>
        Task.Factory.StartNew(f, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// Ouvre directement le fichier : File.Exists renvoie false aussi en cas d'accès refusé,
    /// ce qui ferait passer un problème de droits pour un fichier absent.
    /// </summary>
    private (FileStatus, string?, List<LogEntry>) ReadFile(string path, string server, string role, string file)
    {
        try
        {
            var text = ReadTailText(path, _maxLines, _maxBytes, _enc);
            return (FileStatus.Read, null, Parse(text, server, role, file).ToList());
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (FileStatus.Absent, null, new List<LogEntry>());
        }
        catch (Exception ex) { return (FileStatus.Failed, ex.Message, new List<LogEntry>()); }
    }

    /// <summary>Teste rapidement la joignabilité SMB d'un hôte (connexion TCP avec timeout).</summary>
    private static bool IsSmbReachable(string host, int port, int timeoutMs)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            client.ConnectAsync(host, port, cts.Token).AsTask().GetAwaiter().GetResult();
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Lit la fin d'un fichier (les <paramref name="maxLines"/> dernières lignes, bornées à
    /// <paramref name="maxBytes"/> octets) en lisant par blocs depuis la fin, pour éviter de
    /// charger des logs volumineux via SMB.
    /// L'encodage est auto-détecté via le BOM (les logs RAS sont souvent en UTF-16).
    /// FileShare.ReadWrite permet de lire un fichier ouvert en écriture par le service RAS.
    /// </summary>
    private static string ReadTailText(string path, int maxLines, long maxBytes, Encoding fallbackEnc)
    {
        const int block = 64 * 1024;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                      FileShare.ReadWrite | FileShare.Delete);

        var enc = DetectEncoding(fs, fallbackEnc);
        bool isUtf16Le = enc.CodePage == 1200;
        bool isUtf16Be = enc.CodePage == 1201;
        bool isUtf16 = isUtf16Le || isUtf16Be;

        long pos = isUtf16 ? (fs.Length & ~1L) : fs.Length;
        if (pos == 0) return string.Empty;

        var chunks = new LinkedList<byte[]>();
        int newlines = 0;
        long totalRead = 0;

        while (pos > 0 && newlines <= maxLines && totalRead < maxBytes)
        {
            long remainingBudget = maxBytes - totalRead;
            int toRead = (int)Math.Min(Math.Min(block, pos), remainingBudget);
            if (isUtf16) toRead &= ~1;
            if (toRead <= 0) break;

            pos -= toRead;
            var buf = new byte[toRead];
            fs.Seek(pos, SeekOrigin.Begin);
            ReadExactly(fs, buf, toRead);
            chunks.AddFirst(buf);
            totalRead += toRead;

            if (isUtf16Le)
            {
                for (int i = 0; i + 1 < toRead; i += 2)
                    if (buf[i] == 0x0A && buf[i + 1] == 0x00) newlines++;
            }
            else if (isUtf16Be)
            {
                for (int i = 0; i + 1 < toRead; i += 2)
                    if (buf[i] == 0x00 && buf[i + 1] == 0x0A) newlines++;
            }
            else
            {
                for (int i = 0; i < toRead; i++)
                    if (buf[i] == (byte)'\n') newlines++;
            }
        }

        using var ms = new MemoryStream();
        foreach (var c in chunks) ms.Write(c, 0, c.Length);
        var text = enc.GetString(ms.ToArray()).TrimStart('\uFEFF');

        var lines = text.Split('\n');
        if (lines.Length > maxLines)
            lines = lines.Skip(lines.Length - maxLines).ToArray();
        return string.Join("\n", lines);
    }

    /// <summary>Détecte l'encodage d'après le BOM en tête de fichier (UTF-8, UTF-16 LE/BE).</summary>
    private static Encoding DetectEncoding(FileStream fs, Encoding fallback)
    {
        var bom = new byte[4];
        fs.Seek(0, SeekOrigin.Begin);
        int n = fs.Read(bom, 0, 4);
        fs.Seek(0, SeekOrigin.Begin);

        if (n >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF) return new UTF8Encoding(false);
        if (n >= 2 && bom[0] == 0xFF && bom[1] == 0xFE) return Encoding.Unicode;          // UTF-16 LE
        if (n >= 2 && bom[0] == 0xFE && bom[1] == 0xFF) return Encoding.BigEndianUnicode;  // UTF-16 BE
        return fallback;
    }

    private static void ReadExactly(Stream s, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int r = s.Read(buffer, read, count - read);
            if (r == 0) break;
            read += r;
        }
    }

    /// <summary>
    /// Parse le texte d'un log. Une nouvelle entrée commence à chaque ligne matchant
    /// <c>LineStartRegex</c> (par défaut le crochet RAS « [I … », « [E … »). La sévérité
    /// est tirée de la lettre du crochet (groupe "sev") si présente, sinon des mots-clés.
    /// L'horodatage est cherché n'importe où dans la ligne. Les lignes de continuation
    /// (stack traces…) sont rattachées à l'entrée courante.
    /// </summary>
    private IEnumerable<LogEntry> Parse(string text, string server, string role, string file)
    {
        LogEntry? cur = null;
        var body = new StringBuilder();
        int ln = 0;

        // StringBuilder et plafond : un log fait d'une seule entrée géante (corrompu ou forgé
        // sur un serveur compromis) ne doit pas bloquer le poste d'administration.
        void AddLine(string l)
        {
            if (body.Length >= MaxMessageChars) return;
            body.Append('\n').Append(l, 0, Math.Min(l.Length, MaxMessageChars - body.Length));
            if (body.Length >= MaxMessageChars) body.Append(" […]");
        }

        foreach (var raw in text.Split('\n'))
        {
            ln++;
            var line = raw.TrimEnd('\r');
            if (line.Length > MaxMessageChars) line = line[..MaxMessageChars] + " […]";
            if (line.Length == 0 && cur == null) continue;

            Match start;
            try { start = _lineStartRegex.Match(line); }
            catch (RegexMatchTimeoutException) { start = Match.Empty; }

            if (start.Success)
            {
                if (cur != null) yield return Close(cur, body);

                cur = new LogEntry
                {
                    Server = server, Role = role, LogFile = file, LineNumber = ln, Message = line
                };

                // Sévérité : lettre du crochet si capturée, sinon recherche par mot-clé.
                cur.Severity = start.Groups["sev"].Success
                    ? Normalize(start.Groups["sev"].Value)
                    : DetectSeverity(line);

                // Horodatage : n'importe où dans la ligne.
                Match tm;
                try { tm = _tsRegex.Match(line); }
                catch (RegexMatchTimeoutException) { tm = Match.Empty; }

                if (tm.Success)
                {
                    cur.RawTimestamp = tm.Groups["ts"].Value;
                    cur.Timestamp = TryParseTs(tm.Groups["ts"].Value);
                }
            }
            else if (cur != null)
            {
                AddLine(line);
            }
            else
            {
                cur = new LogEntry
                {
                    Server = server, Role = role, LogFile = file, LineNumber = ln,
                    Severity = DetectSeverity(line), Message = line
                };
            }
        }

        if (cur != null) yield return Close(cur, body);
    }

    /// <summary>Rattache les lignes de continuation accumulées à l'entrée terminée.</summary>
    private static LogEntry Close(LogEntry entry, StringBuilder body)
    {
        if (body.Length > 0) entry.Message += body.ToString();
        body.Clear();
        return entry;
    }

    private string DetectSeverity(string line)
    {
        try
        {
            var m = _sevRegex.Match(line);
            return m.Success ? Normalize(m.Groups["sev"].Value) : "INFO";
        }
        catch (RegexMatchTimeoutException)
        {
            return "INFO";
        }
    }

    private static string Normalize(string sev) => sev.ToUpperInvariant() switch
    {
        "F" or "FATAL" or "C" or "CRITICAL" or "CRIT" or "E" or "ERROR" or "ERR" => "ERROR",
        "W" or "WARNING" or "WARN" => "WARN",
        "N" or "NOTICE" or "I" or "INFO" => "INFO",
        "D" or "DEBUG" => "DEBUG",
        "T" or "V" or "TRACE" or "VERBOSE" => "TRACE",
        _ => "OTHER"
    };

    private DateTime? TryParseTs(string s)
    {
        s = s.Trim();
        if (DateTime.TryParseExact(s, _cfg.TimestampFormats, CultureInfo.InvariantCulture,
                                   DateTimeStyles.None, out var dt)) return dt;

        // Certains logs utilisent ':' avant les millisecondes (HH:mm:ss:fff) -> on normalise en '.'.
        string alt = s;
        try { alt = AltMsRegex.Replace(s, "$1.$2"); }
        catch (RegexMatchTimeoutException) { /* garde s tel quel */ }

        if (DateTime.TryParseExact(alt, _cfg.TimestampFormats, CultureInfo.InvariantCulture,
                                   DateTimeStyles.None, out dt)) return dt;

        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return dt;
        return null;
    }
}
