using System.IO;
using System.Text;
using System.Text.Json;
using RASLogAggregator.Models;

namespace RASLogAggregator.Services;

/// <summary>Configuration de l'application, chargée depuis config.json (sinon valeurs par défaut).</summary>
public class AppConfig
{
    public string AdminShare { get; set; } = "C$";
    public string LogSubPath { get; set; } = @"ProgramData\Parallels\RASLogs";
    public int MaxLinesPerFile { get; set; } = 15000;
    public long MaxBytesPerFile { get; set; } = 16L * 1024 * 1024;
    public string Encoding { get; set; } = "utf-8";

    /// <summary>Durée maximale de la découverte. Au-delà, les sites déjà lus sont conservés.</summary>
    public int DiscoveryTimeoutSeconds { get; set; } = 180;

    /// <summary>Nombre de serveurs lus en parallèle (utile avec de nombreux RDSH).</summary>
    public int MaxParallelServers { get; set; } = 8;

    /// <summary>Contrôleurs de domaine et CA à interroger (journaux Windows uniquement, jamais C$).</summary>
    public string[] DomainControllers { get; set; } = Array.Empty<string>();
    public string[] CertificateAuthorities { get; set; } = Array.Empty<string>();

    /// <summary>Comptes NLA de RAS : leur refus d'ouverture de session sur un RDSH est normal.</summary>
    public string[] NlaUsers { get; set; } = { "NLAUser" };

    /// <summary>
    /// Faux par défaut : avec un compte T1/T2, les journaux Windows exigent Kerberos et C$ refuse
    /// les adresses IP. À activer seulement si un serveur ne sait pas faire autrement.
    /// </summary>
    public bool AllowNtlm { get; set; }

    public int EventLookbackHours { get; set; } = 24;
    public int MaxEventsPerLog { get; set; } = 300;

    [System.Text.Json.Serialization.JsonIgnore]
    public int ParallelServers => Math.Clamp(MaxParallelServers, 1, 32);

    /// <summary>Si vrai, tous les composants sont lus en local (utile pour un test mono-serveur).</summary>
    public bool ForceLocal { get; set; } = false;

    /// <summary>Noms de serveurs à considérer comme « locaux » (FQDN, alias…).</summary>
    public string[] ExtraLocalNames { get; set; } = Array.Empty<string>();

    public string TimestampRegex { get; set; } =
        @"(?<ts>\d{2}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:[.,]\d{1,3})?)";
    public string SeverityRegex { get; set; } =
        @"\b(?<sev>FATAL|CRITICAL|CRIT|ERROR|ERR|WARNING|WARN|NOTICE|INFO|DEBUG|TRACE|VERBOSE)\b";

    /// <summary>Identifie le début d'une entrée de log. Défaut = crochet RAS « [I … », « [E … ».
    /// Le groupe "sev" (lettre I/E/W/D…) donne la sévérité.</summary>
    public string LineStartRegex { get; set; } = @"^\[(?<sev>[A-Za-z])[\s/]";

    public string[] TimestampFormats { get; set; } =
    {
        "dd-MM-yy HH:mm:ss", "dd-MM-yy HH:mm:ss.fff",
        "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm:ss.fff",
        "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm:ss.fff",
        "MM/dd/yyyy HH:mm:ss", "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss"
    };

    public Dictionary<string, string[]> RoleLogFiles { get; set; } = new()
    {
        ["Broker"] = new[]
        {
            "controller.log", "redundancy.log", "notifdispatch.log", "devscheduler.log",
            "licensing.log", "cpuloadbalancer.log", "powershell.log", "console.log",
            "rasgroupmanager.log", "permission.log"
        },
        ["Gateway"] = new[] { "gateway.log", "HTML5GW.log" },
        ["EnrollmentServer"] = new[] { "EnrollServer.log", "EnrolServer.log" },
        ["RDSHost"] = new[]
        {
            "tsagent.log", "CertLogonCredProv.log", "rasksp.log", "RasExt.log", "LsassSCardMgr.log"
        }
    };

    public Encoding GetEncoding()
    {
        try { return System.Text.Encoding.GetEncoding(Encoding); }
        catch { return System.Text.Encoding.UTF8; }
    }

    public static AppConfig Load()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "config.json");
            if (File.Exists(path))
            {
                var opts = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), opts);
                if (cfg != null) return cfg.Normalize();
            }
        }
        catch { /* repli sur les valeurs par défaut */ }
        return new AppConfig();
    }

    /// <summary>
    /// Borne les valeurs et complète les rôles absents : un config.json d'une version
    /// antérieure continue de fonctionner et bénéficie des nouveaux rôles.
    /// </summary>
    private AppConfig Normalize()
    {
        foreach (var kv in new AppConfig().RoleLogFiles)
            RoleLogFiles.TryAdd(kv.Key, kv.Value);
        DiscoveryTimeoutSeconds = Math.Clamp(DiscoveryTimeoutSeconds, 30, 900);
        EventLookbackHours = Math.Clamp(EventLookbackHours, 1, 720);
        MaxEventsPerLog = Math.Clamp(MaxEventsPerLog, 10, 5000);
        DomainControllers ??= Array.Empty<string>();
        CertificateAuthorities ??= Array.Empty<string>();
        NlaUsers ??= Array.Empty<string>();
        return this;
    }

    /// <summary>Hôtes AD déclarés dans la configuration, sous forme de composants.</summary>
    public List<RasComponent> DirectoryHosts() =>
        DomainControllers.Select(s => new RasComponent { Role = Roles.DomainController, Server = s.Trim() })
            .Concat(CertificateAuthorities.Select(s => new RasComponent { Role = Roles.CertificateAuthority, Server = s.Trim() }))
            .Where(c => InputValidation.IsValidServerName(c.Server)).ToList();
}
