using System.Text;
using System.Windows;
using NiceDockCad.Dialogs;

namespace NiceDockCad.Core.ErrorHandling
{
    /// <summary>
    /// 全局错误展示器（集中展示收集到的错误，无多余UI）
    /// </summary>
    public static class ErrorPresenter
    {
        /// <summary>
        /// 展示所有收集的错误（仅在存在错误时弹窗）
        /// </summary>
        public static void ShowIfHasErrors()
        {
            var errors = ErrorCollector.GetAllErrors();
            if (errors.Count == 0) return;

            StringBuilder sb = new();
            sb.AppendLine("以下页面加载失败：");
            foreach (var error in errors)
            {
                sb.AppendLine($"- {error}");
            }
            sb.AppendLine("\n失败的页面已从界面移除，请检查配置文件。");

            ConfirmDialog.Show("加载警告", sb.ToString(), showCancel: false);
            ErrorCollector.Clear(); // 展示后清空，避免重复提示
        }
    }
}