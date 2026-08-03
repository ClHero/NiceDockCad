using NiceDockCad.Config;
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 皮肤管理服务
    /// 负责应用皮肤背景色到UI元素，支持从配置读取透明度
    /// </summary>
    public class SkinService
    {
        /// <summary>
        /// 将皮肤背景应用到指定的Border元素
        /// </summary>
        /// <param name="border">目标Border</param>
        /// <param name="skinId">皮肤ID</param>
        /// <param name="opacity">不透明度（0-1）</param>
        public void ApplySkinToBorder(Border border, string skinId, double opacity = 1.0)
        {
            if (border == null)
                throw new ArgumentNullException(nameof(border));

            // 钳制透明度在有效范围
            opacity = Math.Clamp(opacity, 0.0, 1.0);

            var skin = SkinCatalog.FindById(skinId);
            var bgColor = skin.BackgroundColor;
            byte alpha = (byte)(opacity * 255);

            border.Background = new SolidColorBrush(
                Color.FromArgb(alpha, bgColor.R, bgColor.G, bgColor.B));

            Debug.WriteLine($"[SkinService] 皮肤已应用：{skin.Name} " +
                $"(#{bgColor.R:X2}{bgColor.G:X2}{bgColor.B:X2} @ {opacity:P0})");
        }

        /// <summary>
        /// 应用主界面背景（使用配置中的主界面不透明度）
        /// </summary>
        public void ApplyMainBackground(Border border, AppConfig config)
        {
            ApplySkinToBorder(border, config.ActiveSkinId, config.MainWindowOpacity);
        }

        /// <summary>
        /// 应用弹出页面背景（使用配置中的弹出页不透明度）
        /// </summary>
        public void ApplyPopupBackground(Border border, AppConfig config)
        {
            ApplySkinToBorder(border, config.ActiveSkinId, config.PopupOpacity);
        }
    }
}
