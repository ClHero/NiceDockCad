using NiceDockCad.Core.Helpers;
using System.Diagnostics;
using System.IO;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：把文件/文件夹删除到回收站（走 Shell 的 SHFileOperation，与资源管理器行为一致）。
    /// 与主文件仅通过参数通信，无共享状态，可独立阅读。
    /// </summary>
    public partial class IconPage
    {
        #region Win32 文件删除到回收站（SHFileOperation + FOF_ALLOWUNDO）
        // ★ SHFILEOPSTRUCT / SHFileOperation / FO_*/FOF_* 常量统一取用 NativeMethods，
        //   此前本文件与 Core/Helpers/NativeMethods.cs 各存一份，任一侧修正另一侧会漏掉。

        /// <summary>
        /// 将文件/文件夹发送到回收站（与资源管理器 Delete 行为一致）。
        /// </summary>
        private static bool SendToRecycleBin(string path)
        {
            try
            {
                // SHFileOperation 要求路径以双 null 结尾
                var op = new NativeMethods.SHFILEOPSTRUCT
                {
                    wFunc = NativeMethods.FO_DELETE,
                    pFrom = path + '\0' + '\0',
                    // NativeMethods 的 FOF_* 是 uint，而结构体字段是 ushort，需显式窄化
                    fFlags = (ushort)(NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT),
                };
                int hr = NativeMethods.SHFileOperation(ref op);
                if (hr != 0)
                {
                    Debug.WriteLine($"[IconPage] SHFileOperation 失败，HRESULT=0x{hr:X8}，路径：{path}");
                    return false;
                }
                return !File.Exists(path) && !Directory.Exists(path);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] SendToRecycleBin 异常：{ex.Message}");
                return false;
            }
        }
        #endregion
    }
}
