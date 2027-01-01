using RASLogAggregator.Services;

namespace RASLogAggregator.Models;

/// <summary>Étape de la chaîne d'authentification SAML / Enrollment Server.</summary>
public enum AuthStage { Saml, Enrollment, Certificate, Logon, Unknown }

/// <summary>Une erreur d'authentification repérée dans un log RAS ou un journal Windows.</summary>
public class AuthFinding
{
    public required LogEntry Source { get; init; }
    public required string CauseId { get; init; }
    public required AuthStage Stage { get; init; }
    public string User { get; init; } = "";
    public string Code { get; init; } = "";

    /// <summary>Échec normal dans le fonctionnement de RAS (compte NLA).</summary>
    public bool Expected => CauseId == AuthCatalog.NlaExpected;

    public DateTime? Timestamp => Source.Timestamp;
    public string TimeDisplay => Source.TimeDisplay;
    public string Severity => Expected ? "DEBUG" : Source.Severity;
    public string Role => Source.Role;
    public string Server => Source.Server;
    public string LogFile => Source.LogFile;
    public string StageName => Loc.T("stage_" + Stage.ToString().ToLowerInvariant());
    public string Title => AuthCatalog.Title(CauseId);
    public string Advice => AuthCatalog.Advice(CauseId);
}

/// <summary>Regroupement des erreurs par cause, pour la synthèse.</summary>
public class AuthCause
{
    public required string CauseId { get; init; }
    public required int Count { get; init; }
    /// <summary>Comptes distincts ; 0 si les lignes ne nomment aucun compte.</summary>
    public required int Users { get; init; }
    public string UsersDisplay => Users == 0 ? "—" : Users.ToString();
    public required string StageName { get; init; }
    public required string Title { get; init; }
}
