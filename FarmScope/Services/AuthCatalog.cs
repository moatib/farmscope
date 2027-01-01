using RASLogAggregator.Models;

namespace RASLogAggregator.Services;

/// <summary>
/// Base de connaissances des erreurs d'authentification : cause et action recommandée, FR/EN/DE.
/// Sources : guide admin RAS 21 (messages SAML), KB Parallels 124813 / 125310 / 131111,
/// codes Windows (ntstatus.h, winerror.h), RFC 4120 / 4556, KB Microsoft 5014754.
/// </summary>
public static class AuthCatalog
{
    public const string NlaExpected = "nla_expected";
    public const string Unclassified = "unclassified";

    private sealed record Entry(AuthStage Stage, string[] Title, string[] Advice);

    private static Entry E(AuthStage s, string tf, string te, string td, string af, string ae, string ad) =>
        new(s, new[] { tf, te, td }, new[] { af, ae, ad });

    private static readonly Dictionary<string, Entry> Items = new()
    {
        // ---- SAML / IdP ----
        ["saml_idp_missing"] = E(AuthStage.Saml,
            "Paramètres de l'IdP SAML introuvables", "SAML IdP settings not found", "SAML-IdP-Einstellungen nicht gefunden",
            "Vérifie l'import des métadonnées de l'IdP dans la console RAS.",
            "Check that the IdP metadata was imported correctly in the RAS console.",
            "Import der IdP-Metadaten in der RAS-Konsole prüfen."),
        ["saml_idp_cert"] = E(AuthStage.Saml,
            "Réponse SAML non validée : certificat de l'IdP", "SAML response not validated: IdP certificate", "SAML-Antwort nicht validiert: IdP-Zertifikat",
            "Vérifie que le certificat de signature actuel de l'IdP est présent dans les paramètres IdP de RAS (renouvellement récent ?).",
            "Check that the IdP's current signing certificate is in the RAS IdP settings (recently renewed?).",
            "Prüfen, ob das aktuelle Signaturzertifikat des IdP in den RAS-IdP-Einstellungen hinterlegt ist (kürzlich erneuert?)."),
        ["saml_sp_cert"] = E(AuthStage.Saml,
            "Assertion SAML impossible à déchiffrer", "SAML assertion could not be decrypted", "SAML-Assertion nicht entschlüsselbar",
            "Vérifie que le certificat SP de RAS est bien celui configuré côté IdP.",
            "Check that the RAS SP certificate is the one configured on the IdP.",
            "Prüfen, ob das SP-Zertifikat von RAS beim IdP konfiguriert ist."),
        ["saml_not_encrypted"] = E(AuthStage.Saml,
            "Assertion SAML non chiffrée", "SAML assertion not encrypted", "SAML-Assertion nicht verschlüsselt",
            "Active le chiffrement de l'assertion côté IdP (recommandé), ou autorise les assertions non chiffrées dans les paramètres IdP de RAS.",
            "Enable assertion encryption on the IdP (recommended), or allow unencrypted assertions in the RAS IdP settings.",
            "Assertion-Verschlüsselung beim IdP aktivieren (empfohlen) oder unverschlüsselte Assertions in RAS erlauben."),
        ["saml_parse"] = E(AuthStage.Saml,
            "Assertion SAML illisible ou vide", "SAML assertion unreadable or empty", "SAML-Assertion unlesbar oder leer",
            "Compare l'Entity ID entre IdP et RAS, puis l'heure de la Gateway (un décalage rend l'assertion expirée ou pas encore valide).",
            "Compare the Entity ID on the IdP and in RAS, then the Gateway clock (skew makes the assertion expired or not yet valid).",
            "Entity ID bei IdP und RAS vergleichen, danach die Uhrzeit des Gateways prüfen (Zeitversatz macht die Assertion ungültig)."),
        ["saml_theme"] = E(AuthStage.Saml,
            "Thème non associé à l'IdP SAML", "Theme not assigned to the SAML IdP", "Theme nicht dem SAML-IdP zugeordnet",
            "Vérifie le thème affecté dans les propriétés de l'IdP.",
            "Check the theme assigned in the IdP properties.",
            "Zugewiesenes Theme in den IdP-Eigenschaften prüfen."),
        ["saml_user_match"] = E(AuthStage.Saml,
            "Utilisateur AD introuvable à partir de l'assertion", "No AD user matches the assertion", "Kein AD-Benutzer passend zur Assertion",
            "Compare l'attribut envoyé par l'IdP (UPN, mail, SID…) avec l'onglet Attributs de l'IdP dans RAS et le compte AD.",
            "Compare the attribute sent by the IdP (UPN, mail, SID…) with the IdP Attributes tab in RAS and the AD account.",
            "Vom IdP gesendetes Attribut (UPN, Mail, SID…) mit den Attributen in RAS und dem AD-Konto vergleichen."),

        // ---- Enrollment Server / PKI ----
        ["es_none"] = E(AuthStage.Enrollment,
            "Aucun Enrollment Server disponible", "No Enrollment Server available", "Kein Enrollment Server verfügbar",
            "Vérifie l'état de l'Enrollment Server dans la console, son service, et le flux réseau depuis le Broker.",
            "Check the Enrollment Server status in the console, its service, and network access from the Broker.",
            "Status und Dienst des Enrollment Servers sowie die Netzwerkverbindung vom Broker prüfen."),
        ["es_no_nla"] = E(AuthStage.Enrollment,
            "Compte NLA non configuré", "NLA user not configured", "NLA-Benutzer nicht konfiguriert",
            "Renseigne le compte NLA dans RAS (format samAccountName@NetBIOS), puis lance « Validate AD integration ».",
            "Enter the NLA user in RAS (samAccountName@NetBIOS format), then run \"Validate AD integration\".",
            "NLA-Benutzer in RAS eintragen (Format samAccountName@NetBIOS), danach \"Validate AD integration\" ausführen."),
        ["es_unregistered"] = E(AuthStage.Enrollment,
            "Enrollment Server pas encore enregistré dans la ferme", "Enrollment Server not registered in the farm yet", "Enrollment Server noch nicht in der Farm registriert",
            "Normal au tout premier démarrage. Si le message revient, réimporte la clé d'enregistrement et vérifie le serveur dans la console.",
            "Normal on the very first start. If it recurs, re-import the registration key and verify the server in the console.",
            "Beim ersten Start normal. Bei Wiederholung Registrierungsschlüssel erneut importieren und Server in der Konsole prüfen."),
        ["ea_revoked"] = E(AuthStage.Enrollment,
            "Enrôlement refusé : certificat révoqué", "Enrollment failed: certificate revoked", "Registrierung fehlgeschlagen: Zertifikat widerrufen",
            "Cause connue (KB 125310) : certificat de l'agent d'enrôlement révoqué. Supprime-le du magasin de ce compte, réémets un PrlsEnrollmentAgent, redémarre le service RAS Enrollment Agent.",
            "Known cause (KB 125310): the enrollment agent's certificate was revoked. Delete it from that account's store, issue a new PrlsEnrollmentAgent, restart the RAS Enrollment Agent service.",
            "Bekannte Ursache (KB 125310): Zertifikat des Enrollment-Agents widerrufen. Löschen, neues PrlsEnrollmentAgent ausstellen, Dienst RAS Enrollment Agent neu starten."),
        ["ea_signature"] = E(AuthStage.Enrollment,
            "Signature de l'agent d'enrôlement refusée par la CA", "Enrollment agent signature rejected by the CA", "Signatur des Enrollment-Agents von der CA abgelehnt",
            "Vérifie la validité du certificat PrlsEnrollmentAgent, et la stratégie de signature du modèle PrlsSmartcardLogon.",
            "Check the PrlsEnrollmentAgent certificate validity and the issuance signature policy of the PrlsSmartcardLogon template.",
            "Gültigkeit des PrlsEnrollmentAgent-Zertifikats und Signaturrichtlinie der Vorlage PrlsSmartcardLogon prüfen."),
        ["ca_unreachable"] = E(AuthStage.Enrollment,
            "Autorité de certification injoignable", "Certification authority unreachable", "Zertifizierungsstelle nicht erreichbar",
            "Depuis l'Enrollment Server : certutil -config - -ping. Vérifie le service certsvc, RPC (135 + ports dynamiques) et la chaîne serveur\\NomCA.",
            "From the Enrollment Server: certutil -config - -ping. Check certsvc, RPC (135 + dynamic ports) and the server\\CAName string.",
            "Vom Enrollment Server: certutil -config - -ping. certsvc, RPC (135 + dynamische Ports) und Server\\CA-Name prüfen."),
        ["ca_template"] = E(AuthStage.Enrollment,
            "Modèle de certificat non publié sur la CA", "Certificate template not published on the CA", "Zertifikatvorlage nicht auf der CA veröffentlicht",
            "Publie PrlsEnrollmentAgent et PrlsSmartcardLogon sur la CA. Les noms doivent être exacts.",
            "Publish PrlsEnrollmentAgent and PrlsSmartcardLogon on the CA. Names must match exactly.",
            "PrlsEnrollmentAgent und PrlsSmartcardLogon auf der CA veröffentlichen. Namen müssen exakt stimmen."),
        ["ca_denied"] = E(AuthStage.Enrollment,
            "Droit d'enrôlement refusé", "Enrollment permission denied", "Registrierungsberechtigung verweigert",
            "Donne le droit Enroll au compte d'enrôlement sur les deux modèles, et vérifie les restrictions d'agents d'enrôlement de la CA.",
            "Grant Enroll on both templates to the enrollment account, and check the CA's enrollment agent restrictions.",
            "Dem Registrierungskonto das Recht Enroll auf beiden Vorlagen geben und Agent-Einschränkungen der CA prüfen."),
        ["ca_subject"] = E(AuthStage.Enrollment,
            "Attribut AD manquant pour émettre le certificat", "AD attribute missing to issue the certificate", "AD-Attribut für die Zertifikatausstellung fehlt",
            "Vérifie l'UPN et le mail du compte AD, ou retire l'e-mail des exigences du modèle PrlsSmartcardLogon.",
            "Check the AD account's UPN and mail, or remove e-mail from the PrlsSmartcardLogon template requirements.",
            "UPN und Mail des AD-Kontos prüfen oder E-Mail aus den Anforderungen der Vorlage PrlsSmartcardLogon entfernen."),
        ["enroll_failed"] = E(AuthStage.Enrollment,
            "Échec d'enrôlement du certificat utilisateur", "User certificate enrollment failed", "Registrierung des Benutzerzertifikats fehlgeschlagen",
            "Regarde la demande correspondante dans « Failed Requests » sur la CA.",
            "Look up the matching request under \"Failed Requests\" on the CA.",
            "Zugehörige Anforderung unter \"Failed Requests\" auf der CA prüfen."),

        // ---- Validation du certificat ----
        ["cert_revoked"] = E(AuthStage.Certificate,
            "Certificat révoqué", "Certificate revoked", "Zertifikat widerrufen",
            "Vérifie les certificats révoqués sur la CA, puis fais réémettre le certificat concerné.",
            "Check revoked certificates on the CA, then have the certificate reissued.",
            "Widerrufene Zertifikate auf der CA prüfen und Zertifikat neu ausstellen."),
        ["cert_crl"] = E(AuthStage.Certificate,
            "Révocation non vérifiable (CRL)", "Revocation could not be checked (CRL)", "Sperrprüfung nicht möglich (CRL)",
            "Vérifie que la CRL est à jour et que son point de distribution est joignable depuis le DC et le RDSH.",
            "Check that the CRL is current and its distribution point is reachable from the DC and the RDSH.",
            "Prüfen, ob die CRL aktuell und der Verteilungspunkt von DC und RDSH erreichbar ist."),
        ["cert_untrusted"] = E(AuthStage.Certificate,
            "Chaîne de certificats non approuvée", "Certificate chain not trusted", "Zertifikatkette nicht vertrauenswürdig",
            "Installe la racine et l'intermédiaire sur le RDSH et le DC, et publie la CA émettrice dans NTAuth (certutil -dspublish -f ca.cer NTAuthCA).",
            "Install the root and intermediate CAs on the RDSH and DC, and publish the issuing CA to NTAuth (certutil -dspublish -f ca.cer NTAuthCA).",
            "Stamm- und Zwischen-CA auf RDSH und DC installieren und ausstellende CA in NTAuth veröffentlichen (certutil -dspublish -f ca.cer NTAuthCA)."),
        ["cert_expired"] = E(AuthStage.Certificate,
            "Certificat expiré ou pas encore valide", "Certificate expired or not yet valid", "Zertifikat abgelaufen oder noch nicht gültig",
            "Contrôle les dates (agent d'enrôlement, utilisateur, DC, CA) et la synchronisation horaire.",
            "Check the dates (enrollment agent, user, DC, CA) and time synchronisation.",
            "Gültigkeitsdaten (Enrollment-Agent, Benutzer, DC, CA) und Zeitsynchronisation prüfen."),
        ["cert_dc"] = E(AuthStage.Certificate,
            "Certificat du contrôleur de domaine absent ou invalide", "Domain controller certificate missing or invalid", "Domänencontroller-Zertifikat fehlt oder ungültig",
            "Enrôle un certificat Kerberos Authentication ou Domain Controller Authentication sur chaque DC, puis certutil -dcinfo verify.",
            "Enroll a Kerberos Authentication or Domain Controller Authentication certificate on every DC, then certutil -dcinfo verify.",
            "Auf jedem DC ein Zertifikat Kerberos Authentication oder Domain Controller Authentication registrieren, dann certutil -dcinfo verify."),
        ["cert_mapping"] = E(AuthStage.Certificate,
            "Certificat non rattaché au compte AD (mappage fort)", "Certificate not mapped to the AD account (strong mapping)", "Zertifikat nicht dem AD-Konto zugeordnet (starke Zuordnung)",
            "KB5014754 : le certificat doit contenir l'extension SID, ou le compte un altSecurityIdentities fort. Mets la CA à jour et fais réémettre le certificat.",
            "KB5014754: the certificate needs the SID extension, or the account a strong altSecurityIdentities. Update the CA and reissue the certificate.",
            "KB5014754: Zertifikat braucht die SID-Erweiterung oder das Konto ein starkes altSecurityIdentities. CA aktualisieren und Zertifikat neu ausstellen."),
        ["cert_rejected"] = E(AuthStage.Certificate,
            "Certificat utilisateur rejeté par le contrôleur de domaine", "User certificate rejected by the domain controller", "Benutzerzertifikat vom Domänencontroller abgelehnt",
            "Ouvre l'événement sur le DC pour lire l'état de la chaîne : CA absente de NTAuth, CRL ou EKU Smart Card Logon.",
            "Open the event on the DC to read the chain status: CA missing from NTAuth, CRL, or Smart Card Logon EKU.",
            "Ereignis auf dem DC öffnen und Kettenstatus lesen: CA fehlt in NTAuth, CRL oder EKU Smart Card Logon."),
        ["card_subsystem"] = E(AuthStage.Certificate,
            "Carte à puce virtuelle RAS en erreur", "RAS virtual smart card error", "Fehler der virtuellen RAS-Smartcard",
            "Désactive la redirection des cartes à puce côté client (KB 131111), puis consulte rasksp.log et CertLogonCredProv.log sur le RDSH.",
            "Disable smart card redirection on the client (KB 131111), then check rasksp.log and CertLogonCredProv.log on the RDSH.",
            "Smartcard-Umleitung am Client deaktivieren (KB 131111), danach rasksp.log und CertLogonCredProv.log auf dem RDSH prüfen."),

        // ---- Ouverture de session ----
        ["time_skew"] = E(AuthStage.Logon,
            "Décalage horaire", "Clock skew", "Zeitversatz",
            "Synchronise l'heure entre RDSH, Enrollment Server et DC (5 min maximum par défaut pour Kerberos).",
            "Synchronise time between RDSH, Enrollment Server and DC (Kerberos default limit: 5 minutes).",
            "Zeit zwischen RDSH, Enrollment Server und DC synchronisieren (Kerberos-Standard: max. 5 Minuten)."),
        ["account_blocked"] = E(AuthStage.Logon,
            "Compte verrouillé, désactivé ou expiré", "Account locked, disabled or expired", "Konto gesperrt, deaktiviert oder abgelaufen",
            "Vérifie l'état du compte dans l'AD. S'il s'agit du compte NLA ou d'enrôlement, tous les utilisateurs SAML sont touchés.",
            "Check the account state in AD. If it is the NLA or enrollment account, every SAML user is affected.",
            "Kontostatus im AD prüfen. Beim NLA- oder Registrierungskonto sind alle SAML-Benutzer betroffen."),
        ["password_expired"] = E(AuthStage.Logon,
            "Mot de passe expiré ou à changer", "Password expired or must change", "Kennwort abgelaufen oder zu ändern",
            "Renouvelle le mot de passe. Pour un compte de service, mets-le aussi à jour dans la console RAS.",
            "Renew the password. For a service account, also update it in the RAS console.",
            "Kennwort erneuern. Bei Dienstkonten auch in der RAS-Konsole aktualisieren."),
        ["bad_password"] = E(AuthStage.Logon,
            "Mot de passe incorrect", "Wrong password", "Falsches Kennwort",
            "En SAML l'utilisateur ne saisit pas de mot de passe : vérifie d'abord les comptes NLA et d'enrôlement dans RAS.",
            "With SAML the user types no password: first check the NLA and enrollment accounts in RAS.",
            "Bei SAML gibt der Benutzer kein Kennwort ein: zuerst NLA- und Registrierungskonto in RAS prüfen."),
        ["unknown_user"] = E(AuthStage.Logon,
            "Compte inconnu", "Unknown account", "Unbekanntes Konto",
            "Vérifie le nom, l'UPN et le domaine du compte.",
            "Check the account's name, UPN and domain.",
            "Name, UPN und Domäne des Kontos prüfen."),
        ["logon_right"] = E(AuthStage.Logon,
            "Droit d'ouverture de session manquant", "Logon right not granted", "Anmelderecht nicht erteilt",
            "RDSH : groupe Remote Desktop Users et GPO. Enrollment Server : « Allow log on locally » pour les comptes NLA et d'enrôlement.",
            "RDSH: Remote Desktop Users group and GPO. Enrollment Server: \"Allow log on locally\" for the NLA and enrollment accounts.",
            "RDSH: Gruppe Remote Desktop Users und GPO. Enrollment Server: \"Allow log on locally\" für NLA- und Registrierungskonto."),
        ["logon_restricted"] = E(AuthStage.Logon,
            "Restriction sur le compte", "Account restriction", "Kontoeinschränkung",
            "Vérifie les horaires, les postes autorisés, les silos ou stratégies d'authentification et Protected Users.",
            "Check logon hours, allowed workstations, authentication policies/silos and Protected Users.",
            "Anmeldezeiten, erlaubte Arbeitsstationen, Authentifizierungsrichtlinien/-silos und Protected Users prüfen."),
        ["no_dc"] = E(AuthStage.Logon,
            "Aucun contrôleur de domaine joignable", "No domain controller reachable", "Kein Domänencontroller erreichbar",
            "Vérifie le DNS, le site AD et les flux vers les DC depuis le serveur concerné.",
            "Check DNS, AD site and access to the DCs from that server.",
            "DNS, AD-Standort und Verbindung zu den DCs von diesem Server prüfen."),
        ["logon_failed"] = E(AuthStage.Logon,
            "Ouverture de session refusée", "Logon failed", "Anmeldung fehlgeschlagen",
            "Cause non précisée par Windows : croise avec l'événement 4768/4771 du DC à la même heure.",
            "Windows gives no cause: match it with the DC's 4768/4771 event at the same time.",
            "Windows nennt keine Ursache: mit Ereignis 4768/4771 des DC zur gleichen Zeit abgleichen."),
        [NlaExpected] = E(AuthStage.Logon,
            "Échec normal du compte NLA", "Expected NLA user failure", "Erwarteter Fehler des NLA-Benutzers",
            "Rien à faire : RAS ouvre la session avec ce compte, reçoit l'échec, puis présente la carte à puce virtuelle (KB 124813).",
            "Nothing to do: RAS opens the session with this account, receives the failure, then presents the virtual smart card (KB 124813).",
            "Nichts zu tun: RAS öffnet die Sitzung mit diesem Konto, erhält den Fehler und präsentiert dann die virtuelle Smartcard (KB 124813)."),

        [Unclassified] = E(AuthStage.Unknown,
            "Erreur non classée", "Unclassified error", "Nicht klassifizierter Fehler",
            "Cause non reconnue par FarmScope : lis le message brut et les lignes voisines dans l'onglet Logs.",
            "FarmScope does not recognise this cause: read the raw message and nearby lines in the Logs tab.",
            "FarmScope kennt diese Ursache nicht: Rohmeldung und benachbarte Zeilen im Tab Logs lesen.")
    };

    private static int Lang => Loc.Lang switch { "fr" => 0, "de" => 2, _ => 1 };

    public static IEnumerable<string> Ids => Items.Keys;
    public static AuthStage StageOf(string id) => Items.TryGetValue(id, out var e) ? e.Stage : AuthStage.Unknown;
    public static string Title(string id) => Items.TryGetValue(id, out var e) ? e.Title[Lang] : id;
    public static string Advice(string id) => Items.TryGetValue(id, out var e) ? e.Advice[Lang] : "";

    /// <summary>Codes NTSTATUS et HRESULT → cause.</summary>
    public static readonly IReadOnlyDictionary<uint, string> WindowsCodes = new Dictionary<uint, string>
    {
        // CryptoAPI
        [0x80092010] = "cert_revoked", [0x800B010C] = "cert_revoked",
        [0x80092012] = "cert_crl", [0x80092013] = "cert_crl", [0x800B010E] = "cert_crl",
        [0x800B0109] = "cert_untrusted", [0x800B010A] = "cert_untrusted", [0x800B0112] = "cert_untrusted",
        [0x800B0101] = "cert_expired",
        // Services de certificats
        [0x80094800] = "ca_template", [0x80094801] = "ca_template",
        [0x80094012] = "ca_denied", [0x80094011] = "ca_denied", [0x80094009] = "ca_denied", [0x80070005] = "ca_denied",
        [0x80094809] = "ea_signature", [0x8009480A] = "ea_signature", [0x8009480B] = "ea_signature",
        [0x80094001] = "ca_subject", [0x80094803] = "ca_subject", [0x8009480D] = "ca_subject",
        [0x8009480F] = "ca_subject", [0x80094812] = "ca_subject",
        [0x800706BA] = "ca_unreachable", [0x800706BE] = "ca_unreachable", [0x80070722] = "ca_unreachable",
        // NTSTATUS
        [0xC000006A] = "bad_password", [0xC0000064] = "unknown_user",
        [0xC0000234] = "account_blocked", [0xC0000072] = "account_blocked", [0xC0000193] = "account_blocked",
        [0xC0000071] = "password_expired", [0xC0000224] = "password_expired",
        [0xC000015B] = "logon_right",
        [0xC000006E] = "logon_restricted", [0xC000006F] = "logon_restricted", [0xC0000070] = "logon_restricted",
        [0xC0000413] = "logon_restricted",
        [0xC0000133] = "time_skew", [0xC000005E] = "no_dc",
        [0xC00000BB] = "cert_dc", [0xC0000320] = "cert_dc", [0xC000040E] = "cert_dc", [0xC000040F] = "cert_dc",
        [0xC0000380] = "card_subsystem", [0xC0000321] = "card_subsystem",
        [0xC0000389] = "cert_revoked", [0xC000038A] = "cert_untrusted", [0xC000038B] = "cert_crl",
        [0xC000038C] = "cert_rejected", [0xC000038D] = "cert_expired",
        [0xC000006D] = "logon_failed"
    };

    /// <summary>Codes d'échec Kerberos (événements 4768 / 4771) → cause.</summary>
    public static readonly IReadOnlyDictionary<uint, string> KerberosCodes = new Dictionary<uint, string>
    {
        [0x06] = "unknown_user", [0x0C] = "logon_restricted", [0x10] = "cert_dc",
        [0x12] = "account_blocked", [0x17] = "password_expired", [0x18] = "bad_password",
        [0x25] = "time_skew", [0x3E] = "cert_rejected", [0x3F] = "cert_dc", [0x40] = "cert_rejected",
        [0x42] = "cert_mapping", [0x46] = "cert_untrusted", [0x47] = "cert_rejected",
        [0x48] = "cert_revoked", [0x49] = "cert_crl", [0x4B] = "cert_mapping", [0x4C] = "cert_dc"
    };
}
