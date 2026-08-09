using System.Windows;

namespace NiceDockCad.Dialogs
{
    public partial class ConfirmDialog : Window
    {
        public bool IsConfirmed { get; private set; } = false;

        public ConfirmDialog(string title, string message, bool showCancel = true)
        {
            InitializeComponent();
            TxtTitle.Text = title;
            TxtMessage.Text = message;
            Owner = Application.Current.MainWindow;

            // 单按钮模式（用于信息/错误提示）：隐藏"取消"，确认按钮居中且去掉右侧间距
            if (!showCancel)
            {
                BtnCancel.Visibility = Visibility.Collapsed;
                BtnConfirm.Margin = new Thickness(0);
            }
        }

        /// <summary>
        /// 静态便捷方法，全项目通用
        /// </summary>
        /// <param name="showCancel">是否显示"取消"按钮。信息/错误提示传 false，确认型操作保持默认 true。</param>
        public static bool Show(string title, string message, bool showCancel = true)
        {
            var dialog = new ConfirmDialog(title, message, showCancel);
            // 指定 Owner 后配合 CenterOwner，多显示器下会跟随主界面所在屏幕弹出，
            // 而不是固定居中到主屏；解析失败时不设置，行为与此前一致。
            Core.Helpers.DialogOwnerHelper.ApplyOwner(dialog);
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