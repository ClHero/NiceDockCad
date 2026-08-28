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

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：图标的剪切 / 复制 / 粘贴（对齐资源管理器的视觉与语义）。
    /// </summary>
    public partial class IconPage
    {
        #region 剪切/复制/粘贴

        /// <summary>
        /// 剪切选中的图标（放到剪贴板，效果为移动）
        /// </summary>
        private void CutSelectedIcon()
        {
            if (_selectedIcon == null || string.IsNullOrEmpty(_selectedIcon.FilePath)) return;

            // ★ 先清除上一次「剪切」的虚化（避免多个图标同时虚化）
            ClearCutVisual();

            try
            {
                var dataObject = new DataObject();
                dataObject.SetData(DataFormats.FileDrop, new[] { _selectedIcon.FilePath });

                // 设置 Preferred DropEffect 为 Move（剪切）
                byte[] moveEffect = new byte[] { (byte)DragDropEffects.Move, 0, 0, 0 };
                MemoryStream ms = new MemoryStream(moveEffect);
                dataObject.SetData("Preferred DropEffect", ms);

                Clipboard.SetDataObject(dataObject, true);
                Debug.WriteLine($"[IconPage] 剪切：{_selectedIcon.Name}");
                AppLog.Action(LogCategory.Icon, $"剪切图标「{_selectedIcon.Name}」｜页面(ID={_pageMeta.Id})");

                // ★ 模仿资源管理器：剪切后图标虚化显示
                _cutIcon = _selectedIcon;
                ApplyCutVisual(_cutIcon, true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 剪切失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 复制选中的图标（放到剪贴板，效果为复制）
        /// </summary>
        private void CopySelectedIcon()
        {
            if (_selectedIcon == null || string.IsNullOrEmpty(_selectedIcon.FilePath)) return;

            try
            {
                var dataObject = new DataObject();
                dataObject.SetData(DataFormats.FileDrop, new[] { _selectedIcon.FilePath });

                // 设置 Preferred DropEffect 为 Copy
                byte[] copyEffect = new byte[] { (byte)DragDropEffects.Copy, 0, 0, 0 };
                MemoryStream ms = new MemoryStream(copyEffect);
                dataObject.SetData("Preferred DropEffect", ms);

                Clipboard.SetDataObject(dataObject, true);
                Debug.WriteLine($"[IconPage] 复制：{_selectedIcon.Name}");
                AppLog.Action(LogCategory.Icon, $"复制图标「{_selectedIcon.Name}」｜页面(ID={_pageMeta.Id})");

                // ★ 复制会取消之前的「剪切」虚化（复制不虚化图标）
                ClearCutVisual();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 复制失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 从剪贴板粘贴到当前页面文件夹
        /// </summary>
        private void PasteFromClipboard()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList())
                {
                    Debug.WriteLine("[IconPage] 剪贴板中没有文件");
                    return;
                }

                var files = Clipboard.GetFileDropList();
                if (files == null || files.Count == 0) return;

                string pageFolder = _pageMeta.FolderPath ?? string.Empty;
                if (string.IsNullOrEmpty(pageFolder) || !Directory.Exists(pageFolder))
                {
                    EnsurePageFolder();
                    pageFolder = _pageMeta.FolderPath ?? string.Empty;
                    if (string.IsNullOrEmpty(pageFolder)) return;
                }

                // 检查是剪切还是复制
                DragDropEffects effect = DragDropEffects.Copy; // 默认复制
                try
                {
                    var data = Clipboard.GetData("Preferred DropEffect");
                    if (data is MemoryStream ms)
                    {
                        byte[] buffer = new byte[4];
                        ms.Read(buffer, 0, 4);
                        effect = (DragDropEffects)buffer[0];
                    }
                }
                catch { }

                bool isMove = effect == DragDropEffects.Move;
                Debug.WriteLine($"[IconPage] 粘贴：{files.Count} 个文件，模式：{(isMove ? "移动" : "复制")}");
                AppLog.Action(LogCategory.Icon, $"粘贴{(isMove ? "移动" : "复制")} {files.Count} 个文件到页面(ID={_pageMeta.Id})");

                // 调用 HandleFilesDropped 处理（复用现有逻辑）
                // 剪贴板 StringCollection 的元素可能为 null，过滤后再交给后续逻辑
                var fileList = new List<string>();
                foreach (string? file in files)
                {
                    if (!string.IsNullOrEmpty(file))
                        fileList.Add(file);
                }

                HandleFilesDropped(fileList.ToArray(), isMove);

                // ★ 剪切（移动）粘贴完成后，清除源图标的虚化视觉
                if (isMove)
                    ClearCutVisual();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 粘贴失败：{ex.Message}");
            }
        }

        #endregion
    }
}
