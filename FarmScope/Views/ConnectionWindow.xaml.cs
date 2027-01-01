using System.Security;
using System.Windows;
using System.Windows.Controls;
using RASLogAggregator.Models;
using RASLogAggregator.Services;

namespace RASLogAggregator.Views;

public partial class ConnectionWindow : Window
{
    public string Server { get; private set; } = "";
    public string User { get; private set; } = "";
    public SecureString Password { get; private set; } = new();
    public bool IncludeRdsh { get; private set; }
    public string RdshFilter { get; private set; } = "";
    public CredentialPlan Plan { get; private set; } = new();

    public ConnectionWindow()
    {
        InitializeComponent();
        ApplyLocalization();

        var s = UserSettings.Current;
        FillSlots(InfraCombo, s.SlotInfrastructure);
        FillSlots(EnrollCombo, s.SlotEnrollment);
        FillSlots(DirectoryCombo, s.SlotDirectory);
        FillSlots(RdshCombo, s.SlotRdsh);
        RdshFilterBox.Text = s.RdshFilter;
        RdshCheck.IsChecked = s.IncludeRdsh;
        UpdatePanels();

        Loaded += (_, _) => ServerBox.Focus();
    }

    private void ApplyLocalization()
    {
        Title = Loc.T("cw_title");
        HeadingText.Text = Loc.T("cw_heading");
        SubText.Text = Loc.T("cw_sub");
        ServerLbl.Content = Loc.T("cw_server");
        UserLbl.Content = Loc.T("cw_user");
        PassLbl.Content = Loc.T("cw_pass");
        RdshCheck.Content = Loc.T("cw_rdsh");
        RdshFilterLbl.Content = Loc.T("cw_rdsh_filter");
        AccountsText.Text = Loc.T("cw_accounts");
        AccountsHint.Text = Loc.T("cw_accounts_hint");
        InfraLbl.Content = Loc.T("cw_scope_infra");
        EnrollLbl.Content = Loc.T("cw_scope_enroll");
        DirectoryLbl.Content = Loc.T("cw_scope_directory");
        RdshLbl.Content = Loc.T("cw_scope_rdsh");
        T1UserLbl.Content = Loc.F("cw_tier_user", "T1");
        T1PassLbl.Content = Loc.F("cw_tier_pass", "T1");
        T2UserLbl.Content = Loc.F("cw_tier_user", "T2");
        T2PassLbl.Content = Loc.F("cw_tier_pass", "T2");
        CancelBtn.Content = Loc.T("cw_cancel");
        ConnectBtn2.Content = Loc.T("cw_connect");
    }

    // ---------- Affectation des comptes ----------

    private static void FillSlots(ComboBox cb, string saved)
    {
        foreach (var slot in Enum.GetValues<CredSlot>())
            cb.Items.Add(new ComboBoxItem
            {
                Content = slot == CredSlot.Current ? Loc.T("cw_slot_current") : Loc.F("cw_slot_tier", slot),
                Tag = slot
            });
        cb.SelectedIndex = Enum.TryParse<CredSlot>(saved, out var v) && Enum.IsDefined(v) ? (int)v : 0;
    }

    private static CredSlot SlotOf(ComboBox cb) =>
        cb.SelectedItem is ComboBoxItem { Tag: CredSlot s } ? s : CredSlot.Current;

    private bool Uses(CredSlot slot) =>
        SlotOf(InfraCombo) == slot || SlotOf(EnrollCombo) == slot || SlotOf(DirectoryCombo) == slot ||
        (RdshCheck.IsChecked == true && SlotOf(RdshCombo) == slot);

    private void Slot_Changed(object sender, SelectionChangedEventArgs e) => UpdatePanels();
    private void Rdsh_Changed(object sender, RoutedEventArgs e) => UpdatePanels();

    /// <summary>Ne demande que les comptes réellement affectés à un périmètre.</summary>
    private void UpdatePanels()
    {
        bool rdsh = RdshCheck.IsChecked == true;
        RdshPanel.Visibility = rdsh ? Visibility.Visible : Visibility.Collapsed;
        RdshCombo.IsEnabled = rdsh;
        T1Panel.Visibility = Uses(CredSlot.T1) ? Visibility.Visible : Visibility.Collapsed;
        T2Panel.Visibility = Uses(CredSlot.T2) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Validation ----------

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ServerBox.Text) ||
            string.IsNullOrWhiteSpace(UserBox.Text) ||
            IsEmpty(PassBox))
        {
            Warn(Loc.T("mb_fields_body"));
            return;
        }

        var server = ServerBox.Text.Trim();
        if (!InputValidation.IsValidServerName(server))
        {
            Warn(Loc.T("mb_invalid_server"));
            return;
        }

        bool t1 = Uses(CredSlot.T1), t2 = Uses(CredSlot.T2);
        if (t1 && (string.IsNullOrWhiteSpace(T1UserBox.Text) || IsEmpty(T1PassBox))) { Warn(Loc.F("mb_tier_body", "T1")); return; }
        if (t2 && (string.IsNullOrWhiteSpace(T2UserBox.Text) || IsEmpty(T2PassBox))) { Warn(Loc.F("mb_tier_body", "T2")); return; }

        Server = server;
        User = UserBox.Text.Trim();
        Password.Dispose();
        Password = PassBox.SecurePassword;
        IncludeRdsh = RdshCheck.IsChecked == true;
        RdshFilter = RdshFilterBox.Text.Trim();
        Plan = new CredentialPlan
        {
            T1 = t1 ? new AdminCredential(T1UserBox.Text.Trim(), T1PassBox.SecurePassword) : null,
            T2 = t2 ? new AdminCredential(T2UserBox.Text.Trim(), T2PassBox.SecurePassword) : null,
            Map = new Dictionary<CredScope, CredSlot>
            {
                [CredScope.Infrastructure] = SlotOf(InfraCombo),
                [CredScope.Enrollment] = SlotOf(EnrollCombo),
                [CredScope.Directory] = SlotOf(DirectoryCombo),
                [CredScope.Rdsh] = SlotOf(RdshCombo)
            }
        };

        // Seule l'affectation est mémorisée : ni compte ni mot de passe.
        var s = UserSettings.Current;
        s.SlotInfrastructure = SlotOf(InfraCombo).ToString();
        s.SlotEnrollment = SlotOf(EnrollCombo).ToString();
        s.SlotDirectory = SlotOf(DirectoryCombo).ToString();
        s.SlotRdsh = SlotOf(RdshCombo).ToString();
        s.IncludeRdsh = IncludeRdsh;
        s.RdshFilter = RdshFilter;
        s.Save();

        ClearPasswords();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        ClearPasswords();
        DialogResult = false;
    }

    private void ClearPasswords()
    {
        PassBox.Clear();
        T1PassBox.Clear();
        T2PassBox.Clear();
    }

    private static bool IsEmpty(PasswordBox box)
    {
        using var p = box.SecurePassword;
        return p.Length == 0;
    }

    private static void Warn(string message) =>
        MessageBox.Show(message, Loc.T("mb_fields_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
}
