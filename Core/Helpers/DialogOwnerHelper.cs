using System.Windows;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 对话框宿主（Owner）解析器。
    /// <para>
    /// 背景：WPF 的 <c>WindowStartupLocation.CenterScreen</c> 永远以<b>主显示器</b>为基准居中。
    /// 在多显示器场景下，若主界面被拖到副屏，未设 Owner 的对话框仍会弹到主屏，造成割裂。
    /// 正确做法是「设置 Owner + CenterOwner」，让对话框天然跟随宿主窗口所在的屏幕，
    /// 无需任何 Win32 或屏幕坐标计算——屏幕拓扑相关逻辑仍只集中在 MonitorService。
    /// </para>
    /// <para>
    /// 本类只负责「找一个合适的父窗口」，任何不确定的情况一律返回 null，
    /// 此时 CenterOwner 会自动退化为 CenterScreen，与改动前行为一致，保证零回归。
    /// </para>
    /// </summary>
    public static class DialogOwnerHelper
    {
        /// <summary>
        /// 解析对话框应使用的 Owner：优先当前活动窗口，其次应用主窗口。
        /// </summary>
        /// <param name="exclude">需排除的窗口（通常为对话框自身，避免自引用）</param>
        /// <returns>可用的父窗口；无法确定时返回 null（调用方保持默认行为）</returns>
        public static Window? Resolve(Window? exclude = null)
        {
            var app = Application.Current;
            if (app == null) return null;

            // 1) 优先当前活动窗口：从图标页/子对话框中弹出的确认框会就近跟随
            foreach (Window w in app.Windows)
            {
                if (ReferenceEquals(w, exclude)) continue;
                if (!w.IsLoaded || !w.IsActive) continue;
                return w;
            }

            // 2) 回退主窗口（主界面），它才是决定"当前在哪块屏"的那个窗口
            var main = app.MainWindow;
            if (main == null || ReferenceEquals(main, exclude) || !main.IsLoaded) return null;
            return main;
        }

        /// <summary>
        /// 为对话框安全地设置 Owner：解析失败时不设置，退化为原有居中行为。
        /// </summary>
        public static void ApplyOwner(Window dialog)
        {
            if (dialog == null) return;
            var owner = Resolve(dialog);
            if (owner != null) dialog.Owner = owner;
        }
    }
}
