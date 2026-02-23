using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace UrdabrumSync.Views
{
    public partial class FilterSelectorWindow : Window
    {
        private sealed class OptionItem : INotifyPropertyChanged
        {
            private bool isChecked;

            public string Value { get; set; }

            public bool IsChecked
            {
                get => isChecked;
                set
                {
                    if (isChecked == value)
                    {
                        return;
                    }

                    isChecked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                }
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }

        private readonly ObservableCollection<OptionItem> options;
        private readonly ICollectionView optionsView;

        public HashSet<string> SelectedValues { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public FilterSelectorWindow(string title, IEnumerable<string> values, HashSet<string> selected)
        {
            InitializeComponent();
            Title = title ?? "Filter";

            var list = values?.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v).ToList()
                       ?? new List<string>();
            var useAll = selected == null || selected.Count == 0;

            options = new ObservableCollection<OptionItem>(
                list.Select(v => new OptionItem
                {
                    Value = v,
                    IsChecked = useAll || selected.Contains(v)
                }));

            optionsView = CollectionViewSource.GetDefaultView(options);
            OptionsListBox.ItemsSource = optionsView;
        }

        private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            var text = (SearchBox.Text ?? string.Empty).Trim();
            optionsView.Filter = o =>
            {
                var item = o as OptionItem;
                if (item == null)
                {
                    return false;
                }

                return string.IsNullOrWhiteSpace(text) ||
                       item.Value.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            };
            optionsView.Refresh();
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in options)
            {
                item.IsChecked = true;
            }
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in options)
            {
                item.IsChecked = false;
            }
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            var picked = new HashSet<string>(
                options.Where(o => o.IsChecked).Select(o => o.Value),
                StringComparer.OrdinalIgnoreCase);

            if (picked.Count == options.Count)
            {
                picked.Clear();
            }

            SelectedValues = picked;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
