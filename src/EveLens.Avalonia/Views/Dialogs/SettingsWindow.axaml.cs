// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using EveLens.Avalonia.Services;
using EveLens.Common;
using EveLens.Common.Enumerations.UISettings;
using EveLens.Common.MarketPricer;
using EveLens.Common.Serialization.Settings;
using EveLens.Common.Services;
using Avalonia.Platform.Storage;
using EveLens.Common.SettingsObjects;

namespace EveLens.Avalonia.Views.Dialogs
{
    public partial class SettingsWindow : Window
    {
        private readonly SerializableSettings _settings;
        private string _initialTheme = string.Empty;
        private bool _isUpdating;

        // Sidebar navigation: section name → (content panel, nav button, keywords)
        private readonly Dictionary<string, (StackPanel Panel, Button NavButton, string[] Keywords)> _sectionMap = new();
        private readonly List<string> _sectionNames = new();
        private string _activeSection = string.Empty;

        public SettingsWindow()
        {
            InitializeComponent();

            // Work on a copy of settings (same pattern as WinForms SettingsForm)
            _settings = Settings.Export();

            LocalizeSettingsUI();
            BuildSectionMap();
            LoadSettings();
            WireEvents();

            // Select first section on open
            SelectSection("Appearance");
        }

        private void LocalizeSettingsUI()
        {
            // Window title
            Title = Loc.Get("Settings.WindowTitle");

            // Bottom buttons
            CancelButton.Content = Loc.Get("Action.Cancel");
            SaveButton.Content = Loc.Get("Action.Save");

            // Search watermark
            SearchBox.PlaceholderText = Loc.Get("Settings.SearchWatermark");

            // Sidebar categories
            NavAppearanceTitle.Text = Loc.Get("Settings.Appearance");
            NavAppearanceSub.Text = Loc.Get("Settings.AppearanceSub");
            NavWindowTitle.Text = Loc.Get("Settings.Window");
            NavWindowSub.Text = Loc.Get("Settings.WindowSub");
            NavNotificationsTitle.Text = Loc.Get("Settings.Notifications");
            NavNotificationsSub.Text = Loc.Get("Settings.NotificationsSub");
            NavDataTitle.Text = Loc.Get("Settings.Data");
            NavDataSub.Text = Loc.Get("Settings.DataSub");
            NavNetworkTitle.Text = Loc.Get("Settings.Network");
            NavNetworkSub.Text = Loc.Get("Settings.NetworkSub");
            NavEsiTitle.Text = Loc.Get("Settings.ESI");
            NavEsiSub.Text = Loc.Get("Settings.ESISub");

            // Appearance section
            AppearanceTitle.Text = Loc.Get("Settings.Appearance");
            AppearanceDesc.Text = Loc.Get("Settings.AppearanceDesc");
            ThemeLabel.Text = Loc.Get("Settings.Theme");
            ThemeDesc.Text = Loc.Get("Settings.ThemeDesc");
            ThemeRestartText.Text = Loc.Get("Settings.RestartRequired");
            RestartNowButton.Content = Loc.Get("Settings.RestartNow");
            FontSizeLabel.Text = Loc.Get("Settings.FontSize");
            FontSizeDesc.Text = Loc.Get("Settings.FontSizeDesc");
            LanguageLabel.Text = Loc.Get("Settings.Language");
            LanguageDesc.Text = Loc.Get("Settings.LanguageDesc");
            GameNamesLabel.Text = Loc.Get("Settings.GameNames");
            GameNamesDesc.Text = Loc.Get("Settings.GameNamesDesc");
            CustomBrowserLabel.Text = Loc.Get("Settings.CustomBrowser");
            CustomBrowserDesc.Text = Loc.Get("Settings.CustomBrowserDesc");
            OpenDataDirButton.Content = Loc.Get("Settings.OpenDataDir");

            // Window section
            WindowTitle.Text = Loc.Get("Settings.WindowBehavior");
            WindowDesc.Text = Loc.Get("Settings.WindowBehaviorDesc");
            MinToTrayLabel.Text = Loc.Get("Settings.MinimizeToTray");
            MinToTrayDesc.Text = Loc.Get("Settings.MinimizeToTrayDesc");
            RunAtStartupLabel.Text = Loc.Get("Settings.RunAtStartup");
            RunAtStartupDesc.Text = Loc.Get("Settings.RunAtStartupDesc");
            TrayTooltipLabel.Text = Loc.Get("Settings.TrayTooltipDisplay");
            TrayTooltipDesc.Text = Loc.Get("Settings.TrayTooltipDesc");

            // Notifications section
            NotificationsTitle.Text = Loc.Get("Settings.Notifications");
            NotificationsDesc.Text = Loc.Get("Settings.NotificationsDesc");
            OsNotifyLabel.Text = Loc.Get("Settings.OsNotifications");
            OsNotifyDesc.Text = Loc.Get("Settings.OsNotificationsDesc");
            PlaySoundLabel.Text = Loc.Get("Settings.PlaySound");
            PlaySoundDesc.Text = Loc.Get("Settings.PlaySoundDesc");
            EmailAlertsLabel.Text = Loc.Get("Settings.EmailAlerts");
            EmailAlertsDesc.Text = Loc.Get("Settings.EmailAlertsDesc");
            EmailProviderLabel.Text = Loc.Get("Settings.Provider");
            SmtpServerLabel.Text = Loc.Get("Settings.SmtpServer");
            EmailPortLabel.Text = Loc.Get("Settings.Port");
            SslLabel.Text = Loc.Get("Settings.SslTls");
            SslDesc.Text = Loc.Get("Settings.SslTlsDesc");
            AuthLabel.Text = Loc.Get("Settings.Authentication");
            AuthDesc.Text = Loc.Get("Settings.AuthenticationDesc");
            UsernameLabel.Text = Loc.Get("Settings.Username");
            PasswordLabel.Text = Loc.Get("Settings.Password");
            EmailFromLabel.Text = Loc.Get("Settings.From");
            EmailToLabel.Text = Loc.Get("Settings.To");
            ShortFormatLabel.Text = Loc.Get("Settings.ShortFormat");
            ShortFormatDesc.Text = Loc.Get("Settings.ShortFormatDesc");
            CalendarLabel.Text = Loc.Get("Settings.ExternalCalendar");
            CalendarDesc.Text = Loc.Get("Settings.ExternalCalendarDesc");
            GoogleCalendarRadio.Content = Loc.Get("Settings.GoogleCalendar");
            OutlookCalendarRadio.Content = Loc.Get("Settings.MicrosoftOutlook");
            CalNameLabel.Text = Loc.Get("Settings.CalendarName");
            ReminderLabel.Text = Loc.Get("Settings.Reminder");
            OutlookDefaultCalCheckBox.Content = Loc.Get("Settings.UseDefaultCalendar");
            CalPathLabel.Text = Loc.Get("Settings.CalendarPath");
            CalendarRemindingCheckBox.Content = Loc.Get("Settings.EnableReminders");
            CalIntervalLabel.Text = Loc.Get("Settings.IntervalMin");
            CalendarAltRemindingCheckBox.Content = Loc.Get("Settings.AltRemindingTimes");
            CalEarlyLabel.Text = Loc.Get("Settings.Early");
            CalLateLabel.Text = Loc.Get("Settings.Late");
            CalendarLastQueuedOnlyCheckBox.Content = Loc.Get("Settings.LastQueuedOnly");

            // Data section
            DataTitle.Text = Loc.Get("Settings.DataUpdates");
            DataDesc.Text = Loc.Get("Settings.DataUpdatesDesc");
            CheckUpdatesLabel.Text = Loc.Get("Settings.CheckForUpdates");
            CheckUpdatesDesc.Text = Loc.Get("Settings.CheckForUpdatesDesc");
            AutoInstallLabel.Text = Loc.Get("Settings.AutoInstall");
            AutoInstallDesc.Text = Loc.Get("Settings.AutoInstallDesc");
            ClockSyncLabel.Text = Loc.Get("Settings.ClockSync");
            ClockSyncDesc.Text = Loc.Get("Settings.ClockSyncDesc");
            MarketPriceLabel.Text = Loc.Get("Settings.MarketPriceProvider");
            MarketPriceDesc.Text = Loc.Get("Settings.MarketPriceProviderDesc");
            PlannedLearnedSkillsLabel.Text = Loc.Get("Settings.PlannedLearnedSkills");
            PlannedLearnedSkillsDesc.Text = Loc.Get("Settings.PlannedLearnedSkillsDesc");

            // Network section
            NetworkTitle.Text = Loc.Get("Settings.Network");
            NetworkDesc.Text = Loc.Get("Settings.NetworkDesc");
            HttpProxyLabel.Text = Loc.Get("Settings.HttpProxy");
            HttpProxyDesc.Text = Loc.Get("Settings.HttpProxyDesc");
            ProxyHostLabel.Text = Loc.Get("Settings.Host");
            ProxyPortLabel.Text = Loc.Get("Settings.Port");
            SsoLabel.Text = Loc.Get("Settings.SsoCredentials");
            SsoDesc.Text = Loc.Get("Settings.SsoCredentialsDesc");
            ClientIdLabel.Text = Loc.Get("Settings.ClientId");
            ClientSecretLabel.Text = Loc.Get("Settings.ClientSecret");
            UseDefaultCredentialsButton.Content = Loc.Get("Settings.UseDefault");
            ToolTip.SetTip(UseDefaultCredentialsButton, Loc.Get("Settings.UseDefaultTip"));

            // ESI section
            EsiTitle.Text = Loc.Get("Settings.EsiScopes");
            EsiDesc.Text = Loc.Get("Settings.EsiScopesDesc");
            ScopePresetLabel.Text = Loc.Get("Settings.ScopePreset");
            ScopePresetDesc.Text = Loc.Get("Settings.ScopePresetDesc");
            CustomizeScopesButton.Content = Loc.Get("Settings.CustomizeScopes");
            EsiChangesNote.Text = Loc.Get("Settings.EsiChangesNote");
            CharScopesLabel.Text = Loc.Get("Settings.CharacterScopes");
            NoCharactersLabel.Text = Loc.Get("Settings.NoCharsAuthenticated");
            EsiReauthNote.Text = Loc.Get("Settings.EsiReauthNote");
        }

        private void BuildSectionMap()
        {
            AddSection("Appearance", AppearancePanel, NavAppearance,
                new[] { "appearance", "theme", "safe for work", "compatibility", "wine", "data directory", "browser" });
            AddSection("Window", WindowPanel, NavWindow,
                new[] { "window", "behavior", "behaviour", "tray", "icon", "close", "minimize",
                        "system tray" });
            AddSection("Notifications", NotificationsPanel, NavNotifications,
                new[] { "notification", "notifications", "sound", "skill", "email", "mail", "smtp",
                        "calendar", "google", "outlook", "reminder", "toast", "alert" });
            AddSection("Data", DataPanel, NavData,
                new[] { "data", "update", "updates", "market", "price", "provider", "clock" });
            AddSection("Network", NetworkPanel, NavNetwork,
                new[] { "network", "proxy", "sso", "client", "secret", "credentials", "http" });
            AddSection("ESI", EsiPanel, NavEsi,
                new[] { "esi", "scope", "scopes", "api", "oauth", "authenticate" });
        }

        private void AddSection(string name, StackPanel panel, Button navButton, string[] keywords)
        {
            _sectionMap[name] = (panel, navButton, keywords);
            _sectionNames.Add(name);
        }

        private void SelectSection(string name)
        {
            if (!_sectionMap.ContainsKey(name))
                return;

            _activeSection = name;

            foreach (var sn in _sectionNames)
            {
                var (panel, navButton, _) = _sectionMap[sn];
                bool isActive = sn == name;

                panel.IsVisible = isActive;

                if (isActive)
                    navButton.Classes.Add("active");
                else
                    navButton.Classes.Remove("active");
            }

            // Reset scroll to top when switching sections
            ContentScroller.Offset = new Vector(0, 0);
        }

        private void LoadSettings()
        {
            _isUpdating = true;

            // --- Appearance ---
            PopulateThemeCombo();
            PopulateBrowserCombo();
            FontScaleSlider.Value = _settings.UI.FontScalePercent;
            FontScaleLabel.Text = $"{_settings.UI.FontScalePercent}%";
            FontScaleSlider.PropertyChanged += (_, e) =>
            {
                if (_isUpdating || e.Property.Name != "Value") return;
                int pct = (int)FontScaleSlider.Value;
                FontScaleLabel.Text = $"{pct}%";
                _settings.UI.FontScalePercent = pct;
                FontScaleService.Apply(pct);
                Settings.Save();
            };

            // --- Language ---
            PopulateLanguageCombo();
            PopulateGameNamesCombo();

            // --- Window Behavior ---
            LoadTraySettings();

            // --- Notifications ---
            OsNotificationsToggle.IsChecked = _settings.Notifications.ShowOSNotifications;
            PlaySoundToggle.IsChecked = _settings.Notifications.PlaySoundOnSkillCompletion;
            LoadEmailSettings();
            LoadCalendarSettings();

            // --- Data & Updates ---
            CheckForUpdatesToggle.IsChecked = _settings.Updates.CheckEveLensVersion;
            AutoInstallToggle.IsChecked =
                _settings.Updates.AutoInstallUpdates == AutoInstallUpdates.Automatic;
            CheckTimeToggle.IsChecked = _settings.Updates.CheckTimeOnStartup;
            PopulateMarketPriceProviders();
            PopulatePlannedLearnedSkills();

            // --- Network ---
            LoadNetworkSettings();

            // --- ESI Scopes ---
            LoadEsiScopeSettings();

            _isUpdating = false;
        }

        private void PopulateThemeCombo()
        {
            foreach (var (_, displayName) in ThemeManager.AvailableThemes)
                ThemeCombo.Items.Add(new ComboBoxItem { Content = displayName });

            _initialTheme = ThemeManager.CurrentTheme;
            int themeIndex = ThemeManager.AvailableThemes
                .Select((t, i) => (t.Name, Index: i))
                .FirstOrDefault(x => x.Name == _initialTheme).Index;
            ThemeCombo.SelectedIndex = themeIndex;
        }

        private void PopulateLanguageCombo()
        {
            string currentLang = _settings.UI.Language ?? "en";
            int selectedIdx = 0;

            for (int i = 0; i < Loc.AvailableLanguages.Length; i++)
            {
                var code = Loc.AvailableLanguages[i];
                LanguageCombo.Items.Add(new ComboBoxItem
                {
                    Content = Loc.GetLanguageDisplayName(code),
                    Tag = code,
                });
                if (code == currentLang)
                    selectedIdx = i;
            }

            LanguageCombo.SelectedIndex = selectedIdx;
            LanguageCombo.SelectionChanged += (_, _) =>
            {
                if (_isUpdating) return;
                if (LanguageCombo.SelectedItem is ComboBoxItem item && item.Tag is string code)
                {
                    if (code == (_settings.UI.Language ?? "en")) return;
                    _settings.UI.Language = code;
                    Loc.Language = code;
                    Settings.Save();
                    AppServices.ApplicationLifecycle?.Restart();
                }
            };
        }

        private void PopulateGameNamesCombo()
        {
            // Only meaningful for languages that ship translated SDE names.
            string currentLang = _settings.UI.Language ?? "en";
            GameNamesRow.IsVisible = LanguageRegistry.SdeLanguages.Contains(currentLang);
            if (!GameNamesRow.IsVisible) return;

            var options = new (GameNameMode Mode, string LabelKey)[]
            {
                (GameNameMode.Auto, "Settings.GameNamesAuto"),
                (GameNameMode.Localized, "Settings.GameNamesLocalized"),
                (GameNameMode.English, "Settings.GameNamesEnglish"),
            };

            foreach (var (mode, labelKey) in options)
            {
                GameNamesCombo.Items.Add(new ComboBoxItem
                {
                    Content = Loc.Get(labelKey),
                    Tag = mode,
                });
            }

            GameNamesCombo.SelectedIndex = Array.FindIndex(options,
                o => o.Mode == _settings.UI.GameNameMode);

            GameNamesCombo.SelectionChanged += (_, _) =>
            {
                if (_isUpdating) return;
                if (GameNamesCombo.SelectedItem is ComboBoxItem item && item.Tag is GameNameMode mode)
                {
                    if (mode == _settings.UI.GameNameMode) return;
                    _settings.UI.GameNameMode = mode;
                    Settings.Save();
                    // Names cached at import time (ship types, wallet items, PI products)
                    // only re-resolve on reload — same restart contract as the language picker.
                    AppServices.ApplicationLifecycle?.Restart();
                }
            };
        }

        private void LoadTraySettings()
        {
            MinimizeToTrayToggle.IsChecked = _settings.UI.MinimizeToTray;

            // Run at Startup — only where OS registration is implemented (Windows/Linux)
            RunAtStartupRow.IsVisible = StartupRegistrationService.IsSupported;
            RunAtStartupToggle.IsChecked = _settings.UI.RunAtStartup;
            RunAtStartupToggle.IsCheckedChanged += (_, _) =>
            {
                if (_isUpdating) return;
                bool enabled = RunAtStartupToggle.IsChecked == true;
                if (enabled == _settings.UI.RunAtStartup) return;
                _settings.UI.RunAtStartup = enabled;
                StartupRegistrationService.Sync(enabled);
                Settings.Save();
            };

            TrayTooltipDisplayCombo.ItemsSource = new[]
            {
                Loc.Get("Settings.TrayCountAndNext"),
                Loc.Get("Settings.TrayCountOnly"),
                Loc.Get("Settings.TrayNextOnly")
            };
            TrayTooltipDisplayCombo.SelectedIndex = (int)_settings.UI.SystemTrayTooltip.Display;
        }

        private void LoadEmailSettings()
        {
            var n = _settings.Notifications;

            SendMailToggle.IsChecked = n.SendMailAlert;
            EmailOptionsPanel.IsVisible = n.SendMailAlert;

            int providerIdx = n.EmailSmtpServerProvider switch
            {
                "Gmail" => 0,
                "Outlook" => 1,
                "Yahoo" => 2,
                "Custom" => 3,
                _ => 4
            };
            EmailProviderCombo.SelectedIndex = providerIdx;
            SmtpServerTextBox.Text = n.EmailSmtpServerAddress ?? string.Empty;
            EmailPortNumber.Value = n.EmailPortNumber;
            RequiresSslToggle.IsChecked = n.EmailServerRequiresSsl;

            EmailAuthToggle.IsChecked = n.EmailAuthenticationRequired;
            EmailAuthPanel.IsVisible = n.EmailAuthenticationRequired;
            EmailAuthUserTextBox.Text = n.EmailAuthenticationUserName ?? string.Empty;
            EmailAuthPasswordTextBox.Text = n.EmailAuthenticationPassword ?? string.Empty;

            EmailFromTextBox.Text = n.EmailFromAddress ?? string.Empty;
            EmailToTextBox.Text = n.EmailToAddress ?? string.Empty;
            EmailShortFormatToggle.IsChecked = n.UseEmailShortFormat;
        }

        private void LoadCalendarSettings()
        {
            var cal = _settings.Calendar;

            CalendarEnabledToggle.IsChecked = cal.Enabled;
            CalendarOptionsPanel.IsVisible = cal.Enabled;

            if (cal.Provider == CalendarProvider.Google)
                GoogleCalendarRadio.IsChecked = true;
            else
                OutlookCalendarRadio.IsChecked = true;

            GoogleCalNameTextBox.Text = cal.GoogleCalendarName ?? string.Empty;
            GoogleReminderCombo.SelectedIndex = (int)cal.GoogleEventReminder;

            OutlookDefaultCalCheckBox.IsChecked = cal.UseOutlookDefaultCalendar;
            OutlookCalPathTextBox.Text = cal.OutlookCustomCalendarPath ?? string.Empty;

            CalendarRemindingCheckBox.IsChecked = cal.UseReminding;
            CalendarRemindingInterval.Value = cal.RemindingInterval;
            CalendarAltRemindingCheckBox.IsChecked = cal.UseAlternateReminding;
            CalendarEarlyTimePicker.SelectedTime = cal.EarlyReminding.TimeOfDay;
            CalendarLateTimePicker.SelectedTime = cal.LateReminding.TimeOfDay;

            CalendarLastQueuedOnlyCheckBox.IsChecked = cal.LastQueuedSkillOnly;

            UpdateCalendarProviderPanels();
        }

        private void PopulateMarketPriceProviders()
        {
            MarketPriceProviderCombo.Items.Clear();

            var providers = ItemPricer.Providers.Select(p => p.Name).ToList();
            foreach (var name in providers)
                MarketPriceProviderCombo.Items.Add(name);

            int idx = providers.IndexOf(_settings.MarketPricer.ProviderName);
            MarketPriceProviderCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }

        private void PopulatePlannedLearnedSkills()
        {
            PlannedLearnedSkillsCombo.Items.Clear();
            PlannedLearnedSkillsCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("Settings.PlannedLearnedSkillsKeep") });
            PlannedLearnedSkillsCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("Settings.PlannedLearnedSkillsRemove") });
            PlannedLearnedSkillsCombo.SelectedIndex =
                _settings.UI.PlanWindow.PlannedLearnedSkills == PlannedLearnedSkills.Remove ? 1 : 0;
        }

        private void LoadNetworkSettings()
        {
            UseProxyToggle.IsChecked = _settings.Proxy.Enabled;
            ProxyPanel.IsVisible = _settings.Proxy.Enabled;
            ProxyHostTextBox.Text = _settings.Proxy.Host ?? string.Empty;
            ProxyPortTextBox.Text = _settings.Proxy.Port.ToString();

            SsoClientIdTextBox.Text = _settings.SSOClientID ?? string.Empty;
            SsoClientSecretTextBox.Text = _settings.SSOClientSecret ?? string.Empty;
        }

        private void LoadEsiScopeSettings()
        {
            EsiPresetCombo.Items.Clear();

            foreach (string key in EsiScopePresets.PresetKeys)
            {
                if (EsiScopePresets.PresetDisplayNames.TryGetValue(key, out string? displayName))
                    EsiPresetCombo.Items.Add(displayName);
            }

            if (EsiScopePresets.PresetDisplayNames.TryGetValue(EsiScopePresets.Custom, out string? customName))
                EsiPresetCombo.Items.Add(customName);

            string currentPreset = _settings.EsiScopePreset ?? EsiScopePresets.FullMonitoring;
            int selectedIndex = 0;

            for (int i = 0; i < EsiScopePresets.PresetKeys.Count; i++)
            {
                if (EsiScopePresets.PresetKeys[i] == currentPreset)
                {
                    selectedIndex = i;
                    break;
                }
            }

            if (currentPreset == EsiScopePresets.Custom)
                selectedIndex = EsiPresetCombo.Items.Count - 1;

            if (selectedIndex < EsiPresetCombo.Items.Count)
                EsiPresetCombo.SelectedIndex = selectedIndex;

            UpdateEsiDescription();
            LoadCharacterScopeTable();
        }

        private void LoadCharacterScopeTable()
        {
            var characters = AppServices.Characters;
            if (characters == null || !characters.Any())
            {
                NoCharactersLabel.IsVisible = true;
                CharacterScopePanel.Children.Clear();
                return;
            }

            NoCharactersLabel.IsVisible = false;
            string currentGlobalPreset = GetSelectedEsiPresetKey();

            var groups = new Dictionary<string, CharacterScopeGroupEntry>();

            foreach (var character in characters)
            {
                var ccpChar = character as Common.Models.CCPCharacter;
                if (ccpChar == null) continue;

                var key = ccpChar.Identity?.ESIKeys.FirstOrDefault(k => k.Monitored);
                string detectedKey;

                if (key == null || key.AuthorizedScopes.Count == 0)
                    detectedKey = "NoScopes";
                else
                    detectedKey = EsiScopePresets.DetectPreset(key.AuthorizedScopes);

                if (!groups.TryGetValue(detectedKey, out var group))
                {
                    string groupDisplayName;
                    if (detectedKey == "NoScopes")
                        groupDisplayName = "No Scopes";
                    else if (EsiScopePresets.PresetDisplayNames.TryGetValue(detectedKey, out string? gdn))
                        groupDisplayName = gdn;
                    else
                        groupDisplayName = detectedKey;

                    group = new CharacterScopeGroupEntry
                    {
                        GroupName = groupDisplayName,
                        PresetKey = detectedKey,
                        IsCurrentPreset = detectedKey == currentGlobalPreset
                    };
                    groups[detectedKey] = group;
                }

                bool needsReauth = detectedKey != currentGlobalPreset;

                group.Characters.Add(new CharacterScopeEntry
                {
                    Name = character.Name ?? "Unknown",
                    NeedsReauth = needsReauth,
                    Character = ccpChar
                });
            }

            foreach (var g in groups.Values)
                g.CharacterCount = g.Characters.Count;

            var ordered = groups.Values
                .OrderByDescending(g => g.IsCurrentPreset)
                .ThenBy(g => g.GroupName)
                .ToList();

            BuildCharacterScopeGroups(ordered);
        }

        private void BuildCharacterScopeGroups(List<CharacterScopeGroupEntry> groups)
        {
            CharacterScopePanel.Children.Clear();

            foreach (var group in groups)
            {
                // Group header
                var headerGrid = new Grid
                {
                    ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
                    Margin = new Thickness(0, 4, 0, 2)
                };

                var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                headerLeft.Children.Add(new TextBlock
                {
                    Text = group.GroupName,
                    FontSize = FontScaleService.Body,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = FindBrush("EveAccentPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                headerLeft.Children.Add(new TextBlock
                {
                    Text = $"({group.CharacterCount})",
                    FontSize = FontScaleService.Small,
                    Foreground = FindBrush("EveTextDisabledBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                Grid.SetColumn(headerLeft, 0);
                headerGrid.Children.Add(headerLeft);

                if (group.IsCurrentPreset)
                {
                    var checkMark = new TextBlock
                    {
                        Text = "\u2713",
                        FontSize = FontScaleService.Body,
                        Foreground = FindBrush("EveSuccessGreenBrush"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(checkMark, 1);
                    headerGrid.Children.Add(checkMark);
                }

                CharacterScopePanel.Children.Add(headerGrid);

                // Character rows
                foreach (var entry in group.Characters)
                {
                    var rowGrid = new Grid
                    {
                        ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
                        Margin = new Thickness(12, 2, 0, 2)
                    };

                    var nameBlock = new TextBlock
                    {
                        Text = entry.Name,
                        FontSize = FontScaleService.Body,
                        Foreground = FindBrush("EveTextPrimaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(nameBlock, 0);
                    rowGrid.Children.Add(nameBlock);

                    if (entry.NeedsReauth)
                    {
                        var reauthBtn = new Button
                        {
                            Content = Loc.Get("Settings.Reauthenticate"),
                            FontSize = FontScaleService.Small,
                            Padding = new Thickness(8, 2),
                            CornerRadius = new CornerRadius(10),
                            Foreground = FindBrush("EveWarningYellowBrush"),
                            Background = Brushes.Transparent,
                            BorderThickness = new Thickness(1),
                            BorderBrush = FindBrush("EveWarningYellowBrush"),
                            Tag = entry.Character,
                            Cursor = new global::Avalonia.Input.Cursor(
                                global::Avalonia.Input.StandardCursorType.Hand)
                        };
                        reauthBtn.Click += OnReauthCharacterClick;
                        Grid.SetColumn(reauthBtn, 1);
                        rowGrid.Children.Add(reauthBtn);
                    }

                    CharacterScopePanel.Children.Add(rowGrid);
                }
            }
        }

        private async void OnReauthCharacterClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                // Apply the current preset selection so ESI scopes are correct during re-auth
                string presetKey = GetSelectedEsiPresetKey();
                Settings.EsiScopePreset = presetKey;

                var dialog = new AddCharacterWindow();
                await dialog.ShowDialog(this);

                if (dialog.CharacterImported)
                    LoadCharacterScopeTable();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error re-authenticating: {ex}");
            }
        }

        private static IBrush FindBrush(string resourceKey)
        {
            return (IBrush?)Application.Current?.FindResource(resourceKey) ?? Brushes.Gray;
        }

        private sealed class CharacterScopeEntry
        {
            public string Name { get; set; } = string.Empty;
            public bool NeedsReauth { get; set; }
            public Common.Models.CCPCharacter? Character { get; set; }
        }

        private sealed class CharacterScopeGroupEntry
        {
            public string GroupName { get; set; } = string.Empty;
            public string PresetKey { get; set; } = string.Empty;
            public int CharacterCount { get; set; }
            public bool IsCurrentPreset { get; set; }
            public List<CharacterScopeEntry> Characters { get; set; } = new();
        }

        private void WireEvents()
        {
            // Search
            SearchBox.TextChanged += OnSearchTextChanged;
            SearchClearButton.Click += (_, _) => { SearchBox.Text = string.Empty; };

            // Sidebar navigation
            foreach (var sn in _sectionNames)
            {
                var sectionName = sn; // capture for closure
                _sectionMap[sn].NavButton.Click += (_, _) => SelectSection(sectionName);
            }

            // Buttons
            SaveButton.Click += OnSaveClick;
            CancelButton.Click += OnCancelClick;

            // Appearance
            ThemeCombo.SelectionChanged += OnThemeSelectionChanged;
            RestartNowButton.Click += OnRestartNowClick;
            OpenDataDirButton.Click += OnOpenDataDirClick;

            // Email — master toggle reveals/hides sub-panel
            SendMailToggle.IsCheckedChanged += (_, _) =>
                EmailOptionsPanel.IsVisible = SendMailToggle.IsChecked == true;
            EmailAuthToggle.IsCheckedChanged += (_, _) =>
                EmailAuthPanel.IsVisible = EmailAuthToggle.IsChecked == true;
            EmailProviderCombo.SelectionChanged += OnEmailProviderSelectionChanged;

            // Calendar — master toggle reveals/hides sub-panel
            CalendarEnabledToggle.IsCheckedChanged += (_, _) =>
                CalendarOptionsPanel.IsVisible = CalendarEnabledToggle.IsChecked == true;
            GoogleCalendarRadio.IsCheckedChanged += (_, _) => UpdateCalendarProviderPanels();
            OutlookCalendarRadio.IsCheckedChanged += (_, _) => UpdateCalendarProviderPanels();

            // Proxy — master toggle reveals/hides sub-panel
            UseProxyToggle.IsCheckedChanged += (_, _) =>
                ProxyPanel.IsVisible = UseProxyToggle.IsChecked == true;
            UseDefaultCredentialsButton.Click += (_, _) =>
            {
                SsoClientIdTextBox.Text = string.Empty;
                SsoClientSecretTextBox.Text = string.Empty;
            };

            // ESI scopes
            EsiPresetCombo.SelectionChanged += OnEsiPresetSelectionChanged;
            CustomizeScopesButton.Click += OnCustomizeScopesClick;
        }

        // --- Search ---

        private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
        {
            string query = (SearchBox.Text ?? string.Empty).Trim().ToLowerInvariant();
            SearchClearButton.IsVisible = !string.IsNullOrEmpty(query);

            if (string.IsNullOrEmpty(query))
            {
                // Show all sidebar buttons and restore active section
                foreach (var sn in _sectionNames)
                    _sectionMap[sn].NavButton.IsVisible = true;

                if (!string.IsNullOrEmpty(_activeSection))
                    SelectSection(_activeSection);
                return;
            }

            // Filter sidebar buttons by keyword match, auto-select first match
            string? firstMatch = null;
            foreach (var sn in _sectionNames)
            {
                var (_, navButton, keywords) = _sectionMap[sn];
                bool matches = keywords.Any(k => k.Contains(query));
                navButton.IsVisible = matches;

                if (matches && firstMatch == null)
                    firstMatch = sn;
            }

            if (firstMatch != null)
                SelectSection(firstMatch);
        }

        // --- Theme ---

        private void OnThemeSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            int selectedIndex = ThemeCombo.SelectedIndex;
            if (selectedIndex < 0 || selectedIndex >= ThemeManager.AvailableThemes.Count)
                return;

            string selectedTheme = ThemeManager.AvailableThemes[selectedIndex].Name;
            ThemeRestartPanel.IsVisible = selectedTheme != _initialTheme;
        }

        private async void OnRestartNowClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                bool confirmed = await ShowRestartConfirmation();
                if (!confirmed)
                    return;

                CollectSettings();
                await Settings.ImportAsync(_settings, true);
                Close();
                AppServices.ApplicationLifecycle.Restart();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error during restart: {ex}");
            }
        }

        private void PopulateBrowserCombo()
        {
            BrowserCombo.Items.Clear();

            var defaultItem = new ComboBoxItem { Content = Loc.Get("Settings.DefaultBrowser"), Tag = "" };
            BrowserCombo.Items.Add(defaultItem);

            var browsers = DetectBrowsers();
            foreach (var (name, path) in browsers)
                BrowserCombo.Items.Add(new ComboBoxItem { Content = name, Tag = path });

            string current = _settings.UI.CustomBrowserPath;
            if (string.IsNullOrWhiteSpace(current))
            {
                BrowserCombo.SelectedIndex = 0;
            }
            else
            {
                bool found = false;
                for (int i = 0; i < BrowserCombo.Items.Count; i++)
                {
                    if (BrowserCombo.Items[i] is ComboBoxItem item &&
                        string.Equals(item.Tag?.ToString(), current, StringComparison.OrdinalIgnoreCase))
                    {
                        BrowserCombo.SelectedIndex = i;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    var customItem = new ComboBoxItem { Content = System.IO.Path.GetFileName(current), Tag = current };
                    BrowserCombo.Items.Add(customItem);
                    BrowserCombo.SelectedIndex = BrowserCombo.Items.Count - 1;
                }
            }
        }

        private static List<(string Name, string Path)> DetectBrowsers()
        {
            var browsers = new List<(string, string)>();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var candidates = new[]
                {
                    ("Google Chrome", "/Applications/Google Chrome.app"),
                    ("Firefox", "/Applications/Firefox.app"),
                    ("Safari", "/Applications/Safari.app"),
                    ("Microsoft Edge", "/Applications/Microsoft Edge.app"),
                    ("Brave Browser", "/Applications/Brave Browser.app"),
                    ("Opera", "/Applications/Opera.app"),
                    ("Arc", "/Applications/Arc.app"),
                    ("Vivaldi", "/Applications/Vivaldi.app"),
                };
                foreach (var (name, path) in candidates)
                    if (System.IO.Directory.Exists(path))
                        browsers.Add((name, path));
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var candidates = new[]
                {
                    ("Google Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
                    ("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe"),
                    ("Microsoft Edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
                    ("Brave", @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe"),
                    ("Opera", @"C:\Program Files\Opera\opera.exe"),
                    ("Vivaldi", @"C:\Program Files\Vivaldi\Application\vivaldi.exe"),
                };
                foreach (var (name, path) in candidates)
                    if (System.IO.File.Exists(path))
                        browsers.Add((name, path));
            }
            else
            {
                var candidates = new[]
                {
                    ("Google Chrome", "google-chrome"),
                    ("Chromium", "chromium-browser"),
                    ("Firefox", "firefox"),
                    ("Brave", "brave-browser"),
                    ("Vivaldi", "vivaldi"),
                };
                foreach (var (name, cmd) in candidates)
                {
                    try
                    {
                        var proc = Process.Start(new ProcessStartInfo("which", cmd)
                        {
                            RedirectStandardOutput = true,
                            UseShellExecute = false,
                        });
                        string? output = proc?.StandardOutput.ReadLine();
                        proc?.WaitForExit();
                        if (proc?.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                            browsers.Add((name, output.Trim()));
                    }
                    catch { }
                }
            }

            return browsers;
        }

        private static void OnOpenDataDirClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                string path = AppServices.ApplicationPaths.DataDirectory;
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                    Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false });
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    Process.Start(new ProcessStartInfo("open", path) { UseShellExecute = false });
                else
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
                // Silently fail if directory cannot be opened
            }
        }

        // --- Email provider presets ---

        private void OnEmailProviderSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isUpdating)
                return;

            switch (EmailProviderCombo.SelectedIndex)
            {
                case 0: // Gmail
                    SmtpServerTextBox.Text = "smtp.gmail.com";
                    EmailPortNumber.Value = 587;
                    RequiresSslToggle.IsChecked = true;
                    break;
                case 1: // Outlook
                    SmtpServerTextBox.Text = "smtp-mail.outlook.com";
                    EmailPortNumber.Value = 587;
                    RequiresSslToggle.IsChecked = true;
                    break;
                case 2: // Yahoo
                    SmtpServerTextBox.Text = "smtp.mail.yahoo.com";
                    EmailPortNumber.Value = 465;
                    RequiresSslToggle.IsChecked = true;
                    break;
            }
        }

        // --- Calendar ---

        private void UpdateCalendarProviderPanels()
        {
            GoogleCalendarPanel.IsVisible = GoogleCalendarRadio.IsChecked == true;
            OutlookCalendarPanel.IsVisible = OutlookCalendarRadio.IsChecked == true;
        }

        // --- ESI Scopes ---

        private string GetSelectedEsiPresetKey()
        {
            int index = EsiPresetCombo.SelectedIndex;
            if (index < 0)
                return EsiScopePresets.FullMonitoring;

            if (index < EsiScopePresets.PresetKeys.Count)
                return EsiScopePresets.PresetKeys[index];

            return EsiScopePresets.Custom;
        }

        private void UpdateEsiDescription()
        {
            string presetKey = GetSelectedEsiPresetKey();

            if (presetKey == EsiScopePresets.Custom)
            {
                EsiPresetDescription.Text = EsiScopePresets.GetCustomDescription(
                    _settings.EsiCustomScopes);
            }
            else if (EsiScopePresets.PresetDescriptions.TryGetValue(presetKey, out string? desc))
            {
                EsiPresetDescription.Text = desc;
            }
            else
            {
                EsiPresetDescription.Text = string.Empty;
            }
        }

        private void OnEsiPresetSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isUpdating)
                return;

            UpdateEsiDescription();
            LoadCharacterScopeTable();
        }

        private async void OnCustomizeScopesClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                string presetKey = GetSelectedEsiPresetKey();
                HashSet<string> currentScopes;

                if (presetKey == EsiScopePresets.Custom && _settings.EsiCustomScopes.Count > 0)
                    currentScopes = new HashSet<string>(_settings.EsiCustomScopes);
                else
                    currentScopes = EsiScopePresets.GetScopesForPreset(presetKey);

                var editor = new EsiScopeEditorWindow(currentScopes);
                await editor.ShowDialog(this);

                if (!editor.DialogResult)
                    return;

                string detectedPreset = editor.SelectedPreset;
                _settings.EsiScopePreset = detectedPreset;

                _settings.EsiCustomScopes.Clear();
                if (detectedPreset == EsiScopePresets.Custom)
                {
                    foreach (string scope in editor.SelectedScopes)
                        _settings.EsiCustomScopes.Add(scope);
                }

                _isUpdating = true;
                for (int i = 0; i < EsiScopePresets.PresetKeys.Count; i++)
                {
                    if (EsiScopePresets.PresetKeys[i] == detectedPreset)
                    {
                        EsiPresetCombo.SelectedIndex = i;
                        break;
                    }
                }

                if (detectedPreset == EsiScopePresets.Custom)
                    EsiPresetCombo.SelectedIndex = EsiPresetCombo.Items.Count - 1;

                _isUpdating = false;
                UpdateEsiDescription();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error opening scope editor: {ex}");
            }
        }

        // --- Save / Cancel ---

        private void CollectSettings()
        {
            // Appearance
            if (BrowserCombo.SelectedItem is ComboBoxItem selectedBrowser)
                _settings.UI.CustomBrowserPath = selectedBrowser.Tag?.ToString() ?? string.Empty;
            else
                _settings.UI.CustomBrowserPath = string.Empty;

            int selectedThemeIndex = Math.Max(0, ThemeCombo.SelectedIndex);
            if (selectedThemeIndex < ThemeManager.AvailableThemes.Count)
            {
                string themeName = ThemeManager.AvailableThemes[selectedThemeIndex].Name;
                _settings.UI.ThemeName = themeName;
                ThemeManager.WriteThemePreference(themeName);
            }

            // Window Behavior — single MinimizeToTray toggle
            _settings.UI.MinimizeToTray = MinimizeToTrayToggle.IsChecked == true;
            if (TrayTooltipDisplayCombo.SelectedIndex >= 0)
                _settings.UI.SystemTrayTooltip.Display = (TrayTooltipDisplay)TrayTooltipDisplayCombo.SelectedIndex;

            // Notifications
            _settings.Notifications.ShowOSNotifications = OsNotificationsToggle.IsChecked == true;
            _settings.Notifications.PlaySoundOnSkillCompletion = PlaySoundToggle.IsChecked == true;

            // Email
            var n = _settings.Notifications;
            n.SendMailAlert = SendMailToggle.IsChecked == true;
            n.EmailSmtpServerProvider = EmailProviderCombo.SelectedIndex switch
            {
                0 => "Gmail",
                1 => "Outlook",
                2 => "Yahoo",
                3 => "Custom",
                _ => "Default"
            };
            n.EmailSmtpServerAddress = SmtpServerTextBox.Text ?? string.Empty;
            n.EmailPortNumber = (int)(EmailPortNumber.Value ?? 25);
            n.EmailServerRequiresSsl = RequiresSslToggle.IsChecked == true;
            n.EmailAuthenticationRequired = EmailAuthToggle.IsChecked == true;
            n.EmailAuthenticationUserName = EmailAuthUserTextBox.Text ?? string.Empty;
            n.EmailAuthenticationPassword = EmailAuthPasswordTextBox.Text ?? string.Empty;
            n.EmailFromAddress = EmailFromTextBox.Text ?? string.Empty;
            n.EmailToAddress = EmailToTextBox.Text ?? string.Empty;
            n.UseEmailShortFormat = EmailShortFormatToggle.IsChecked == true;

            // Calendar
            var cal = _settings.Calendar;
            cal.Enabled = CalendarEnabledToggle.IsChecked == true;
            cal.Provider = GoogleCalendarRadio.IsChecked == true
                ? CalendarProvider.Google
                : CalendarProvider.Outlook;
            cal.GoogleCalendarName = GoogleCalNameTextBox.Text ?? string.Empty;
            cal.GoogleEventReminder = (GoogleCalendarReminder)Math.Max(0, GoogleReminderCombo.SelectedIndex);
            cal.UseOutlookDefaultCalendar = OutlookDefaultCalCheckBox.IsChecked == true;
            cal.OutlookCustomCalendarPath = OutlookCalPathTextBox.Text ?? string.Empty;
            cal.UseReminding = CalendarRemindingCheckBox.IsChecked == true;
            cal.RemindingInterval = (int)(CalendarRemindingInterval.Value ?? 10);
            cal.UseAlternateReminding = CalendarAltRemindingCheckBox.IsChecked == true;
            cal.EarlyReminding = DateTime.Today.Add(CalendarEarlyTimePicker.SelectedTime ?? TimeSpan.FromHours(8));
            cal.LateReminding = DateTime.Today.Add(CalendarLateTimePicker.SelectedTime ?? TimeSpan.FromHours(20));
            cal.LastQueuedSkillOnly = CalendarLastQueuedOnlyCheckBox.IsChecked == true;

            // Data & Updates
            _settings.Updates.CheckEveLensVersion = CheckForUpdatesToggle.IsChecked == true;
            // A saved value is also a recorded answer — the startup opt-in ask never repeats
            _settings.Updates.AutoInstallUpdates = AutoInstallToggle.IsChecked == true
                ? AutoInstallUpdates.Automatic
                : AutoInstallUpdates.NotifyOnly;
            _settings.Updates.CheckTimeOnStartup = CheckTimeToggle.IsChecked == true;

            if (MarketPriceProviderCombo.SelectedItem is string provName)
                _settings.MarketPricer.ProviderName = provName;

            _settings.UI.PlanWindow.PlannedLearnedSkills =
                PlannedLearnedSkillsCombo.SelectedIndex == 1
                    ? PlannedLearnedSkills.Remove
                    : PlannedLearnedSkills.Keep;

            // Network
            _settings.Proxy.Enabled = UseProxyToggle.IsChecked == true;
            _settings.Proxy.Host = ProxyHostTextBox.Text ?? string.Empty;
            if (int.TryParse(ProxyPortTextBox.Text, out int port) && port >= 0 && port <= 65535)
                _settings.Proxy.Port = port;
            _settings.SSOClientID = (SsoClientIdTextBox.Text ?? string.Empty).Trim();
            _settings.SSOClientSecret = (SsoClientSecretTextBox.Text ?? string.Empty).Trim();

            // ESI Scopes
            string presetKey = GetSelectedEsiPresetKey();
            _settings.EsiScopePreset = presetKey;
            if (presetKey != EsiScopePresets.Custom)
                _settings.EsiCustomScopes.Clear();
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                CollectSettings();
                await Settings.ImportAsync(_settings, true);
                Close(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error saving settings: {ex}");
                Close(true);
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }

        private async Task<bool> ShowRestartConfirmation()
        {
            bool result = false;

            var restartBtn = new Button
            {
                Content = Loc.Get("Settings.Restart"),
                FontSize = FontScaleService.Body,
                Padding = new Thickness(12, 5),
                CornerRadius = new CornerRadius(12)
            };
            var cancelBtn = new Button
            {
                Content = Loc.Get("Action.Cancel"),
                FontSize = FontScaleService.Body,
                Padding = new Thickness(12, 5),
                CornerRadius = new CornerRadius(12)
            };

            var dialog = new Window
            {
                Title = Loc.Get("Settings.RestartEveLens"),
                Width = 420, Height = 170,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CanResize = false,
                Content = new DockPanel
                {
                    Margin = new Thickness(16),
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Margin = new Thickness(0, 12, 0, 0),
                            [DockPanel.DockProperty] = Dock.Bottom,
                            Children = { restartBtn, cancelBtn }
                        },
                        new TextBlock
                        {
                            Text = Loc.Get("Settings.RestartMessage"),
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = FontScaleService.Subheading,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };

            restartBtn.Click += (_, _) => { result = true; dialog.Close(); };
            cancelBtn.Click += (_, _) => { dialog.Close(); };

            await dialog.ShowDialog(this);
            return result;
        }
    }
}
