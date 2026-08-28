using System.Reflection;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 程序集元信息 —— 版本号的<b>唯一</b>读取入口。
    /// <para>
    /// 版本只允许在 <c>NiceDockCad.csproj</c> 的 <c>&lt;Version&gt;</c> 声明一处
    /// （AssemblyVersion / FileVersion 由 SDK 自动派生），运行时统一经 <see cref="Version"/> 读取，
    /// 设置界面、反馈问卷、启动日志三处显示天然一致，不会出现某处忘记改版本的漂移。
    /// </para>
    /// </summary>
    public static class AppInfo
    {
        /// <summary>
        /// 程序版本（如 "1.0.3.0"）。
        /// 读取程序集 <c>AssemblyVersion</c>；csproj 的 <c>&lt;Version&gt;</c> 若为三段（如 1.0.3），
        /// 这里用 <see cref="System.Version.ToString(int)"/> 补足到 4 段，保证显示格式稳定。
        /// </summary>
        public static string Version
        {
            get
            {
                try
                {
                    var ver = Assembly.GetExecutingAssembly().GetName().Version;
                    return ver?.ToString(4) ?? "未知";
                }
                catch
                {
                    return "未知";
                }
            }
        }
    }
}
