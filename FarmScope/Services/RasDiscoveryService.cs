using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RASLogAggregator.Models;

namespace RASLogAggregator.Services;

/// <summary>
/// Interroge la ferme RAS via le module PowerShell RASAdmin (ex-PSAdmin) pour
/// énumérer Brokers, Gateways et Enrollment Servers.
///
/// On passe par un shell-out vers powershell.exe (Windows PowerShell 5.1) plutôt
/// que par le SDK .NET : c'est là que le module RASAdmin est enregistré, et ça
/// évite d'embarquer Microsoft.PowerShell.SDK (~50 Mo) dans l'exe.
///
/// Sécurité : le script statique est encodé en Base64 (-EncodedCommand) sans
/// fichier temporaire dans %TEMP% ni -ExecutionPolicy Bypass, et les identifiants
/// transitent exclusivement par stdin, hors de toute cmdlet, puis sont effacés de la mémoire.
///
/// IMPORTANT (multi-site) : la plupart des cmdlets Get-RAS* (Get-RASGateway,
/// Get-RASEnrollmentServer, Get-RASConnectionBroker…) acceptent un paramètre
/// -SiteId et, s'il est omis, ne renvoient QUE les objets du site de la
/// Licensing Server. On énumère donc explicitement tous les sites via Get-RASSite
/// et on interroge chaque rôle site par site.
/// </summary>
public class RasDiscoveryService
{
    private readonly TimeSpan _timeout;

    public RasDiscoveryService(AppConfig cfg) => _timeout = TimeSpan.FromSeconds(cfg.DiscoveryTimeoutSeconds);

    private static readonly string PowerShellExe = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        @"WindowsPowerShell\v1.0\powershell.exe");

    private const string Script = @"
$ErrorActionPreference = 'Stop'
$ProgressPreference    = 'SilentlyContinue'
[Console]::InputEncoding  = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# Ligne 1 : parametres (JSON). Ligne 2 : mot de passe, lu caractere par caractere.
# Il ne doit JAMAIS passer par une cmdlet (ConvertFrom-Json, ConvertTo-SecureString...) :
# la journalisation des modules PowerShell (evenement 4103) l'enregistrerait en clair.
$params = ConvertFrom-Json ([Console]::In.ReadLine())
$server = [string]$params.Server
$user   = [string]$params.User
$rdsh   = [bool]$params.IncludeRdsh
$sec    = New-Object System.Security.SecureString
while (($ch = [Console]::In.Read()) -gt 0 -and $ch -ne 10) { $sec.AppendChar([char]$ch) }
$ch = 0
$sec.MakeReadOnly()

# RAS 20+ : module RASAdmin. Antérieur : PSAdmin.
if (Get-Module -ListAvailable -Name RASAdmin) { Import-Module RASAdmin -ErrorAction Stop }
elseif (Get-Module -ListAvailable -Name PSAdmin) { Import-Module PSAdmin -ErrorAction Stop }
else { throw 'Module RAS PowerShell introuvable (RASAdmin / PSAdmin).' }

New-RASSession -Server $server -Username $user -Password $sec | Out-Null

$result = New-Object System.Collections.ArrayList
$diag   = New-Object System.Collections.ArrayList

function Add-Comp([string]$role, $objs) {
    foreach ($o in $objs) {
        $srv = $o.Server
        if (-not $srv) { $srv = $o.ServerName }
        if (-not $srv) { $srv = $o.FQDN }
        if (-not $srv) { $srv = $o.Name }
        if (-not $srv) {
            [void]$diag.Add(""$role : objet sans propriete Server/ServerName/FQDN/Name (Id=$($o.Id))"")
            continue
        }
        [void]$result.Add([pscustomobject]@{
            Role   = $role
            Server = [string]$srv
            Id     = $o.Id
            SiteId = $o.SiteId
        })
    }
}

# Essaie les cmdlets dans l'ordre (les noms changent selon la version de RAS). Seules celles
# qui existent sont appelees, et toutes les erreurs reelles sont remontees.
function Find-Comp([string]$role, [string[]]$cmdlets, $siteArgs, [string]$siteLabel) {
    $errs = @()
    foreach ($c in $cmdlets) {
        if (-not (Get-Command $c -ErrorAction SilentlyContinue)) { continue }
        try { Add-Comp $role @(& $c @siteArgs); return }
        catch { $errs += ""${c}: $($_.Exception.Message)"" }
    }
    if ($errs.Count -eq 0) { $errs = @('cmdlet indisponible dans cette version de RAS') }
    [void]$diag.Add(""$role/$siteLabel : $($errs -join ' | ')"")
}

# Une ligne JSON par site : en cas de delai depasse, les sites deja lus sont conserves.
function Send-Batch {
    [Console]::Out.WriteLine(([pscustomobject]@{
        Components  = @($result.ToArray())
        Diagnostics = @($diag.ToArray())
    } | ConvertTo-Json -Depth 4 -Compress))
    [Console]::Out.Flush()
    $result.Clear(); $diag.Clear()
}

try {
    # Enumeration des sites. Si Get-RASSite est indisponible (anciennes versions),
    # on retombe sur le site par defaut.
    try { $sites = @(Get-RASSite) }
    catch {
        [void]$diag.Add(""Get-RASSite: $($_.Exception.Message)"")
        $sites = @()
    }
    if ($sites.Count -eq 0) { $sites = @([pscustomobject]@{ Id = $null; Name = 'default' }) }

    foreach ($site in $sites) {
        $siteArgs = @{}
        if ($null -ne $site.Id) { $siteArgs['SiteId'] = $site.Id }
        $siteLabel = ""site $($site.Id) ($($site.Name))""

        Find-Comp 'Broker' @('Get-RASConnectionBroker', 'Get-RASBroker', 'Get-RASPA') $siteArgs $siteLabel
        Find-Comp 'Gateway' @('Get-RASGateway') $siteArgs $siteLabel
        Find-Comp 'EnrollmentServer' @('Get-RASEnrollmentServer', 'Get-RASEnrollmentServerStatus') $siteArgs $siteLabel
        if ($rdsh) { Find-Comp 'RDSHost' @('Get-RASRDSHost', 'Get-RASRDS') $siteArgs $siteLabel }
        Send-Batch
    }
}
finally {
    try { Remove-RASSession | Out-Null } catch { }
    $sec = $null
}
";

    private static readonly string EncodedScript =
        Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));

    public record RasDiscoveryResult(List<RasComponent> Components, List<string> Diagnostics);

    public async Task<RasDiscoveryResult> DiscoverAsync(
        string server, string user, SecureString password, bool includeRdsh = false,
        CancellationToken ct = default)
    {
        if (!InputValidation.IsValidServerName(server))
            throw new ArgumentException(Loc.T("err_invalid_server"), nameof(server));

        var psi = new ProcessStartInfo
        {
            FileName = PowerShellExe,
            Arguments = $"-NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy RemoteSigned -EncodedCommand {EncodedScript}",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);

        using var proc = new Process { StartInfo = psi };
        proc.Start();

        var lines = new List<string>();
        var stdoutTask = Task.Run(async () =>
        {
            while (await proc.StandardOutput.ReadLineAsync(cts.Token) is { } line)
                lock (lines) lines.Add(line);
        });
        var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);

        string stderr;
        try
        {
            byte[] payload = BuildPayload(server, user, includeRdsh, password);
            try
            {
                await proc.StandardInput.BaseStream.WriteAsync(payload, cts.Token);
                await proc.StandardInput.BaseStream.FlushAsync(cts.Token);
            }
            catch (IOException)
            {
                // PowerShell a quitté prématurément : stderr / ExitCode donneront la cause.
            }
            finally
            {
                CryptographicOperations.ZeroMemory(payload);
                try { proc.StandardInput.Close(); } catch (IOException) { }
            }

            await proc.WaitForExitAsync(cts.Token);
            await stdoutTask;
            stderr = await stderrTask;
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;

            var timeoutMsg = Loc.F("err_disc_timeout", (int)_timeout.TotalSeconds);
            RasDiscoveryResult partial;
            lock (lines) partial = ParseLines(lines);
            if (partial.Components.Count == 0) throw new TimeoutException(timeoutMsg);
            partial.Diagnostics.Insert(0, timeoutMsg + " " + Loc.T("disc_partial"));
            return partial;
        }

        if (proc.ExitCode != 0)
            throw new InvalidOperationException(
                $"Découverte RAS échouée (exit {proc.ExitCode}).\n{stderr.Trim()}");

        return ParseLines(lines);
    }

    /// <summary>Lit les lots JSON (un par site). Une ligne tronquée par l'arrêt du processus est ignorée.</summary>
    public static RasDiscoveryResult ParseLines(IEnumerable<string> lines)
    {
        var components = new List<RasComponent>();
        var diagnostics = new List<string>();
        var seen = new HashSet<(string Role, string Server)>(RoleServerComparer.Instance);

        foreach (var line in lines)
        {
            if (!line.TrimStart().StartsWith('{')) continue;
            try { ParseBatch(line, components, diagnostics, seen); }
            catch (JsonException ex) { diagnostics.Add(ex.Message); }
        }
        return new RasDiscoveryResult(components, diagnostics);
    }

    private static void ParseBatch(string json, List<RasComponent> components, List<string> diagnostics,
                                   HashSet<(string Role, string Server)> seen)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("Components", out var compsEl))
        {
            // ConvertTo-Json renvoie un objet seul (pas un tableau) si un seul élément.
            foreach (var el in EnumerateArrayOrSingle(compsEl))
            {
                var c = new RasComponent
                {
                    Role = GetStr(el, "Role"),
                    Server = GetStr(el, "Server").Trim()
                };
                if (el.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.Number)
                    c.Id = id.GetInt32();
                if (el.TryGetProperty("SiteId", out var sid) && sid.ValueKind == JsonValueKind.Number)
                    c.SiteId = sid.GetInt32();

                if (string.IsNullOrWhiteSpace(c.Server))
                    continue;

                if (!InputValidation.IsValidServerName(c.Server))
                {
                    diagnostics.Add($"{c.Role} : nom de serveur invalide ignoré ({c.Server})");
                    continue;
                }

                if (seen.Add((c.Role, c.Server)))
                    components.Add(c);
            }
        }

        if (root.TryGetProperty("Diagnostics", out var diagEl))
        {
            foreach (var el in EnumerateArrayOrSingle(diagEl))
                if (el.ValueKind == JsonValueKind.String)
                    diagnostics.Add(el.GetString() ?? "");
        }
    }

    private static IEnumerable<JsonElement> EnumerateArrayOrSingle(JsonElement el) =>
        el.ValueKind == JsonValueKind.Array ? el.EnumerateArray() : new[] { el };

    private static string GetStr(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    /// <summary>
    /// Ligne 1 : paramètres en JSON. Ligne 2 : mot de passe en UTF-8. Les tampons ont leur taille
    /// exacte, pour qu'aucune copie intermédiaire du mot de passe ne reste en mémoire.
    /// </summary>
    public static byte[] BuildPayload(string server, string user, bool includeRdsh, SecureString password)
    {
        byte[] head = JsonSerializer.SerializeToUtf8Bytes(
            new { Server = server, User = user, IncludeRdsh = includeRdsh });
        char[] chars = CopySecureStringToChars(password);
        try
        {
            var payload = new byte[head.Length + 1 + Encoding.UTF8.GetByteCount(chars) + 1];
            head.CopyTo(payload, 0);
            payload[head.Length] = (byte)'\n';
            Encoding.UTF8.GetBytes(chars, 0, chars.Length, payload, head.Length + 1);
            payload[^1] = (byte)'\n';
            return payload;
        }
        finally { Array.Clear(chars); }
    }

    private static char[] CopySecureStringToChars(SecureString s)
    {
        var chars = new char[s.Length];
        if (chars.Length == 0) return chars;

        IntPtr ptr = Marshal.SecureStringToGlobalAllocUnicode(s);
        try
        {
            Marshal.Copy(ptr, chars, 0, chars.Length);
            return chars;
        }
        finally
        {
            Marshal.ZeroFreeGlobalAllocUnicode(ptr);
        }
    }

    private sealed class RoleServerComparer : IEqualityComparer<(string Role, string Server)>
    {
        public static readonly RoleServerComparer Instance = new();

        public bool Equals((string Role, string Server) x, (string Role, string Server) y) =>
            string.Equals(x.Role, y.Role, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Server, y.Server, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Role, string Server) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Role),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Server));
    }
}
