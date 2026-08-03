using System.Windows;

namespace NiceDockCad.Dialogs
{
    public partial class ConfirmDialog : Window
    {
        public bool IsConfirmed { get; private set; } = false;

        public ConfirmDialog(string title, string message)
        {
            InitializeComponent();
            TxtTitle.Text = title;
            TxtMessage.Text = message;
            Owner = Application.Current.MainWindow;
        }

        /// <summary>
        /// 静态便捷方法，全项目通用
        /// </summary>
        public static bool Show(string title, string message)
        {
            var dialog = new ConfirmDialog(title, message);
            dialog.ShowDialog();
            return dialog.IsConfirmed;
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            IsConfirmed = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            IsConfirmed = false;
            Close();
        }
    }
}