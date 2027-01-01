using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using RASLogAggregator.Models;
using RASLogAggregator.Services;

namespace RASLogAggregator.Views;

/// <summary>
/// Vue Authentification : causes regroupées à gauche, occurrences à droite, cause et action
/// recommandée en bas. Les sources non lues sont toujours annoncées, pour qu'une liste vide
/// ne soit pas prise pour une absence d'erreur.
/// </summary>
public partial class AuthView : UserControl
{
    private List<AuthFinding> _findings = new();
    private List<string> _unread = new();
    private ICollectionView? _view;
    private string _search = "";
    private string? _cause;
    private bool _loaded, _updating;

    /// <summary>Signalé quand le nombre d'occurrences affichées change.</summary>
    public event Action? CountChanged;

    public AuthView()
    {
        InitializeComponent();
        ApplyLocalization();
    }

    public int Shown => _view?.Cast<object>().Count() ?? 0;
    public int Total => _findings.Count;
    public IEnumerable<AuthFinding> Visible => _view?.Cast<AuthFinding>() ?? Enumerable.Empty<AuthFinding>();

    public void ApplyLocalization()
    {
        ExpectedCheck.Content = Loc.T("av_expected");
        ClearBtn.Content = Loc.T("av_clear");
        ColCount.Header = Loc.T("av_count");
        ColUsers.Header = Loc.T("av_users");
        ColCause.Header = Loc.T("av_cause");
        ColCauseStage.Header = Loc.T("av_stage");
        ColTime.Header = Loc.T("col_time");
        ColUser.Header = Loc.T("av_user");
        ColServer.Header = Loc.T("col_server");
        ColSource.Header = Loc.T("av_source");
        ColCode.Header = Loc.T("av_code");
        ColTitle.Header = Loc.T("av_cause");
        if (_loaded) Rebuild(); else CoverageText.Text = "";
    }

    public void SetData(List<AuthFinding> findings, List<string> unreadSources)
    {
        _findings = findings;
        _unread = unreadSources;
        _loaded = true;
        Rebuild();
    }

    public void SetSearch(string text)
    {
        _search = text.Trim();
        RefreshAll();
    }

    private void Rebuild()
    {
        var selected = (FindingGrid.SelectedItem as AuthFinding)?.Source;
        _view = new ListCollectionView(_findings) { Filter = o => o is AuthFinding f && Matches(f) && (_cause == null || f.CauseId == _cause) };
        FindingGrid.ItemsSource = _view;
        // Après l'affectation : DataGrid efface le tri quand sa source change.
        _view.SortDescriptions.Clear();
        _view.SortDescriptions.Add(new SortDescription(nameof(AuthFinding.Timestamp), ListSortDirection.Descending));
        FindingGrid.SelectedItem = selected == null ? null : _findings.FirstOrDefault(f => ReferenceEquals(f.Source, selected));
        RefreshAll();
    }

    /// <summary>Filtres communs à la synthèse et à la liste (hors cause sélectionnée).</summary>
    private bool Matches(AuthFinding f)
    {
        if (f.Expected && ExpectedCheck.IsChecked != true) return false;
        if (_search == "") return true;
        bool Has(string s) => s.Contains(_search, StringComparison.OrdinalIgnoreCase);
        return Has(f.User) || Has(f.Server) || Has(f.Code) || Has(f.Title) || Has(f.LogFile) || Has(f.Source.Message);
    }

    private void RefreshAll()
    {
        if (!_loaded) return;

        _updating = true;
        var causes = AuthAnalyzer.Summarize(_findings.Where(Matches));
        CauseGrid.ItemsSource = causes;
        var keep = causes.FirstOrDefault(c => c.CauseId == _cause);
        CauseGrid.SelectedItem = keep;
        if (keep == null) _cause = null;
        _updating = false;

        _view?.Refresh();
        ClearBtn.IsEnabled = _cause != null;

        int hidden = ExpectedCheck.IsChecked == true ? 0 : _findings.Count(f => f.Expected);
        CoverageText.Text =
            (_unread.Count == 0 ? Loc.T("av_cov_ok") : Loc.F("av_cov_missing", _unread.Count)) +
            (hidden > 0 ? Loc.F("av_hidden", hidden) : "");
        CoverageText.SetResourceReference(TextBlock.ForegroundProperty, _unread.Count == 0 ? "FgDim" : "Warn");
        CoverageText.ToolTip = _unread.Count == 0 ? null : string.Join("\n", _unread.Take(40));

        ShowDetail();
        CountChanged?.Invoke();
    }

    private void ShowDetail()
    {
        if (FindingGrid.SelectedItem is AuthFinding f)
        {
            DetailBox.Text =
                $"{f.Title}\n{Loc.T("av_action")} {f.Advice}\n\n" +
                $"{f.TimeDisplay}  |  {f.Server}  |  {f.Role}  |  {f.LogFile}" +
                (f.User != "" ? $"  |  {f.User}" : "") + (f.Code != "" ? $"  |  {f.Code}" : "") +
                $"\n{f.Source.Message}";
        }
        else if (_cause != null)
            DetailBox.Text = $"{AuthCatalog.Title(_cause)}\n{Loc.T("av_action")} {AuthCatalog.Advice(_cause)}";
        else if (_unread.Count > 0)
            DetailBox.Text = Loc.T("av_unread_title") + "\n" + string.Join("\n", _unread);
        else
            DetailBox.Text = _findings.Any(Matches) ? Loc.T("av_pick") : Loc.T("av_none");
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => RefreshAll();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _cause = null;
        FindingGrid.SelectedItem = null;
        RefreshAll();
    }

    private void Cause_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        _cause = (CauseGrid.SelectedItem as AuthCause)?.CauseId;
        FindingGrid.SelectedItem = null;
        ClearBtn.IsEnabled = _cause != null;
        _view?.Refresh();
        ShowDetail();
        CountChanged?.Invoke();
    }

    private void Finding_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating) ShowDetail();
    }
}
