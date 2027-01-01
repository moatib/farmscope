using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using RASLogAggregator.Models;

namespace RASLogAggregator.Services;

/// <summary>
/// Lit à distance (RPC) les journaux Windows utiles au diagnostic de l'authentification.
/// Chaque requête est filtrée côté serveur : seuls les échecs récents transitent.
/// </summary>
public class EventLogCollector
{
    private const int PerServerTimeoutMs = 30_000;

    private readonly AppConfig _cfg;
    private readonly LogReaderService _reader;

    public EventLogCollector(AppConfig cfg, LogReaderService reader)
    {
        _cfg = cfg;
        _reader = reader;
    }

    public record SourceError(string Server, string Role, string Log, string Error);

    private sealed record Query(string Log, string Filter);

    private const string Kdc =
        "Provider[@Name='Microsoft-Windows-Kerberos-Key-Distribution-Center' or @Name='Kdcsvc' or @Name='KDC']";

    /// <summary>Requêtes par rôle. {T} est remplacé par la fenêtre de temps.</summary>
    private static Query[] QueriesFor(string role) => role switch
    {
        Roles.Enrollment => new[]
        {
            new Query("Security", "*[System[(EventID=4625) and {T}]]"),
            new Query("System", "*[System[Provider[@Name='Microsoft-Windows-Security-Kerberos'] and (Level=1 or Level=2 or Level=3) and {T}]]"),
            new Query("Application", "*[System[Provider[@Name='Microsoft-Windows-CertificateServicesClient-CertEnroll' or @Name='Microsoft-Windows-CertificateServicesClient-AutoEnrollment'] and (Level=1 or Level=2 or Level=3) and {T}]]")
        },
        Roles.Rdsh => new[]
        {
            new Query("Security", "*[System[(EventID=4625) and {T}]]"),
            new Query("System", "*[System[Provider[@Name='Microsoft-Windows-Security-Kerberos'] and (Level=1 or Level=2 or Level=3) and {T}]]"),
            new Query("Microsoft-Windows-CAPI2/Operational", "*[System[(Level=1 or Level=2) and {T}]]")
        },
        Roles.DomainController => new[]
        {
            new Query("Security", "*[System[(EventID=4771) and {T}]]"),
            new Query("Security", "*[System[(EventID=4768) and {T}] and EventData[Data[@Name='Status']!='0x0']]"),
            new Query("System", "*[System[" + Kdc + " and (EventID=19 or EventID=20 or EventID=21 or EventID=29 or EventID=39 or EventID=40 or EventID=41) and {T}]]")
        },
        Roles.CertificateAuthority => new[]
        {
            new Query("Application", "*[System[Provider[@Name='Microsoft-Windows-CertificationAuthority'] and (Level=1 or Level=2 or Level=3) and {T}]]"),
            new Query("Security", "*[System[(EventID=4888) and {T}]]")
        },
        _ => Array.Empty<Query>()
    };

    public List<LogEntry> ReadAll(IReadOnlyCollection<RasComponent> components, CredentialPlan plan,
                                  Action<SourceError>? onError = null, IProgress<string>? progress = null,
                                  CancellationToken ct = default)
    {
        var slots = plan.ResolveServers(components);
        var targets = components.Where(c => QueriesFor(c.Role).Length > 0)
                                .GroupBy(c => c.Server, StringComparer.OrdinalIgnoreCase).ToList();
        var all = new List<LogEntry>();
        var gate = new object();

        Parallel.ForEach(targets,
            new ParallelOptions { MaxDegreeOfParallelism = _cfg.ParallelServers, CancellationToken = ct },
            g =>
            {
                progress?.Report(Loc.F("st_reading_events", g.Key));
                var roles = g.Select(c => c.Role).Distinct().ToList();
                var entries = new List<LogEntry>();
                var errors = new List<SourceError>();

                // Thread dédié : un RPC bloqué (pare-feu) ne fige ni l'UI ni le pool de threads.
                var work = Task.Factory.StartNew(
                    () => ReadServer(g.Key, roles, plan.Get(slots[g.Key]), entries, errors),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                bool done = work.Wait(PerServerTimeoutMs, ct);
                lock (gate)
                {
                    lock (entries)
                    {
                        all.AddRange(entries);
                        foreach (var e in errors) onError?.Invoke(e);
                    }
                    if (!done)
                        onError?.Invoke(new SourceError(g.Key, string.Join("/", roles), "*", Loc.T("err_events_timeout")));
                }
            });
        return all;
    }

    private void ReadServer(string server, List<string> roles, AdminCredential? cred,
                            List<LogEntry> entries, List<SourceError> errors)
    {
        void Fail(string role, string log, string msg)
        {
            lock (entries) errors.Add(new SourceError(server, role, log, msg));
        }

        try
        {
            using var session = OpenSession(server, cred);
            foreach (var role in roles)
            {
                foreach (var q in QueriesFor(role))
                {
                    try
                    {
                        var read = ReadQuery(session, server, role, q);
                        lock (entries) entries.AddRange(read);
                    }
                    catch (EventLogNotFoundException) { /* journal absent sur cette version de Windows */ }
                    catch (Exception ex) { Fail(role, q.Log, ex.Message); }
                }
            }
        }
        catch (Exception ex) { Fail(string.Join("/", roles), "*", ex.Message); }
    }

    private EventLogSession OpenSession(string server, AdminCredential? cred)
    {
        if (_reader.IsLocal(server)) return new EventLogSession();
        if (cred == null) return new EventLogSession(server);

        // Kerberos imposé pour un compte T1/T2 : le serveur doit prouver son identité, et aucun
        // hachage NTLM n'est exposé à une machine compromise ou à un nom détourné.
        var (domain, user) = cred.Split();
        return new EventLogSession(server, domain ?? "", user, cred.Password,
            _cfg.AllowNtlm ? SessionAuthentication.Negotiate : SessionAuthentication.Kerberos);
    }

    private List<LogEntry> ReadQuery(EventLogSession session, string server, string role, Query q)
    {
        long ms = _cfg.EventLookbackHours * 3_600_000L;
        var xpath = q.Filter.Replace("{T}", $"TimeCreated[timediff(@SystemTime) <= {ms}]");
        var query = new EventLogQuery(q.Log, PathType.LogName, xpath) { Session = session, ReverseDirection = true };

        var list = new List<LogEntry>();
        using var reader = new EventLogReader(query);
        while (list.Count < _cfg.MaxEventsPerLog && reader.ReadEvent() is { } rec)
        {
            using (rec) list.Add(ToEntry(rec, server, role, q.Log));
        }
        return list;
    }

    private static LogEntry ToEntry(EventRecord rec, string server, string role, string log)
    {
        var xml = rec.ToXml();
        var data = ParseData(xml);

        // Les événements Security sont restitués depuis leurs champs bruts : plus rapide que
        // FormatDescription à distance, et indépendant de la langue du serveur.
        string? text = null;
        if (log != "Security")
        {
            try { text = rec.FormatDescription(); } catch (EventLogException) { }
        }
        if (string.IsNullOrWhiteSpace(text))
            text = string.Join(" · ", data.Where(d => d.Value is not ("" or "-")).Select(d => $"{d.Key}={d.Value}"));

        // CAPI2 ne met le code d'erreur que dans un attribut XML : on l'ajoute au texte.
        if (log.StartsWith("Microsoft-Windows-CAPI2", StringComparison.Ordinal))
            text += " " + string.Join(" ", Regex.Matches(xml, "<Result value=[\"'](?<c>[0-9A-Fa-f]{8})[\"']")
                .Select(m => "0x" + m.Groups["c"].Value).Distinct());

        return new LogEntry
        {
            Timestamp = rec.TimeCreated,
            Server = server,
            Role = role,
            LogFile = log,
            EventId = rec.Id,
            EventData = data,
            Severity = log == "Security" || rec.Level is 1 or 2 ? "ERROR" : "WARN",
            Message = $"[{rec.ProviderName} {rec.Id}] {text}"
        };
    }

    private static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null
    };

    /// <summary>Extrait les champs nommés (EventData ou UserData) du XML d'un événement.</summary>
    public static Dictionary<string, string> ParseData(string xml)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), XmlSettings);
            var root = XDocument.Load(reader).Root;
            int i = 0;
            foreach (var body in root?.Elements().Where(e => e.Name.LocalName is "EventData" or "UserData")
                                 ?? Enumerable.Empty<XElement>())
                foreach (var el in body.Descendants().Where(e => !e.HasElements))
                {
                    i++;
                    var name = el.Attribute("Name")?.Value
                               ?? (el.Name.LocalName == "Data" ? $"Data{i}" : el.Name.LocalName);
                    d[name] = el.Value.Trim();
                }
        }
        catch (XmlException) { /* événement illisible : on garde la description */ }
        return d;
    }
}
