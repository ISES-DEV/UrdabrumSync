using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace UrdabrumSync.Views
{
    public partial class PlayniteDialogHost : UserControl
    {
        public PlayniteDialogHost(string title, UserControl content)
        {
            InitializeComponent();
            TitleText.Text = title ?? string.Empty;
            BodyContent.Content = content;
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            var window = Window.GetWindow(this);
            if (window != null)
            {
                window.WindowState = WindowState.Minimized;
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Window.GetWindow(this)?.Close();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                return;
            }

            Window.GetWindow(this)?.DragMove();
        }
    }
}
