![Description de l'image](../docs/farmscope.jpg)
# FarmScope

Outil .exe autonome (C# / WPF, .NET 10) pour **interroger une ferme Parallels RAS**,
découvrir ses composants via l'**API PowerShell RASAdmin**, puis **agréger les logs**
(`C:\ProgramData\Parallels\RASLogs\`) des Brokers, Gateways et Enrollment Servers
dans une fenêtre unique avec filtres, colorisation par sévérité, recherche, tail et export CSV.

## Fonctionnement

1. **Connexion** : tu saisis un Connection Broker (FQDN) + un compte admin RAS.
2. **Découverte** : l'outil lance `powershell.exe`, importe `RASAdmin` (ou `PSAdmin`),
   ouvre une session (`New-RASSession`) et énumère les composants
   (`Get-RASBroker` / `Get-RASGateway` / `Get-RASEnrollmentServer`).
3. **Lecture** : pour chaque composant, il lit les fichiers de log correspondants en
   UNC sur le partage admin `\\serveur\C$\ProgramData\Parallels\RASLogs\`
   (ouverture en `FileShare.ReadWrite`, donc lecture possible même fichier ouvert par le service).
4. **Agrégation** : tout est fusionné, trié par horodatage, et affiché dans un DataGrid filtrable.

## Prérequis

- **Windows** + **.NET 10 SDK** (`winget install Microsoft.DotNet.SDK.10`) pour compiler.
- Le **module PowerShell RAS** installé sur la machine qui exécute l'outil
  (présent avec la console RAS, ou via le package PowerShell RAS).
- Le compte qui lance l'outil doit avoir un **accès admin aux partages C$** des serveurs RAS
  (compte domaine admin local sur les cibles), ou bien coche « identifiants Windows différents ».

## Compilation

```powershell
cd FarmScope

# Build/run rapide en dev
dotnet run

# Exe autonome single-file (ne nécessite pas .NET installé sur la cible)
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

# Résultat : bin\Release\net10.0-windows\win-x64\publish\FarmScope.exe
#            + config.json (éditable à côté de l'exe)
```

Pour un exe plus léger qui suppose .NET 10 installé sur la cible :
`--self-contained false` (~quelques Mo au lieu de ~150 Mo).

## Points à vérifier / ajuster pour TON environnement

Tout est centralisé dans **`config.json`** (éditable sans recompiler) :

- **`TimestampRegex` / `TimestampFormats`** — le format exact des lignes de log RAS
  varie selon la version. Ouvre un `controller.log` réel, regarde le début d'une ligne,
  et ajuste la regex/les formats si les horodatages ne sont pas parsés
  (les entrées non parsées restent affichées, simplement non triées chronologiquement).
- **`RoleLogFiles`** — mapping rôle → fichiers (source : KB Parallels 125166).
  Ajoute/retire des fichiers selon ce qui t'intéresse.
- **`LogSubPath` / `AdminShare`** — si tes logs ou partages diffèrent.
- **`MaxLinesPerFile`** — nombre de dernières lignes lues par fichier (lecture par la fin
  pour ne pas tirer 200 Mo via SMB).

Côté découverte (`Services/RasDiscoveryService.cs`, script PowerShell intégré) :

- Si ta version utilise des **noms de cmdlets différents** (ex. `Get-RASPA` au lieu de
  `Get-RASBroker`, ou `Get-RASEnrollmentServerStatus`), les fallbacks sont déjà prévus,
  mais tu peux les compléter là.
- Si `New-RASSession` attend d'autres paramètres dans ton build, ajuste l'appel.

## Vue Authentification (SAML / Enrollment Server)

Regroupe les erreurs d'authentification par cause, avec l'action recommandée. Sources lues :

| Rôle | Logs RAS (`C$`) | Journaux Windows (RPC) |
|---|---|---|
| Broker, Gateway | fichiers habituels, lignes liées à l'authentification | — |
| Enrollment Server | `EnrollServer.log` | Security 4625, System (Kerberos), Application (enrôlement de certificats) |
| RDSH (facultatif) | `tsagent.log`, `CertLogonCredProv.log`, `rasksp.log`, `RasExt.log`, `LsassSCardMgr.log` | Security 4625, System (Kerberos), CAPI2/Operational |
| DC (facultatif) | — | Security 4768/4771 en échec, System KDC 19, 20, 21, 29, 39, 40, 41 |
| CA (facultatif) | — | Application (CertificationAuthority), Security 4888 |

- **DC et CA** : à déclarer dans `config.json` (`DomainControllers`, `CertificateAuthorities`).
  Seul le journal Windows est lu : un compte membre de *Event Log Readers* suffit, sans compte T0.
- **Compte NLA** : RAS ouvre la session avec ce compte et attend un échec. Renseigne son nom dans
  `NlaUsers` pour que ces échecs normaux soient masqués.
- **Prérequis réseau** : SMB 445 pour `C$`, RPC (135 + ports dynamiques) pour les journaux Windows.
- **Audit** : les événements 4625, 4768 et 4771 n'existent que si l'audit des échecs est activé.
  Le journal CAPI2/Operational est désactivé par défaut dans Windows.
- Une source non lue est toujours annoncée : une liste vide ne vaut que si tout a été lu.

## Sécurité

- Le script de découverte PowerShell est exécuté via le chemin absolu de `powershell.exe`
  avec `-EncodedCommand` (aucun fichier temporaire dans `%TEMP%`, pas de
  `-ExecutionPolicy Bypass`).
- Le mot de passe RAS transite par **`stdin`** et ne passe par aucune cmdlet : il n'apparaît ni en
  ligne de commande, ni en variable d'environnement, ni dans la journalisation des modules
  PowerShell (événement 4103). Les tampons mémoire sont ensuite effacés.
  La session `Remove-RASSession` est toujours fermée dans un bloc `finally`.
- Chaque périmètre (Brokers/Gateways, Enrollment Servers, DC/CA, RDSH) est lu avec le compte
  choisi : session Windows, **T1** ou **T2**. Si ce compte échoue, le serveur est signalé en
  erreur et n'est **jamais** relu avec un autre compte.
- Les mots de passe restent en `SecureString` et ne sont pas enregistrés ; seule l'affectation
  des comptes est mémorisée. Les partages sont montés via `WNetAddConnection2W` puis démontés.
  Une session déjà ouverte avec un autre compte (code `1219`) est signalée, pas contournée.
- Avec un compte T1/T2, les journaux Windows exigent **Kerberos** et `C$` refuse les adresses IP
  (`AllowNtlm` dans `config.json`). Windows peut encore replier `C$` sur NTLM avec un nom DNS :
  place les comptes T1/T2 dans **Protected Users** pour l'interdire.
- Validation stricte des noms de serveurs, noms de partages et chemins relatifs (anti-path
  traversal), timeout sur les expressions régulières (anti-ReDoS), plafond mémoire par
  fichier (`MaxBytesPerFile`), et protection contre l'injection de formules lors de l'export CSV.

## Pistes d'évolution

- Lecture des archives `.zip` de logs (rotation RAS) pour l'historique.
- Tail incrémental (offset par fichier) plutôt que relecture de la fin.
- Arbre Site → Serveur → Composant en panneau latéral.
- Récupération aussi des RDSH/Provider/Guest agents (déjà mappables dans `config.json`).
