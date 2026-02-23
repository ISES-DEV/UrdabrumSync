using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using UrdabrumSync.Models.Snapshot;
using UrdabrumSync.Services;
using UrdabrumSync.ViewModels;

namespace UrdabrumSync.Views
{
    public partial class ConflictPopupWindow : UserControl
    {
        private sealed class ConflictRow
        {
            public ConflictItemV1 Conflict { get; set; }
            public string GameName { get; set; }
            public string Problem { get; set; }
            public string RemoteDevice { get; set; }
        }

        private readonly SyncCoordinator coordinator;
        private List<ConflictRow> allRows = new List<ConflictRow>();
        private readonly HashSet<string> selectedGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> selectedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Popup activeFilterPopup;

        public ConflictPopupWindow(SyncCoordinator coordinator)
        {
            this.coordinator = coordinator;
            InitializeComponent();
            Reload();
        }

        private void KeepLocal_Click(object sender, RoutedEventArgs e)
        {
            ApplySelected(ConflictAction.KeepLocal);
        }

        private void KeepRemote_Click(object sender, RoutedEventArgs e)
        {
            ApplySelected(ConflictAction.KeepRemote);
        }

        private void UseNewest_Click(object sender, RoutedEventArgs e)
        {
            ApplySelected(ConflictAction.UseNewest);
        }

        private void DecideLater_Click(object sender, RoutedEventArgs e)
        {
            ApplySelected(ConflictAction.DecideLater);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            Reload();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Window.GetWindow(this)?.Close();
        }

        private void ApplySelected(ConflictAction action)
        {
            var selected = (ConflictsGrid.SelectedItem as ConflictRow)?.Conflict;
            if (selected == null)
            {
                MessageBox.Show(Window.GetWindow(this), "Select one conflict first.", "UrdabrumSync", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var changed = coordinator.ApplyConflictAction(selected, action, ApplyToSimilarCheck.IsChecked == true);
            if (changed == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "No conflict rows changed.", "UrdabrumSync", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            Reload();
        }

        private void Reload()
        {
            var conflicts = coordinator.GetConflicts(includeResolved: false);
            var rows = new System.Collections.Generic.List<ConflictRow>();
            foreach (var conflict in conflicts)
            {
                var game = coordinator.GetConflictGameDisplayInfo(conflict);
                rows.Add(new ConflictRow
                {
                    Conflict = conflict,
                    GameName = game?.GameName ?? "Unknown game",
                    Problem = BuildProblemText(conflict),
                    RemoteDevice = FormatRemoteDevice(conflict)
                });
            }

            allRows = rows;
            SummaryText.Text = $"Rows: {conflicts.Count} | Pending: {coordinator.PendingConflictCount}";
            ApplyFilters();
        }

        private static string BuildProblemText(ConflictItemV1 conflict)
        {
            if (conflict == null)
            {
                return "Conflict";
            }

            if (string.Equals(conflict.Domain, "Identity", StringComparison.OrdinalIgnoreCase))
            {
                return "Possible wrong key or ambiguous game identity";
            }

            if (!string.IsNullOrWhiteSpace(conflict.FieldName))
            {
                return $"Different values for {conflict.FieldName}";
            }

            return "Different values detected";
        }

        private static string ValueOrPlaceholder(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "<empty>" : value;
        }

        private static string FormatRemoteDevice(ConflictItemV1 conflict)
        {
            if (conflict == null)
            {
                return "Unknown device";
            }

            if (!string.IsNullOrWhiteSpace(conflict.RemoteDeviceName))
            {
                return conflict.RemoteDeviceName;
            }

            if (!string.IsNullOrWhiteSpace(conflict.RemoteDeviceId))
            {
                return conflict.RemoteDeviceId;
            }

            return "Unknown device";
        }

        private void UpdateRemoteDeviceTag(ConflictItemV1 conflict)
        {
            var label = FormatRemoteDevice(conflict);
            RemoteDeviceTagText.Text = label;
        }

        private void ClearDetail()
        {
            GameIconImage.Source = null;
            GameNameText.Text = "No conflict selected";
            ProblemText.Text = string.Empty;
            ConflictKeyText.Text = string.Empty;
            LocalValueText.Text = string.Empty;
            RemoteValueText.Text = string.Empty;
            LocalTimestampText.Text = string.Empty;
            RemoteTimestampText.Text = string.Empty;
            RemoteDeviceTagText.Text = "Unknown device";
            FieldNameText.Text = string.Empty;
            LocalNewerBadge.Visibility = Visibility.Collapsed;
            RemoteNewerBadge.Visibility = Visibility.Collapsed;
        }

        private void ConflictsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selected = ConflictsGrid.SelectedItem as ConflictRow;
            if (selected?.Conflict == null)
            {
                ClearDetail();
                return;
            }

            var conflict = selected.Conflict;
            var game = coordinator.GetConflictGameDisplayInfo(conflict);
            GameNameText.Text = !string.IsNullOrWhiteSpace(game?.GameName) ? game.GameName : selected.GameName;
            ProblemText.Text = BuildProblemText(conflict);
            ConflictKeyText.Text = $"Domain: {conflict.Domain} | Field: {conflict.FieldName} | Key: {conflict.CanonicalGameKey} | Remote device: {FormatRemoteDevice(conflict)}";
            LocalValueText.Text = ValueOrPlaceholder(coordinator.FormatConflictValueForDisplay(conflict, useRemoteValue: false));
            RemoteValueText.Text = ValueOrPlaceholder(coordinator.FormatConflictValueForDisplay(conflict, useRemoteValue: true));
            LocalTimestampText.Text = $"Actual timestamp: {conflict.LocalTimestampUtc:yyyy-MM-dd HH:mm:ss} UTC";
            RemoteTimestampText.Text = $"New timestamp: {conflict.RemoteTimestampUtc:yyyy-MM-dd HH:mm:ss} UTC | Source: {FormatRemoteDevice(conflict)}";
            UpdateRemoteDeviceTag(conflict);
            FieldNameText.Text = !string.IsNullOrWhiteSpace(conflict.FieldName) ? conflict.FieldName : "(unknown field)";
            var localIsNewer = conflict.LocalTimestampUtc > conflict.RemoteTimestampUtc;
            var remoteIsNewer = conflict.RemoteTimestampUtc > conflict.LocalTimestampUtc;
            LocalNewerBadge.Visibility = localIsNewer ? Visibility.Visible : Visibility.Collapsed;
            RemoteNewerBadge.Visibility = remoteIsNewer ? Visibility.Visible : Visibility.Collapsed;
            SetIcon(game?.IconPath);
        }

        private void GameFilter_Click(object sender, RoutedEventArgs e)
        {
            var values = allRows
                .Where(r => selectedFields.Count == 0 || selectedFields.Contains(r.Conflict?.FieldName ?? string.Empty))
                .Select(r => r.GameName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x)
                .ToList();
            OpenFilterMenu(sender as Button, values, selectedGames);
        }

        private void FieldFilter_Click(object sender, RoutedEventArgs e)
        {
            var values = allRows
                .Where(r => selectedGames.Count == 0 || selectedGames.Contains(r.GameName ?? string.Empty))
                .Select(r => r.Conflict?.FieldName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x)
                .ToList();
            OpenFilterMenu(sender as Button, values, selectedFields);
        }

        private void OpenFilterMenu(Button sourceButton, List<string> values, HashSet<string> selected)
        {
            if (sourceButton == null || values == null)
            {
                return;
            }

            if (activeFilterPopup != null)
            {
                activeFilterPopup.IsOpen = false;
                activeFilterPopup = null;
            }

            var popup = new Popup
            {
                PlacementTarget = sourceButton,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true
            };

            var root = new Border
            {
                Width = 360,
                MaxHeight = 420,
                Padding = new Thickness(8),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E1F24")),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0)
            };

            var panel = new DockPanel();
            root.Child = panel;

            var search = new TextBox
            {
                Margin = new Thickness(0, 0, 0, 8)
            };
            DockPanel.SetDock(search, Dock.Top);
            panel.Children.Add(search);

            var buttonRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };
            DockPanel.SetDock(buttonRow, Dock.Bottom);
            panel.Children.Add(buttonRow);

            var optionsPanel = new StackPanel();
            var optionsScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = optionsPanel
            };
            panel.Children.Add(optionsScroll);

            var useAll = selected.Count == 0;
            var checkboxes = new List<CheckBox>();
            foreach (var value in values)
            {
                var cb = new CheckBox
                {
                    Content = value,
                    IsChecked = useAll || selected.Contains(value),
                    Margin = new Thickness(0, 2, 0, 2),
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EAF3FF"))
                };
                checkboxes.Add(cb);
                optionsPanel.Children.Add(cb);
            }

            search.TextChanged += (s, e) =>
            {
                var text = (search.Text ?? string.Empty).Trim();
                foreach (var cb in checkboxes)
                {
                    var value = cb.Content as string ?? string.Empty;
                    cb.Visibility = string.IsNullOrWhiteSpace(text) || value.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
            };

            var selectAllButton = new Button { Content = "All", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 2, 8, 2) };
            selectAllButton.Click += (s, e) =>
            {
                foreach (var cb in checkboxes.Where(c => c.Visibility == Visibility.Visible))
                {
                    cb.IsChecked = true;
                }
            };
            buttonRow.Children.Add(selectAllButton);

            var clearButton = new Button { Content = "None", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 2, 8, 2) };
            clearButton.Click += (s, e) =>
            {
                foreach (var cb in checkboxes.Where(c => c.Visibility == Visibility.Visible))
                {
                    cb.IsChecked = false;
                }
            };
            buttonRow.Children.Add(clearButton);

            var applyButton = new Button { Content = "Apply", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 2, 10, 2) };
            applyButton.Click += (s, e) =>
            {
                var picked = new HashSet<string>(
                    checkboxes.Where(c => c.IsChecked == true).Select(c => c.Content as string ?? string.Empty),
                    StringComparer.OrdinalIgnoreCase);

                if (picked.Count == values.Count)
                {
                    picked.Clear();
                }

                selected.Clear();
                selected.UnionWith(picked);
                ApplyFilters();
                popup.IsOpen = false;
                activeFilterPopup = null;
            };
            buttonRow.Children.Add(applyButton);

            var cancelButton = new Button { Content = "Cancel", Padding = new Thickness(10, 2, 10, 2) };
            cancelButton.Click += (s, e) =>
            {
                popup.IsOpen = false;
                activeFilterPopup = null;
            };
            buttonRow.Children.Add(cancelButton);

            popup.Child = root;
            activeFilterPopup = popup;
            popup.IsOpen = true;
            search.Focus();
        }

        private void ApplyFilters()
        {
            var filtered = allRows
                .Where(r =>
                    (selectedGames.Count == 0 || selectedGames.Contains(r.GameName ?? string.Empty)) &&
                    (selectedFields.Count == 0 || selectedFields.Contains(r.Conflict?.FieldName ?? string.Empty)))
                .ToList();

            ConflictsGrid.ItemsSource = filtered;
            var hasRows = filtered.Count > 0;
            EmptyStatePanel.Visibility = hasRows ? Visibility.Collapsed : Visibility.Visible;
            ConflictsGrid.Visibility = hasRows ? Visibility.Visible : Visibility.Collapsed;
            if (hasRows)
            {
                ConflictsGrid.SelectedIndex = 0;
            }
            else
            {
                ClearDetail();
            }
        }

        private void SetIcon(string iconPath)
        {
            GameIconImage.Source = null;
            if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
            {
                return;
            }

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(iconPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                GameIconImage.Source = bitmap;
            }
            catch
            {
            }
        }
    }
}
