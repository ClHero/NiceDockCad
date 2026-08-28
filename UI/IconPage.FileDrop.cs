using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：Win32 文件拖放支持。
    /// <para>
    /// 背景：AllowsTransparency=True 的 Popup 是分层窗口（WS_EX_LAYERED），
    /// WPF 的 AllowDrop（OLE 拖放）在分层窗口上不生效，从桌面/资源管理器拖入文件会失败，
    /// 因此这里改用 DragAcceptFiles + WM_DROPFILES 在 Win32 层实现。
    /// </para>
    /// </summary>
    public partial class IconPage
    {
        #region Win32 文件拖放（解决 AllowsTransparency=True 的 Popup 不支持 OLE 拖放）

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
        private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, IntPtr lpszFile, uint cch);

        [DllImport("shell32.dll")]
        private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr hDrop);

        private const int WM_DROPFILES = 0x0233;

        private HwndSource? _fileDropHwndSource;

        /// <summary>
        /// 在 Popup 的 HwndSource 上注册 DragAcceptFiles，并挂钩 WM_DROPFILES 消息。
        /// </summary>
        private void SetupFileDropSupport()
        {
            try
            {
                _fileDropHwndSource = PresentationSource.FromVisual(RootBorder) as HwndSource;
                if (_fileDropHwndSource == null)
                {
                    // HwndSource 尚未就绪，延迟重试
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        var src = PresentationSource.FromVisual(RootBorder) as HwndSource;
                        if (src != null)
                        {
                            _fileDropHwndSource = src;
                            DragAcceptFiles(src.Handle, true);
                            src.AddHook(FileDropWndProc);
                        }
                    }));
                    return;
                }

                DragAcceptFiles(_fileDropHwndSource.Handle, true);
                _fileDropHwndSource.AddHook(FileDropWndProc);
                Debug.WriteLine("[IconPage] Win32 文件拖放已注册");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 注册文件拖放失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 清理 Win32 文件拖放注册。
        /// </summary>
        private void CleanupFileDropSupport()
        {
            try
            {
                if (_fileDropHwndSource != null)
                {
                    DragAcceptFiles(_fileDropHwndSource.Handle, false);
                    _fileDropHwndSource.RemoveHook(FileDropWndProc);
                    _fileDropHwndSource = null;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 清理文件拖放失败：{ex.Message}");
            }
        }

        /// <summary>
        /// WM_DROPFILES 消息处理：从 hDrop 提取文件路径列表，转发给 HandleFilesDropped。
        /// </summary>
        private IntPtr FileDropWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DROPFILES)
            {
                IntPtr hDrop = wParam;
                try
                {
                    var fileList = new List<string>();

                    // 查询文件数量
                    uint count = DragQueryFile(hDrop, 0xFFFFFFFF, IntPtr.Zero, 0);

                    for (uint i = 0; i < count; i++)
                    {
                        // 查询文件路径长度
                        uint len = DragQueryFile(hDrop, i, IntPtr.Zero, 0);
                        // 分配缓冲区（Unicode: 2 bytes/char + null terminator）
                        IntPtr buffer = Marshal.AllocHGlobal((int)(len + 1) * 2);
                        try
                        {
                            DragQueryFile(hDrop, i, buffer, len + 1);
                            string? path = Marshal.PtrToStringUni(buffer, (int)len);
                            if (!string.IsNullOrEmpty(path))
                                fileList.Add(path);
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(buffer);
                        }
                    }

                    if (fileList.Count > 0)
                    {
                        Debug.WriteLine($"[IconPage] WM_DROPFILES 收到 {fileList.Count} 个文件");
                        HandleFilesDropped(fileList.ToArray());
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] WM_DROPFILES 处理失败：{ex.Message}");
                }
                finally
                {
                    DragFinish(hDrop);
                }
                handled = true;
            }
            return IntPtr.Zero;
        }
        #endregion
    }
}
