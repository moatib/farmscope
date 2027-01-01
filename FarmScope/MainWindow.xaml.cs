using System.ComponentModel;
using System.IO;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;
using RASLogAggregator.Models;
using RASLogAggregator.Services;
using RASLogAggregator.Views;

namespace RASLogAggregator;

public partial class MainWindow : Window
{
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly RasDiscoveryService _discovery;
    private readonly LogReaderService _reader;
    private readonly EventLogCollector _events;
    private readonly AuthAnalyzer _analyzer;

    private readonly List<LogEntry> _all = new();
    private ICollectionView? _view;

    private List<RasComponent> _components = new();
    private string _server = "", _user = "";
    private SecureString? _password;
    private CredentialPlan _plan = new();
    private bool _includeRdsh;
    private string _rdshFilter = "";
    private int _discoveryWarnings;

    private bool _authMode;      // vue Authentification affichée
    private bool _authLoaded;    // analyse faite depuis la dernière découverte

    private readonly DispatcherTimer _timer = new();
    private bool _busy;
    private bool _uiReady;   // évite que les handlers tirent pendant InitializeComponent

    public MainWindow()
    {
        InitializeComponent();
        _discovery = new RasDiscoveryService(_cfg);
        _reader = new LogReaderService(_cfg);
        _events = new EventLogCollector(_cfg, _reader);
        _analyzer = new AuthAnalyzer(_cfg);
        AuthPanel.CountChanged += UpdateShownCount;
        _timer.Tick += async (_, _) => await RefreshLogsAsync();

        // État initial : langue + thème depuis les préférences
        LangCombo.SelectedIndex = Loc.Lang switch { "fr" => 0, "de" => 2, _ => 1 };
        ThemeBtn.Content = ThemeManager.Current == "Dark" ? "☀" : "🌙";
        ApplyLocalization();
        ShowView(auth: false);
        _uiReady = true;

        Loaded += async (_, _) => await PromptConnectAsync();
    }

    // ---------- Localisation / thème ----------

    private void ApplyLocalization()
    {
        Title = "FarmScope";
        SubtitleText.Text = "· " + Loc.T("app_subtitle");
        ConnectBtn.Content = Loc.T("btn_connect");
        RefreshBtn.Content = Loc.T("btn_refresh");
        ExportBtn.Content = Loc.T("btn_export");
        LogsTab.Content = Loc.T("tab_logs");
        AuthTab.Content = Loc.T("tab_auth");
        AuthPanel.ApplyLocalization();
        SearchLabel.Content = Loc.T("lbl_search");
        RoleLabel.Text = Loc.T("lbl_role");
        ServerLabel.Text = Loc.T("lbl_server");
        FileLabel.Text = Loc.T("lbl_file");
        ThemeBtn.ToolTip = Loc.T("tip_theme");
        AboutBtn.ToolTip = Loc.T("tip_about");

        ColTime.Header = Loc.T("col_time");
        ColSev.Header = Loc.T("col_sev");
        ColRole.Header = Loc.T("col_role");
        ColServer.Header = Loc.T("col_server");
        ColFile.Header = Loc.T("col_file");
        ColMsg.Header = Loc.T("col_msg");

        if (!_busy) Status(Loc.T("st_ready"));
        UpdateCounts(); // rafraîchit les libellés des pills (dont « Autre »)

        // Les sentinelles "(tous)" des combos sont repositionnées au prochain peuplement ;
        // si déjà peuplées, on remplace juste l'élément 0.
        ReplaceSentinel(RoleFilter);
        ReplaceSentinel(ServerFilter);
        ReplaceSentinel(FileFilter);
    }

    private static void ReplaceSentinel(ComboBox cb)
    {
        if (cb.Items.Count > 0)
        {
            int sel = cb.SelectedIndex;
            cb.Items[0] = Loc.T("filter_all");
            cb.SelectedIndex = sel < 0 ? 0 : sel;
        }
    }

    private void ThemeBtn_Click(object sender, RoutedEventArgs e)
    {
        var t = ThemeManager.Toggle();
        ThemeBtn.Content = t == "Dark" ? "☀" : "🌙";
        UserSettings.Current.Theme = t;
        UserSettings.Current.Save();
    }

    private void LangCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        var tag = (LangCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "en";
        Loc.Lang = tag;
        UserSettings.Current.Language = tag;
        UserSettings.Current.Save();
        ApplyLocalization();
    }

    private void AboutBtn_Click(object sender, RoutedEventArgs e)
    {
        new AboutWindow { Owner = this }.ShowDialog();
    }

    // ---------- Connexion / découverte ----------

    private async void Connect_Click(object sender, RoutedEventArgs e) => await PromptConnectAsync();

    private async Task PromptConnectAsync()
    {
        // L'auto-refresh est suspendu : un cycle lancé derrière la fenêtre de connexion
        // occuperait l'application et ferait ignorer la nouvelle connexion.
        _timer.Stop();
        try
        {
            var dlg = new ConnectionWindow { Owner = this };
            if (dlg.ShowDialog() != true) return;

            _password?.Dispose();
            _plan.Dispose();

            _server = dlg.Server;
            _user = dlg.User;
            _password = dlg.Password;
            _plan = dlg.Plan;
            _includeRdsh = dlg.IncludeRdsh;
            _rdshFilter = dlg.RdshFilter;

            await DiscoverAsync();
        }
        finally { UpdateAutoRefreshTimer(); }
    }

    private async Task DiscoverAsync()
    {
        if (_busy || _password == null) return;
        SetBusy(true, Loc.F("st_discovering", _server));
        StatusText.ToolTip = null;
        _discoveryWarnings = 0;
        _authLoaded = false;

        try
        {
            var result = await _discovery.DiscoverAsync(_server, _user, _password, _includeRdsh);
            _components = FilterRdsh(result.Components, result.Diagnostics);
            _plan.ResolveServers(_components.Concat(_cfg.DirectoryHosts()),
                (srv, slot) => result.Diagnostics.Add(Loc.F("disc_slot_conflict", srv, SlotName(slot))));

            // Diagnostics (rôles/sites en erreur) : non bloquants. Leur nombre reste affiché
            // après la lecture des logs, le détail est dans l'infobulle du statut.
            _discoveryWarnings = result.Diagnostics.Count;
            StatusText.ToolTip = _discoveryWarnings > 0
                ? string.Join("\n", result.Diagnostics.Take(30))
                : null;

            if (_components.Count == 0)
            {
                SetBusy(false);
                Status(Loc.T("st_no_components") + DiscoverySuffix());
                return;
            }

            PopulateFilters();
            SetBusy(false); // libère le drapeau « occupé » : sinon RefreshLogsAsync sort aussitôt
            await RefreshLogsAsync();
        }
        catch (Exception ex)
        {
            SetBusy(false);
            Status(Loc.T("st_disc_fail"));
            MessageBox.Show(ex.Message, Loc.T("mb_disc_title"),
                            MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string DiscoverySuffix() =>
        _discoveryWarnings > 0 ? Loc.F("st_found_diag", _discoveryWarnings) : "";

    private static string SlotName(CredSlot slot) =>
        slot == CredSlot.Current ? Loc.T("cw_slot_current") : slot.ToString();

    /// <summary>Limite les RDSH aux noms demandés (séparés par ; ou , avec * accepté).</summary>
    private List<RasComponent> FilterRdsh(List<RasComponent> components, List<string> diagnostics)
    {
        var patterns = _rdshFilter.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (patterns.Length == 0 || !_includeRdsh) return components;

        bool Match(string server) => patterns.Any(p =>
            System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, server) ||
            System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, server.Split('.')[0]));

        var kept = components.Where(c => c.Role != Roles.Rdsh || Match(c.Server)).ToList();
        if (components.Any(c => c.Role == Roles.Rdsh) && kept.All(c => c.Role != Roles.Rdsh))
            diagnostics.Add(Loc.F("disc_rdsh_nomatch", _rdshFilter));
        return kept;
    }

    // ---------- Vues Logs / Authentification ----------

    private void LogsTab_Click(object sender, RoutedEventArgs e) => ShowView(auth: false);

    private async void AuthTab_Click(object sender, RoutedEventArgs e)
    {
        ShowView(auth: true);
        // Si une lecture est en cours, RefreshLogsAsync enchaîne lui-même l'analyse.
        if (!_authLoaded) await RefreshLogsAsync();
    }

    private void ShowView(bool auth)
    {
        _authMode = auth;
        AuthPanel.Visibility = auth ? Visibility.Visible : Visibility.Collapsed;
        LogPanel.Visibility = LogFilterBar.Visibility = auth ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (btn, active) in new[] { (LogsTab, !auth), (AuthTab, auth) })
        {
            btn.SetResourceReference(BackgroundProperty, active ? "Accent" : "ButtonBg");
            btn.SetResourceReference(ForegroundProperty, active ? "AccentFg" : "Fg");
        }
        UpdateShownCount();
    }

    // ---------- Lecture des logs ----------

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshLogsAsync();

    private async Task RefreshLogsAsync()
    {
        if (_busy || _components.Count == 0) return;
        SetBusy(true, Loc.T("st_reading"));

        // Les journaux Windows ne sont interrogés que pour la vue Authentification.
        bool withAuth = _authMode;
        bool ok = false;
        var errors = new List<string>();
        int filesOk = 0, absent = 0;

        try
        {
            var progress = new Progress<string>(s => { if (_busy) StatusText.Text = s; });
            var components = _components;
            var plan = _plan;

            var (entries, findings) = await Task.Run(() =>
            {
                void Report(LogReaderService.FileResult r)
                {
                    switch (r.Status)
                    {
                        case LogReaderService.FileStatus.Read: filesOk++; break;
                        case LogReaderService.FileStatus.Absent: absent++; break;
                        default: errors.Add($"{r.Server} / {r.File} : {r.Error}"); break;
                    }
                }
                var logs = _reader.ReadAll(components, plan, Report, progress);
                if (!withAuth) return (logs, null);

                var targets = components.Concat(_cfg.DirectoryHosts()).ToList();
                var events = _events.ReadAll(targets, plan,
                    err => errors.Add($"{err.Server} / {err.Log} : {err.Error}"), progress);
                return (logs, (List<AuthFinding>?)_analyzer.Analyze(logs.Concat(events)));
            });

            _all.Clear();
            _all.AddRange(entries);

            if (_view == null)
            {
                _view = CollectionViewSource.GetDefaultView(_all);
                _view.Filter = FilterPredicate;
                LogGrid.ItemsSource = _view;
            }
            else
            {
                _view.Refresh();
            }

            if (findings != null)
            {
                AuthPanel.SetData(findings, errors.Distinct().OrderBy(s => s).ToList());
                _authLoaded = true;
            }

            PopulateFileFilter();

            Status(Loc.F("st_done", _all.Count, filesOk) +
                   (absent > 0 ? Loc.F("st_done_absent", absent) : "") +
                   (errors.Count > 0 ? Loc.F("st_done_err", errors.Count) : "") +
                   DiscoverySuffix());

            CountText.ToolTip = errors.Count > 0
                ? string.Join("\n", errors.Take(30))
                : null;
            ok = true;
        }
        catch (Exception ex)
        {
            Status(Loc.T("st_read_fail"));
            MessageBox.Show(ex.Message, Loc.T("mb_read_title"),
                            MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }

        // La vue Authentification a été ouverte pendant la lecture : on complète l'analyse.
        if (ok && _authMode && !_authLoaded) await RefreshLogsAsync();
    }

    // ---------- Filtrage ----------

    private void PopulateFilters()
    {
        var roles = _components.Select(c => c.Role).Distinct().OrderBy(r => r).ToList();
        RoleFilter.Items.Clear();
        RoleFilter.Items.Add(Loc.T("filter_all"));
        foreach (var r in roles) RoleFilter.Items.Add(r);
        RoleFilter.SelectedIndex = 0;

        var servers = _components.Select(c => c.Server).Distinct(StringComparer.OrdinalIgnoreCase)
                                 .OrderBy(s => s).ToList();
        ServerFilter.Items.Clear();
        ServerFilter.Items.Add(Loc.T("filter_all"));
        foreach (var s in servers) ServerFilter.Items.Add(s);
        ServerFilter.SelectedIndex = 0;
    }

    /// <summary>Peuple le filtre Fichier d'après les logs réellement chargés, en gardant la sélection.</summary>
    private void PopulateFileFilter()
    {
        var current = FileFilter.SelectedItem as string;
        var files = _all.Select(e => e.LogFile).Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(f => f).ToList();

        FileFilter.Items.Clear();
        FileFilter.Items.Add(Loc.T("filter_all"));
        foreach (var f in files) FileFilter.Items.Add(f);

        if (current != null && FileFilter.Items.Contains(current))
            FileFilter.SelectedItem = current;
        else
            FileFilter.SelectedIndex = 0;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        _view?.Refresh();
        UpdateShownCount();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        _view?.Refresh();
        AuthPanel.SetSearch(SearchBox.Text);
        UpdateShownCount();
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Changer de Rôle restreint la liste Serveur aux seuls serveurs portant ce rôle.
        if (ReferenceEquals(sender, RoleFilter))
            UpdateServerFilterForRole();

        _view?.Refresh();
        UpdateShownCount();
    }

    /// <summary>
    /// Repeuple ServerFilter d'après le rôle actuellement sélectionné (ou tous les
    /// serveurs si "(tous)"). Conserve la sélection Serveur en cours si elle reste
    /// valide pour ce rôle, sinon revient sur "(tous)".
    /// </summary>
    private void UpdateServerFilterForRole()
    {
        if (_components.Count == 0) return;

        var current = ServerFilter.SelectedItem as string;

        IEnumerable<string> scoped = RoleFilter.SelectedIndex > 0 && RoleFilter.SelectedItem is string role
            ? _components.Where(c => string.Equals(c.Role, role, StringComparison.Ordinal)).Select(c => c.Server)
            : _components.Select(c => c.Server);

        var servers = scoped.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();

        ServerFilter.Items.Clear();
        ServerFilter.Items.Add(Loc.T("filter_all"));
        foreach (var s in servers) ServerFilter.Items.Add(s);

        // Un même serveur peut avoir une casse différente selon le rôle.
        var match = servers.FirstOrDefault(x => string.Equals(x, current, StringComparison.OrdinalIgnoreCase));
        if (match != null)
            ServerFilter.SelectedItem = match;
        else
            ServerFilter.SelectedIndex = 0;
    }

    private bool FilterPredicate(object obj)
    {
        if (obj is not LogEntry le) return false;

        // Sévérité
        bool sevOk = le.Severity switch
        {
            "ERROR" => ChkError.IsChecked == true,
            "WARN" => ChkWarn.IsChecked == true,
            "INFO" => ChkInfo.IsChecked == true,
            "DEBUG" or "TRACE" => ChkDebug.IsChecked == true,
            _ => ChkOther.IsChecked == true
        };
        if (!sevOk) return false;

        // Rôle
        if (RoleFilter.SelectedIndex > 0 &&
            !string.Equals(le.Role, RoleFilter.SelectedItem as string, StringComparison.Ordinal))
            return false;

        // Serveur
        if (ServerFilter.SelectedIndex > 0 &&
            !string.Equals(le.Server, ServerFilter.SelectedItem as string, StringComparison.OrdinalIgnoreCase))
            return false;

        // Fichier
        if (FileFilter.SelectedIndex > 0 &&
            !string.Equals(le.LogFile, FileFilter.SelectedItem as string, StringComparison.OrdinalIgnoreCase))
            return false;

        // Recherche plein texte
        var q = SearchBox.Text;
        if (!string.IsNullOrWhiteSpace(q) &&
            le.Message.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
            return false;

        return true;
    }

    private void LogGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LogGrid.SelectedItem is LogEntry le)
            DetailBox.Text =
                $"{le.Server}  |  {le.Role}  |  {le.LogFile}  (#{le.LineNumber})\n" +
                $"{le.TimeDisplay}  [{le.Severity}]\n\n{le.Message}";
    }

    // ---------- Auto-refresh ----------

    private void AutoRefresh_Changed(object sender, RoutedEventArgs e) => UpdateAutoRefreshTimer();

    private void IntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        UpdateAutoRefreshTimer();
    }

    private void UpdateAutoRefreshTimer()
    {
        if (AutoRefreshCheck.IsChecked == true)
        {
            var tag = (IntervalCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "30";
            _timer.Interval = TimeSpan.FromSeconds(int.TryParse(tag, out var s) ? s : 30);
            _timer.Start();
        }
        else _timer.Stop();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _password?.Dispose();
        _password = null;
        _plan.Dispose();
        base.OnClosed(e);
    }

    // ---------- Export CSV ----------

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_authMode ? AuthPanel.Shown == 0 : _view == null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"farmscope_{(_authMode ? "auth" : "logs")}_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dlg.ShowDialog() != true) return;

        var sb = new StringBuilder();
        void Row(params string?[] fields) => sb.AppendLine(string.Join(";", fields.Select(EscapeCsvField)));

        if (_authMode)
        {
            sb.AppendLine("Timestamp;Stage;User;Server;Role;Source;Code;Cause;Action;Message");
            foreach (var f in AuthPanel.Visible)
                Row(f.TimeDisplay, f.StageName, f.User, f.Server, f.Role, f.LogFile, f.Code, f.Title, f.Advice, f.Source.Message);
        }
        else
        {
            sb.AppendLine("Timestamp;Severity;Role;Server;LogFile;Message");
            foreach (LogEntry le in _view!)
                Row(le.TimeDisplay, le.Severity, le.Role, le.Server, le.LogFile, le.Message);
        }
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        Status(Loc.F("st_export", dlg.FileName));
    }

    private static string EscapeCsvField(string? value)
    {
        var s = (value ?? "").Replace('\r', ' ').Replace('\n', ' ');
        var trimmed = s.TrimStart();
        if (s.Length > 0 && (s[0] is '=' or '+' or '-' or '@' or '\t' ||
                             (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@')))
        {
            s = "'" + s;
        }
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    // ---------- Utilitaires UI ----------

    private void UpdateShownCount()
    {
        if (_authMode)
        {
            CountText.Text = Loc.F("st_count_auth", AuthPanel.Shown, AuthPanel.Total);
            return;
        }
        int shown = _view?.Cast<object>().Count() ?? 0;
        CountText.Text = Loc.F("st_count", shown, _all.Count);
    }

    private void UpdateCounts()
    {
        UpdateShownCount();

        // Compteurs live sur les pills de sévérité (sur l'ensemble chargé).
        int err = 0, warn = 0, info = 0, dbg = 0, other = 0;
        foreach (var e in _all)
        {
            switch (e.Severity)
            {
                case "ERROR": err++; break;
                case "WARN": warn++; break;
                case "INFO": info++; break;
                case "DEBUG" or "TRACE": dbg++; break;
                default: other++; break;
            }
        }
        var oth = Loc.T("sev_other");
        ChkError.Content = err > 0 ? $"Error · {err}" : "Error";
        ChkWarn.Content = warn > 0 ? $"Warn · {warn}" : "Warn";
        ChkInfo.Content = info > 0 ? $"Info · {info}" : "Info";
        ChkDebug.Content = dbg > 0 ? $"Debug · {dbg}" : "Debug";
        ChkOther.Content = other > 0 ? $"{oth} · {other}" : oth;
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : System.Windows.Input.Cursors.Arrow;
        RefreshBtn.IsEnabled = !busy && _components.Count > 0;
        ConnectBtn.IsEnabled = !busy;
        if (status != null) Status(status);
        if (!busy) UpdateCounts();
    }

    private void Status(string s) => StatusText.Text = s;

    /// <summary>Libère plusieurs IDisposable d'un coup (montages SMB).</summary>
    private sealed class MultiDispose : IDisposable
    {
        private readonly IEnumerable<IDisposable> _items;
        public MultiDispose(IEnumerable<IDisposable> items) => _items = items;
        public void Dispose() { foreach (var i in _items) i.Dispose(); }
    }
}
