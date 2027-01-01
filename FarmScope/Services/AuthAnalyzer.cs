using System.Globalization;
using System.Text.RegularExpressions;
using RASLogAggregator.Models;

namespace RASLogAggregator.Services;

/// <summary>
/// Repère les erreurs d'authentification dans les logs RAS et les journaux Windows, et les
/// rattache à une cause d'<see cref="AuthCatalog"/>. Une erreur non reconnue d'un composant
/// d'authentification reste visible comme « non classée » : rien n'est écarté en silence.
/// </summary>
public class AuthAnalyzer
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    private const RegexOptions Opt = RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static Regex R(string p) => new(p, Opt, Timeout);

    // Messages RAS documentés (guide admin RAS 21, « SAML SSO > Error messages ») et KB.
    private static readonly (Regex Rx, string Cause)[] TextRules =
    {
        (R(@"IdP (settings not found|info keys loading failed)"), "saml_idp_missing"),
        (R(@"Failed to (validate and decrypt the response|verify assertion)"), "saml_idp_cert"),
        (R(@"Failed to decrypt the assertion"), "saml_sp_cert"),
        (R(@"Assertion not encrypted"), "saml_not_encrypted"),
        (R(@"Unable to parse SAML|SAML Assertion body is empty"), "saml_parse"),
        (R(@"SAML Theme mismatch"), "saml_theme"),
        (R(@"Failed to match AD User"), "saml_user_match"),
        (R(@"No Enrollment Server available"), "es_none"),
        (R(@"Missing NLA User"), "es_no_nla"),
        (R(@"Failed to read CertID"), "es_unregistered"),
    };

    private static readonly Regex EnrollFail = R(@"Failed to enroll certificate");
    private static readonly Regex HexCode = R(@"\b0x(?<c>[0-9a-f]{8})\b");
    private static readonly Regex UserInText = R(@"\b(?:for|of) user\s+[""']?(?<u>[^\s""'(,;]+)");
    private static readonly Regex AuthWords =
        R(@"saml|assertion|\bidp\b|enrol|certificate|smart ?card|kerberos|\bnla\b|logon|log on|authenticat|credential");

    /// <summary>Fichiers entièrement dédiés à l'authentification : toute erreur y est retenue.</summary>
    private static readonly HashSet<string> AuthFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "EnrollServer.log", "EnrolServer.log", "CertLogonCredProv.log", "rasksp.log",
        "LsassSCardMgr.log", "RasExt.log"
    };

    private readonly HashSet<string> _nlaUsers;

    public AuthAnalyzer(AppConfig cfg) =>
        _nlaUsers = new HashSet<string>(cfg.NlaUsers.Select(ShortName), StringComparer.OrdinalIgnoreCase);

    public List<AuthFinding> Analyze(IEnumerable<LogEntry> entries)
    {
        var list = new List<AuthFinding>();
        foreach (var e in entries)
        {
            AuthFinding? f;
            try { f = e.EventId.HasValue ? FromEvent(e) : FromLog(e); }
            catch (RegexMatchTimeoutException)
            {
                f = e.Severity is "ERROR" or "WARN" && AuthFiles.Contains(e.LogFile)
                    ? Make(e, AuthCatalog.Unclassified, "", "") : null;
            }
            if (f != null) list.Add(f);
        }
        return list;
    }

    public static List<AuthCause> Summarize(IEnumerable<AuthFinding> findings) =>
        findings.GroupBy(f => f.CauseId)
                .Select(g => new AuthCause
                {
                    CauseId = g.Key,
                    Count = g.Count(),
                    Users = g.Select(f => ShortName(f.User)).Where(u => u != "")
                             .Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    StageName = g.First().StageName,
                    Title = AuthCatalog.Title(g.Key)
                })
                .OrderByDescending(c => c.Count).ToList();

    // ---------- Logs RAS ----------

    private static AuthFinding? FromLog(LogEntry e)
    {
        bool problem = e.Severity is "ERROR" or "WARN";
        bool authFile = AuthFiles.Contains(e.LogFile);
        var msg = e.Message;

        // Hors fichier dédié, la ligne doit parler d'authentification.
        if (!authFile && !AuthWords.IsMatch(msg)) return null;

        var user = UserInText.Match(msg) is { Success: true } m ? m.Groups["u"].Value : "";

        foreach (var (rx, cause) in TextRules)
            if (rx.IsMatch(msg)) return Make(e, cause, user, FirstCode(msg));

        if (!problem) return null;

        bool enroll = EnrollFail.IsMatch(msg);
        foreach (Match h in HexCode.Matches(msg))
        {
            if (!AuthCatalog.WindowsCodes.TryGetValue(Hex(h.Groups["c"].Value), out var cause)) continue;
            // KB 125310 : un « revoked » pendant l'enrôlement vise l'agent, pas l'utilisateur.
            if (cause == "cert_revoked" && enroll) cause = "ea_revoked";
            // « Accès refusé » n'est un refus de la CA que pendant un enrôlement.
            if (cause == "ca_denied" && !enroll && h.Value.EndsWith("80070005", StringComparison.Ordinal)) continue;
            return Make(e, cause, user, h.Value);
        }

        return Make(e, enroll ? "enroll_failed" : AuthCatalog.Unclassified, user, FirstCode(msg));
    }

    // ---------- Journaux Windows ----------

    private AuthFinding? FromEvent(LogEntry e)
    {
        string D(string k) => e.EventData != null && e.EventData.TryGetValue(k, out var v) && v != "-" ? v : "";

        if (e.LogFile == "Security")
        {
            var user = D("TargetUserName");
            var domain = D("TargetDomainName");
            var who = user != "" && domain != "" && !user.Contains('@') ? $@"{domain}\{user}" : user;

            switch (e.EventId)
            {
                case 4625:
                {
                    // SubStatus précise la cause ; Status sert quand SubStatus vaut 0.
                    var sub = ParseCode(D("SubStatus"));
                    var status = ParseCode(D("Status"));
                    uint code = sub != 0 ? sub : status;
                    if (!AuthCatalog.WindowsCodes.TryGetValue(code, out var cause) &&
                        !AuthCatalog.WindowsCodes.TryGetValue(status, out cause))
                        cause = "logon_failed";
                    // Seul le refus attendu du compte NLA est du bruit : un compte verrouillé ou
                    // un mauvais mot de passe NLA bloque réellement tous les utilisateurs SAML.
                    if (_nlaUsers.Contains(ShortName(user)) && cause == "logon_right" && e.Role == Roles.Rdsh)
                        cause = AuthCatalog.NlaExpected;
                    return Make(e, cause, who, $"0x{code:X8}");
                }
                case 4768:
                case 4771:
                {
                    var code = ParseCode(D("Status"));
                    var cause = AuthCatalog.KerberosCodes.TryGetValue(code, out var c) ? c : "logon_failed";
                    return Make(e, cause, who, $"KDC 0x{code:X}");
                }
                case 4888:
                    return Make(e, "enroll_failed", D("Requester"), "4888");
            }
            return Make(e, AuthCatalog.Unclassified, who, e.EventId.ToString()!);
        }

        if (e.Role == Roles.DomainController)
        {
            var cause = e.EventId switch
            {
                19 or 20 or 29 => "cert_dc",
                21 => "cert_rejected",
                39 or 40 or 41 => "cert_mapping",
                _ => AuthCatalog.Unclassified
            };
            var user = e.EventId is 19 or 20 or 29 ? "" : D("AccountName") is { Length: > 0 } a ? a : D("Data1");
            return Make(e, cause, user, $"KDC {e.EventId}");
        }

        foreach (Match h in HexCode.Matches(e.Message))
            if (AuthCatalog.WindowsCodes.TryGetValue(Hex(h.Groups["c"].Value), out var cause))
                return Make(e, cause, "", h.Value);

        // CAPI2 journalise aussi des contrôles sans rapport avec la session : sans code connu, on écarte.
        if (e.LogFile.StartsWith("Microsoft-Windows-CAPI2", StringComparison.Ordinal)) return null;

        return Make(e, e.Role == Roles.CertificateAuthority ? "enroll_failed" : AuthCatalog.Unclassified,
                    "", $"{e.EventId}");
    }

    // ---------- Utilitaires ----------

    private static AuthFinding Make(LogEntry e, string cause, string user, string code) => new()
    {
        Source = e, CauseId = cause, Stage = AuthCatalog.StageOf(cause), User = user, Code = code
    };

    private static string FirstCode(string msg) => HexCode.Match(msg) is { Success: true } m ? m.Value : "";

    private static uint Hex(string s) => uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static uint ParseCode(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : 0;
        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    /// <summary>Nom court d'un compte : DOMAINE\user et user@domaine donnent « user ».</summary>
    public static string ShortName(string user)
    {
        var s = user.Trim();
        int i = s.LastIndexOf('\\');
        if (i >= 0) s = s[(i + 1)..];
        int a = s.IndexOf('@');
        return a > 0 ? s[..a] : s;
    }
}
