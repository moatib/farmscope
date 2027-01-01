using System.Security;

namespace RASLogAggregator.Models;

/// <summary>Compte utilisé pour lire les logs d'un périmètre donné.</summary>
public enum CredSlot
{
    /// <summary>Session Windows qui a lancé FarmScope.</summary>
    Current,
    /// <summary>Compte d'administration Tier 1.</summary>
    T1,
    /// <summary>Compte d'administration Tier 2.</summary>
    T2
}

/// <summary>Périmètres auxquels un compte peut être affecté séparément.</summary>
public enum CredScope { Infrastructure, Enrollment, Directory, Rdsh }

/// <summary>Rôles reconnus par FarmScope (valeurs affichées et clés de config.json).</summary>
public static class Roles
{
    public const string Broker = "Broker";
    public const string Gateway = "Gateway";
    public const string Enrollment = "EnrollmentServer";
    public const string Rdsh = "RDSHost";
    public const string DomainController = "DomainController";
    public const string CertificateAuthority = "CertificateAuthority";

    public static CredScope ScopeOf(string role) => role switch
    {
        Enrollment => CredScope.Enrollment,
        Rdsh => CredScope.Rdsh,
        DomainController or CertificateAuthority => CredScope.Directory,
        _ => CredScope.Infrastructure
    };
}

/// <summary>Compte Windows ; le mot de passe ne quitte jamais un SecureString.</summary>
public sealed class AdminCredential : IDisposable
{
    public AdminCredential(string user, SecureString password)
    {
        User = user;
        Password = password;
    }

    public string User { get; }
    public SecureString Password { get; }

    /// <summary>Sépare DOMAINE\user. Un UPN (user@domaine) est conservé tel quel, sans domaine.</summary>
    public (string? Domain, string User) Split()
    {
        int i = User.IndexOf('\\');
        return i > 0 ? (User[..i], User[(i + 1)..]) : (null, User);
    }

    public void Dispose() => Password.Dispose();
}

/// <summary>
/// Affectation des comptes aux périmètres. Règle de sécurité : un compte n'est jamais
/// remplacé par un autre en cas d'échec, pour ne pas exposer un compte T1 sur un hôte T2.
/// </summary>
public sealed class CredentialPlan : IDisposable
{
    public AdminCredential? T1 { get; init; }
    public AdminCredential? T2 { get; init; }
    public Dictionary<CredScope, CredSlot> Map { get; init; } = new();

    public CredSlot SlotOf(CredScope scope) => Map.TryGetValue(scope, out var s) ? s : CredSlot.Current;

    public AdminCredential? Get(CredSlot slot) => slot switch
    {
        CredSlot.T1 => T1,
        CredSlot.T2 => T2,
        _ => null
    };

    /// <summary>
    /// Détermine le compte de chaque serveur. Windows n'accepte qu'un compte SMB par serveur :
    /// si un serveur cumule des rôles affectés à des comptes différents, l'ordre de CredScope
    /// l'emporte et le conflit est signalé via <paramref name="conflict"/>.
    /// </summary>
    public Dictionary<string, CredSlot> ResolveServers(IEnumerable<RasComponent> components,
                                                       Action<string, CredSlot>? conflict = null)
    {
        var result = new Dictionary<string, CredSlot>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in components.GroupBy(c => c.Server, StringComparer.OrdinalIgnoreCase))
        {
            var scopes = g.Select(c => Roles.ScopeOf(c.Role)).Distinct().OrderBy(s => s).ToList();
            var slot = SlotOf(scopes[0]);
            result[g.Key] = slot;
            if (scopes.Any(s => SlotOf(s) != slot)) conflict?.Invoke(g.Key, slot);
        }
        return result;
    }

    public void Dispose()
    {
        T1?.Dispose();
        T2?.Dispose();
    }
}
