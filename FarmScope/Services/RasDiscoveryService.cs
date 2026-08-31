using System.Diagnostics;
using System.IO;
using System.Security;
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
/// IMPORTANT (multi-site) : la plupart des cmdlets Get-RAS* (Get-RASGateway,
/// Get-RASEnrollmentServer, Get-RASConnectionBroker…) acceptent un paramètre
/// -SiteId et, s'il est omis, ne renvoient QUE les objets du site de la
/// Licensing Server. Dans une ferme multi-site (ex. Gateways hébergées dans un
/// site DMZ séparé), un appel sans -SiteId renvoie silencieusement une liste
/// vide pour ce rôle — ce n'est pas une erreur, juste un résultat incomplet.
/// On énumère donc explicitement tous les sites via Get-RASSite et on interroge
/// chaque rôle site par site.
/// </summary>
public class RasDiscoveryService
{
    // Le mot de passe et l'utilisateur transitent par variables d'environnement
    // (pas par la ligne de commande, donc invisibles dans la liste des process).
    private const string Script = @"
$ErrorActionPreference = 'Stop'
$server = $env:RAS_SERVER
$user   = $env:RAS_USER
$pass   = $env:RAS_PASS

# RAS 20+ : module RASAdmin. Antérieur : PSAdmin.
if (Get-Module -ListAvailable -Name RASAdmin) { Import-Module RASAdmin -ErrorAction Stop }
elseif (Get-Module -ListAvailable -Name PSAdmin) { Import-Module PSAdmin -ErrorAction Stop }
else { throw 'Module RAS PowerShell introuvable (RASAdmin / PSAdmin).' }

$sec = ConvertTo-SecureString $pass -AsPlainText -Force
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

# Enumération des sites. Si Get-RASSite est indisponible (anciennes versions),
# on retombe sur un site 'par defaut' (equivalent a l'ancien comportement).
try { $sites = @(Get-RASSite) }
catch {
    [void]$diag.Add(""Get-RASSite: $($_.Exception.Message)"")
    $sites = @([pscustomobject]@{ Id = $null; Name = 'default' })
}
if ($sites.Count -eq 0) { $sites = @([pscustomobject]@{ Id = $null; Name = 'default' }) }

foreach ($site in $sites) {
    $siteArgs = @{}
    if ($null -ne $site.Id) { $siteArgs['SiteId'] = $site.Id }
    $siteLabel = ""site $($site.Id) ($($site.Name))""

    # Connection Brokers (RAS 21+ : Get-RASConnectionBroker ; RAS 20 : Get-RASBroker ; antérieur : Get-RASPA)
    try { Add-Comp 'Broker' (Get-RASConnectionBroker @siteArgs) }
    catch {
        try { Add-Comp 'Broker' (Get-RASBroker @siteArgs) }
        catch {
            try { Add-Comp 'Broker' (Get-RASPA @siteArgs) }
            catch { [void]$diag.Add(""Broker/$siteLabel : $($_.Exception.Message)"") }
        }
    }

    # Secure Gateways
    try { Add-Comp 'Gateway' (Get-RASGateway @siteArgs) }
    catch { [void]$diag.Add(""Gateway/$siteLabel : $($_.Exception.Message)"") }

    # Enrollment Servers
    try { Add-Comp 'EnrollmentServer' (Get-RASEnrollmentServer @siteArgs) }
    catch {
        try { Add-Comp 'EnrollmentServer' (Get-RASEnrollmentServerStatus @siteArgs) }
        catch { [void]$diag.Add(""Enrollment/$siteLabel : $($_.Exception.Message)"") }
    }
}

try { Remove-RASSession | Out-Null } catch { }

[pscustomobject]@{
    Components  = $result
    Diagnostics = $diag
} | ConvertTo-Json -Depth 4 -Compress
";

    public record RasDiscoveryResult(List<RasComponent> Components, List<string> Diagnostics);

    public async Task<RasDiscoveryResult> DiscoverAsync(string server, string user, SecureString password)
    {
        var scriptPath = Path.Combine(Path.GetTempPath(), $"ras_discover_{Guid.NewGuid():N}.ps1");
        await File.WriteAllTextAsync(scriptPath, Script, new UTF8Encoding(false));

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["RAS_SERVER"] = server;
            psi.EnvironmentVariables["RAS_USER"] = user;
            psi.EnvironmentVariables["RAS_PASS"] = ToPlain(password);

            using var proc = new Process { StartInfo = psi };
            proc.Start();

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (proc.ExitCode != 0)
                throw new InvalidOperationException(
                    $"Découverte RAS échouée (exit {proc.ExitCode}).\n{stderr.Trim()}");

            return ParseJson(stdout);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }
    }

    private static RasDiscoveryResult ParseJson(string stdout)
    {
        var components = new List<RasComponent>();
        var diagnostics = new List<string>();

        stdout = stdout.Trim();
        if (string.IsNullOrEmpty(stdout)) return new RasDiscoveryResult(components, diagnostics);

        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;

        if (root.TryGetProperty("Components", out var compsEl))
        {
            // ConvertTo-Json renvoie un objet seul (pas un tableau) si un seul élément.
            foreach (var el in EnumerateArrayOrSingle(compsEl))
            {
                var c = new RasComponent
                {
                    Role = GetStr(el, "Role"),
                    Server = GetStr(el, "Server")
                };
                if (el.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.Number)
                    c.Id = id.GetInt32();
                if (el.TryGetProperty("SiteId", out var sid) && sid.ValueKind == JsonValueKind.Number)
                    c.SiteId = sid.GetInt32();

                if (!string.IsNullOrWhiteSpace(c.Server))
                    components.Add(c);
            }
        }

        if (root.TryGetProperty("Diagnostics", out var diagEl))
        {
            foreach (var el in EnumerateArrayOrSingle(diagEl))
                if (el.ValueKind == JsonValueKind.String)
                    diagnostics.Add(el.GetString() ?? "");
        }

        return new RasDiscoveryResult(components, diagnostics);
    }

    private static IEnumerable<JsonElement> EnumerateArrayOrSingle(JsonElement el) =>
        el.ValueKind == JsonValueKind.Array ? el.EnumerateArray() : new[] { el };

    private static string GetStr(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static string ToPlain(SecureString s)
    {
        var ptr = System.Runtime.InteropServices.Marshal.SecureStringToGlobalAllocUnicode(s);
        try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr) ?? ""; }
        finally { System.Runtime.InteropServices.Marshal.ZeroFreeGlobalAllocUnicode(ptr); }
    }
}
