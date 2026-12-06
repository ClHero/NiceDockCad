using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinBrush = System.Windows.Media.Brushes;
using WinImage = System.Windows.Controls.Image;
using WinPoint = System.Windows.Point;
using WinProcess = System.Diagnostics.Process;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;
// ★ #10：Win32 声明已收拢到 NativeMethods；partial class 的 using 是【按文件】生效的，
//   故本分部必须单独静态导入，才能与 IconPage.KeyboardHook.cs 共享同一组符号。
using static NiceDockCad.Core.Helpers.NativeMethods;
using RECT = NiceDockCad.Core.Helpers.NativeMethods.HookRECT;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：QuickLook 空格预览桥接（命名管道）。
    /// <para>
    /// 选中文件后按空格 → 经 QuickLook 官方命名管道发 Toggle 让它弹出预览浮层，
    /// 并兜底强制置顶（旧版 QuickLook 不解析 top 选项）。QuickLook 未运行时静默无操作。
    /// </para>
    /// </summary>
    public partial class IconPage
    {
        #region QuickLook 空格预览桥接（命名管道）
        /// <summary>已解析的 QuickLook 管道名缓存；连接失败置 null 以便下次重新探测。</summary>
        private static string? _quickLookPipeNameCache;

        /// <summary>
        /// 解析 QuickLook 的命名管道名。
        /// 优先枚举真实管道（\\.\pipe\ 下以 "QuickLook.App.Pipe." 开头的项），
        /// 以兼容 QuickLook 以 Store/提权方式运行导致 SID 与当前进程不同的情形；
        /// 枚举失败/无匹配再回退到按当前用户 SID 推导（与 QuickLook 源码同公式）。
        /// 注意：探测管道名用「枚举目录」而非 File.Exists（后者会挂死 QuickLook 管道）。
        /// </summary>
        private static string ResolveQuickLookPipeName()
        {
            if (_quickLookPipeNameCache != null) return _quickLookPipeNameCache;
            try
            {
                foreach (var p in Directory.EnumerateFiles(@"\\.\pipe\", "QuickLook.App.Pipe.*"))
                {
                    string? name = Path.GetFileName(p);
                    if (!string.IsNullOrEmpty(name) && name.StartsWith("QuickLook.App.Pipe.", StringComparison.Ordinal))
                    {
                        _quickLookPipeNameCache = name;
                        return name;
                    }
                }
            }
            catch { /* 枚举失败则回退 SID 推导 */ }

            // 回退：按当前进程用户 SID 推导
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            _quickLookPipeNameCache = "QuickLook.App.Pipe." + (sid ?? string.Empty);
            return _quickLookPipeNameCache;
        }

        /// <summary>
        /// 通过 QuickLook 的命名管道发送预览指令（桥接 QuickLook 自带预览浮层）。
        /// 协议（QuickLook PipeServerManager.cs）：单行 UTF-8，格式 "命令|路径|选项"，\r\n 结尾（WriteLine 自带）。
        /// 关键点：QuickLook 的 Invoke 命令会**丢弃**第三个参数（options），即 Invoke|路径|top 的 top 不生效、
        /// 预览窗不会置顶，会被本应用 Topmost 弹窗盖住（看似「发了却没预览」）。
        /// 只有 Toggle 命令会把 options 传给 InvokePreviewWithOption，并在 cli.Has("top") 时设置
        /// _viewerWindow.Topmost = true。因此「打开」必须用 Toggle|路径|top（而非 Invoke），预览窗才能浮到弹窗之上。
        /// ⚠️ 但该 top 选项仅新版（GitHub master/较新 release）支持：**Microsoft Store 等旧版 QuickLook 不解析它**，
        /// 预览窗仍以普通 z 序打开、被 Topmost 弹窗整窗盖住。故发送成功后还有 TryForceQuickLookTopmost()
        /// 兜底：自行定位 QL 预览窗并 SetWindowPos 强制置顶（版本无关）。
        ///   - open=true  ：发 Toggle|路径|top —— 唤起预览并强制置顶。
        ///   - open=false ：发 Close —— 关闭预览（Close 命令忽略路径与 options，仅关当前预览窗）。
        /// 命令字须为完整命名空间串（"QuickLook.App.PipeMessages.Toggle" / "...Close"）。
        /// 若 QuickLook 未运行（找不到管道/连接超时），静默忽略——不打开文件、保持选中。
        /// </summary>
        private static void QuickLookPreview(string path, bool open)
        {
            string? pipeName = ResolveQuickLookPipeName();
            if (string.IsNullOrEmpty(pipeName)) return;

            // 打开必须用 Toggle（带 top 选项才置顶）；Invoke 会丢弃 options 导致不置顶被遮挡。
            string command = open ? "QuickLook.App.PipeMessages.Toggle" : "QuickLook.App.PipeMessages.Close";
            string options = open ? "top" : string.Empty; // 新版 QL 解析 top 直接置顶；旧版忽略（走下方兜底）
            bool sent = false;
            try
            {
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    client.Connect(500); // 已运行则立即连上；未运行抛 TimeoutException，快速失败
                    using (var writer = new StreamWriter(client) { AutoFlush = true })
                    {
                        writer.WriteLine($"{command}|{path}|{options}");
                    }
                }
                sent = true;
                QlDiag($"管道发送成功：pipe={pipeName}；msg={command}|{path}|{options}");
            }
            catch (Exception ex)
            {
                _quickLookPipeNameCache = null; // 连接失败，下次按键重新探测（兼容 QuickLook 后启动）
                QlDiag($"管道发送失败：pipe={pipeName}；msg={command}|{path}|{options}；{ex.GetType().Name}: {ex.Message}");
                // QuickLook 未运行或连接失败：静默放弃，空格无任何副作用。
                return;
            }

            // ★ 版本无关兜底：旧版 QuickLook（如 Microsoft Store 版）不解析 top 选项，预览窗不置顶，
            //   会被本应用 Topmost 弹窗整窗盖住（消息送达、预览已弹却完全看不见）。
            //   自行定位 QuickLook 预览窗并 SetWindowPos 强制置顶；SWP_NOACTIVATE 不抢键盘焦点，
            //   本应用的空格开关（低层钩子 + _qlPreviewOpen 状态机）继续生效。新版 QL 已靠 top 置顶，此步幂等无害。
            if (open && sent)
                TryForceQuickLookTopmost();
        }

        /// <summary>
        /// 版本无关兜底：发送 Toggle 后轮询定位 QuickLook 进程的可见预览窗（WPF 顶层窗口，类名前缀 HwndWrapper[），
        /// 用 SetWindowPos(HWND_TOPMOST) 强制置顶——旧版 QuickLook（如 Microsoft Store 版）不解析管道的 top 选项，
        /// 预览窗不置顶会被本应用 Topmost 弹窗整窗盖住（管道消息送达、预览已弹出却完全看不见）。
        /// SWP_NOACTIVATE 保证不抢键盘焦点 → 本应用的空格开关（低层钩子 + _qlPreviewOpen）继续生效。
        /// 找到即置顶并返回；约 3 秒仍无可见窗口则记诊断日志（说明 QL 根本没开窗：路径被过滤/版本问题/插件失败）。
        /// </summary>
        private static void TryForceQuickLookTopmost()
        {
            System.Collections.Generic.List<int> pids = GetQuickLookPids();
            if (pids.Count == 0)
            {
                QlDiag("强制置顶：未找到 QuickLook 进程（管道刚发送成功却无进程？）");
                return;
            }

            // 阶段1：QL 在其 UI 线程异步开窗（管道消息 → BeginInvoke → 插件加载 → Show），
            //        轮询等待其出现；首次加载插件可能较慢，最多约 3 秒（30×100ms）。
            IntPtr hwnd = IntPtr.Zero;
            for (int attempt = 0; attempt < 30 && hwnd == IntPtr.Zero; attempt++)
            {
                System.Threading.Thread.Sleep(100);
                hwnd = FindQuickLookViewWindow(pids);
            }
            if (hwnd == IntPtr.Zero)
            {
                QlDiag("强制置顶：约 3 秒内未发现 QuickLook 可见预览窗（预览可能未被 QL 打开：路径被过滤/版本不支持/插件失败）");
                return;
            }

            GetWindowRect(hwnd, out RECT rc);
            int exStyle = unchecked((int)GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64());
            bool wasTopmost = (exStyle & WS_EX_TOPMOST) != 0;
            ForceQlWindowTopmost(hwnd);
            QlDiag($"强制置顶 QuickLook 预览窗：hwnd=0x{hwnd.ToString("X")}；rect=({rc.Left},{rc.Top})-({rc.Right},{rc.Bottom})；原本已置顶={wasTopmost}");

            // 阶段2：开窗后约 2 秒内每 200ms 重申置顶。只置顶一次会"时灵时不灵"：
            //        QL 显示预览后仍有异步布局/尺寸调整（文本按内容二次排版、图片即开即定型），
            //        其内部 SetWindowPos 或本应用弹窗的激活重排都可能把 QL 窗重新压回弹窗之下——
            //        这正是「txt 预览偶尔被遮挡、图片一直正常」的根因。持续重申保证我们落在最后。
            for (int i = 0; i < 10; i++)
            {
                System.Threading.Thread.Sleep(200);
                IntPtr cur = FindQuickLookViewWindow(pids);
                if (cur == IntPtr.Zero) return; // 预览已关闭
                ForceQlWindowTopmost(cur);
            }
        }

        /// <summary>把 QuickLook 预览窗强制置顶（不激活、不抢焦点、不改位置尺寸）。幂等，可反复调用。</summary>
        private static void ForceQlWindowTopmost(IntPtr hwnd)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        /// <summary>枚举顶层窗口，找属于 QuickLook 进程且可见的 WPF 窗口（类名前缀 HwndWrapper[）。找到返回句柄，否则 IntPtr.Zero。</summary>
        private static IntPtr FindQuickLookViewWindow(System.Collections.Generic.List<int> quickLookPids)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
            {
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (quickLookPids.Contains((int)pid) && IsWindowVisible(hWnd))
                {
                    var sb = new System.Text.StringBuilder(256);
                    GetClassName(hWnd, sb, 256);
                    if (sb.ToString().StartsWith("HwndWrapper[", System.StringComparison.Ordinal))
                    {
                        found = hWnd;
                        return false; // 找到即停止枚举
                    }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>取所有 QuickLook 进程的 Id（进程不存在返回空列表）。</summary>
        private static System.Collections.Generic.List<int> GetQuickLookPids()
        {
            var pids = new System.Collections.Generic.List<int>();
            try
            {
                foreach (var p in WinProcess.GetProcessesByName("QuickLook"))
                {
                    try { pids.Add(p.Id); } catch { }
                }
            }
            catch { }
            return pids;
        }

        /// <summary>
        /// QuickLook 预览打开：抑制弹窗「鼠标离开自动隐藏」（鼠标可自由移到预览窗上滚动/缩放，iconpage 不消失），
        /// 并启动后台监视——当 QL 预览窗真正消失（用户在 QL 侧按 Esc/空格关闭，本应用收不到通知）时，
        /// 自动解除抑制并恢复正常的延迟自动隐藏。阶段1（100ms×30≈3s）等 QL 异步开窗出现；
        /// 阶段2（400ms 轮询）连续 2 次无可见 QL 窗口（≈800ms）才判定关闭——防 QL「关旧窗→开新窗」间隙误判。
        /// </summary>
        private void BeginQlHold()
        {
            _qlHoldOpen = true;
            CancelCloseDelay(); // 若正在延迟关闭倒计时，立即取消（与 MouseEnter 同语义）
            int gen = ++_qlHoldGeneration;

            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    System.Collections.Generic.List<int> pids = GetQuickLookPids();
                    if (pids.Count == 0)
                    {
                        QlDiag("QL持有监视：无 QuickLook 进程 → 解除抑制");
                        ReleaseQlHold(gen);
                        return;
                    }

                    // 阶段1：等待预览窗出现（QL 异步开窗，最多约 3 秒）
                    bool appeared = false;
                    for (int i = 0; i < 30 && gen == _qlHoldGeneration && _qlHoldOpen && !IsDisposed; i++)
                    {
                        if (FindQuickLookViewWindow(pids) != IntPtr.Zero) { appeared = true; break; }
                        await System.Threading.Tasks.Task.Delay(100).ConfigureAwait(false);
                    }
                    if (!appeared)
                    {
                        QlDiag("QL持有监视：约 3 秒未见预览窗（QL 未开窗）→ 解除抑制");
                        ReleaseQlHold(gen);
                        return;
                    }

                    // 阶段2：监视预览窗消失（用户在 QL 侧关闭时本应用无感知，只能轮询）；
                    //        窗口存活期间顺带每轮重申一次置顶——预览开着期间弹窗若被点击/重排
                    //        （topmost 带内后激活者在上），QL 窗会被压回弹窗之下，这里 ≤400ms 内纠正。
                    int goneCount = 0;
                    while (gen == _qlHoldGeneration && _qlHoldOpen && !IsDisposed)
                    {
                        await System.Threading.Tasks.Task.Delay(400).ConfigureAwait(false);
                        if (gen != _qlHoldGeneration || !_qlHoldOpen || IsDisposed) return;
                        IntPtr live = FindQuickLookViewWindow(pids);
                        if (live != IntPtr.Zero)
                        {
                            goneCount = 0;
                            ForceQlWindowTopmost(live); // 持续保证预览浮于弹窗之上
                            continue;
                        }
                        if (++goneCount >= 2)
                        {
                            QlDiag("QL持有监视：预览窗已关闭 → 解除抑制并恢复自动隐藏");
                            ReleaseQlHold(gen);
                            return;
                        }
                    }
                }
                catch { /* 监视异常不影响主流程 */ }
            });
        }

        /// <summary>解除 QL 持有：切回 UI 线程执行 EndQlHold（代数不符说明已有新一轮监视，直接放弃）。</summary>
        private void ReleaseQlHold(int gen)
        {
            if (gen != _qlHoldGeneration) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (gen != _qlHoldGeneration) return;
                EndQlHold();
            });
        }

        /// <summary>结束持有（UI 线程）：解除自动隐藏抑制并使旧监视循环退出；若鼠标已不在弹窗/停靠按钮上，恢复延迟自动隐藏。</summary>
        private void EndQlHold()
        {
            if (!_qlHoldOpen) return;
            _qlHoldOpen = false;
            _qlHoldGeneration++; // 令仍在跑的旧监视循环退出
            if (!_popupHasMouse && !_targetButton.IsMouseOver)
                _ = StartCloseDelay();
        }
        #endregion
    }
}
