![FarmScope](docs/farmscope.jpg)
# FarmScope

[![Latest release](https://img.shields.io/github/v/release/moatib/farmscope?label=latest%20release&style=flat-square)](https://github.com/moatib/farmscope/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/moatib/farmscope/total?label=downloads&style=flat-square)](https://github.com/moatib/farmscope/releases/latest)

**[🇬🇧 English](#-english) · [🇫🇷 Français](#-français)**

### 📥 [Download the latest version](https://github.com/moatib/farmscope/releases/latest) · [Télécharger la dernière version](https://github.com/moatib/farmscope/releases/latest)

---

## 🇬🇧 English

Lightweight Windows tool to **aggregate logs from every component of a Parallels RAS farm**
(Connection Brokers, Secure Gateways, Enrollment Servers) into a single window, with
filters, severity color-coding, search and CSV export.

> ⚠️ **Unofficial community project**, not affiliated with Parallels / Alludo in any way.
> "Parallels" and "RAS" are trademarks of their respective owners.

### 🔒 Security update: upgrade to 1.2.0

**Versions 1.0.0 to 1.1.1 are affected.** When PowerShell *module logging* is enabled (often set by
hardening GPOs), Windows could record the **RAS admin password in clear text** in the event log
(event 4103). Since 1.2.0, the password no longer goes through any cmdlet.

**What to do:**

1. Install [version 1.2.0 or later](https://github.com/moatib/farmscope/releases/latest) and delete the older copies.
2. On every machine where an older version was used, run as administrator:

```powershell
Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-PowerShell/Operational';Id=4103} |
  Where-Object Message -match 'ConvertTo-SecureString' | Select-Object TimeCreated, UserId
```

3. If a result matches a FarmScope run, **change the RAS admin password**. Check your SIEM too if it collects these logs.

Version 1.2.0 also moves from .NET 8, out of support since November 10, 2026, to **.NET 10 LTS**. It restricts
system DLL loading to System32, requires Kerberos to read event logs with a T1/T2 account, and
neutralises formulas in CSV exports.
Details in [FarmScope/README.md](FarmScope/README.md#sécurité) (in French).

### Features

- Automatic discovery of farm components via the **RAS PowerShell API** (`RASAdmin`/`PSAdmin`).
- Reads logs locally or over remote servers' **admin C$ shares**.
- Aggregated, timestamp-sorted view with **Error/Warn color-coding** and a multi-line detail pane.
- Filters by **severity, role, server and file** (e.g. every `controller.log` in the farm), plus full-text search.
- **Authentication view**: SAML / Enrollment Server errors grouped by cause with the recommended action, from RAS logs and Windows event logs.
- Optional **RDSH** collection, with separate **T1 / T2 admin accounts** per scope.
- Parses the RAS log format (`[I …] dd-MM-yy HH:MM:SS - message`), with encoding auto-detection (UTF-8/UTF-16).
- Toggleable **dark / light theme** (preference remembered) and **FR / EN / DE** UI (defaults to the detected Windows language).
- Fully **configurable without recompiling**, via `config.json`.

### Download

👉 **[Latest version](https://github.com/moatib/farmscope/releases/latest)** — or browse the full history on the [Releases](../../releases) page. Two variants:

- **self-contained**: standalone exe, no .NET installation required (larger download).
- **framework-dependent**: lightweight, requires the **.NET 10 Desktop Runtime**:
  `winget install Microsoft.DotNet.DesktopRuntime.10`

Verify integrity with the `.sha256` file shipped alongside each archive.

### Usage

1. Launch the exe (on a RAS server, or an admin workstation with access to the C$ shares).
2. Enter a Connection Broker (FQDN) + a RAS admin account.
3. Components are discovered and their logs aggregated automatically.

The RAS PowerShell module must be present on the machine running the tool
(installed together with the RAS console).

### Configuration (`config.json`)

Editable next to the exe, no recompile needed: role→files mapping, parsing regex,
encoding, `ForceLocal` (read everything locally for a single-server test), `ExtraLocalNames`.
Details in [FarmScope/README.md](FarmScope/README.md).

### Building from source

Prerequisite: **.NET 10 SDK** (`winget install Microsoft.DotNet.SDK.10`).

```powershell
cd FarmScope
dotnet run                      # run in dev
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

### Contributing

PRs are welcome. CI builds every PR. To publish a signed release,
see [RELEASING.md](RELEASING.md).

### Credits

Built by **Mathieu PREBIN** — [LinkedIn](https://www.linkedin.com/in/mathieu-prebin-2a62957a).

Designed and built with the assistance of **[Claude Fable 5](https://www.anthropic.com)** (Anthropic),
from architecture to UI design.

### License

[MIT](LICENSE).

---

## 🇫🇷 Français

Outil Windows léger pour **agréger les logs de tous les composants d'une ferme Parallels RAS**
(Connection Brokers, Secure Gateways, Enrollment Servers) dans une seule fenêtre, avec
filtres, colorisation par sévérité, recherche et export CSV.

> ⚠️ Projet **communautaire non officiel**, sans aucun lien avec Parallels / Alludo.
> « Parallels » et « RAS » sont des marques de leurs détenteurs respectifs.

### 🔒 Mise à jour de sécurité : passer en 1.2.0

**Les versions 1.0.0 à 1.1.1 sont concernées.** Quand la *journalisation des modules* PowerShell est activée
(souvent par une GPO de durcissement), Windows pouvait enregistrer le **mot de passe admin RAS en clair**
dans le journal d'événements (événement 4103). Depuis la 1.2.0, le mot de passe ne passe plus par aucune cmdlet.

**À faire :**

1. Installer la [version 1.2.0 ou ultérieure](https://github.com/moatib/farmscope/releases/latest) et supprimer les anciennes copies.
2. Sur chaque poste où une ancienne version a été utilisée, lancer en administrateur :

```powershell
Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-PowerShell/Operational';Id=4103} |
  Where-Object Message -match 'ConvertTo-SecureString' | Select-Object TimeCreated, UserId
```

3. Si un résultat correspond à une utilisation de FarmScope, **changer le mot de passe admin RAS**. Vérifier aussi le SIEM s'il collecte ces journaux.

La version 1.2.0 passe aussi de .NET 8, hors support depuis le 10 novembre 2026, à **.NET 10 LTS**. Elle limite le
chargement des DLL système à System32, impose Kerberos pour lire les journaux Windows avec un compte T1/T2,
et neutralise les formules dans les exports CSV.
Détails dans [FarmScope/README.md](FarmScope/README.md#sécurité).

### Fonctionnalités

- Découverte automatique des composants de la ferme via l'**API PowerShell RAS** (`RASAdmin`/`PSAdmin`).
- Lecture des logs en local ou sur les **partages admin C$** des serveurs distants.
- Vue agrégée triée par horodatage, **colorisation** Error/Warn, panneau de détail multi-lignes.
- Filtres par **sévérité, rôle, serveur et fichier** (ex. tous les `controller.log` de la ferme) + recherche plein texte.
- **Vue Authentification** : erreurs SAML / Enrollment Server regroupées par cause, avec l'action recommandée, à partir des logs RAS et des journaux Windows.
- Collecte **RDSH** facultative, avec des **comptes admin T1 / T2** distincts par périmètre.
- Parsing du format de log RAS (`[I …] dd-MM-yy HH:MM:SS - message`), détection d'encodage (UTF-8/UTF-16).
- **Thème sombre / clair** commutable (préférence mémorisée) et interface **FR / EN / DE** (langue Windows détectée par défaut).
- Tout est **configurable** sans recompiler via `config.json`.

### Téléchargement

👉 **[Dernière version](https://github.com/moatib/farmscope/releases/latest)** — ou parcourir tout l'historique sur la page [Releases](../../releases). Deux variantes :

- **self-contained** : exe autonome, ne nécessite pas .NET installé (plus volumineux).
- **framework-dependent** : léger, nécessite le **.NET 10 Desktop Runtime** :
  `winget install Microsoft.DotNet.DesktopRuntime.10`

Vérifie l'intégrité avec le fichier `.sha256` fourni à côté de chaque archive.

### Utilisation

1. Lancer l'exe (sur un serveur RAS, ou un poste d'admin ayant accès aux partages C$).
2. Renseigner un Connection Broker (FQDN) + un compte admin RAS.
3. Les composants sont découverts et leurs logs agrégés automatiquement.

Le module PowerShell RAS doit être présent sur la machine qui exécute l'outil
(installé avec la console RAS).

### Configuration (`config.json`)

Éditable à côté de l'exe, sans recompiler : mapping rôle→fichiers, regex de parsing,
encodage, `ForceLocal` (tout lire en local pour un test mono-serveur), `ExtraLocalNames`.
Détails dans [FarmScope/README.md](FarmScope/README.md).

### Compiler depuis les sources

Prérequis : **.NET 10 SDK** (`winget install Microsoft.DotNet.SDK.10`).

```powershell
cd FarmScope
dotnet run                      # lancer en dev
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

### Contribuer

Les PR sont bienvenues. La CI build chaque PR. Pour publier une release signée,
voir [RELEASING.md](RELEASING.md).

### Crédits

Développé par **Mathieu PREBIN** — [LinkedIn](https://www.linkedin.com/in/mathieu-prebin-2a62957a).

Conçu et développé avec l'assistance de **[Claude Fable 5](https://www.anthropic.com)** (Anthropic),
de l'architecture au design de l'interface.

### Licence

[MIT](LICENSE).
