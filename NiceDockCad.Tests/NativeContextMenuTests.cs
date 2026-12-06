using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using System;
using System.IO;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 原生 Shell 右键菜单接线（feature/native-shell-context-menu）的纯逻辑回归。
    /// ★ 所有用例都停在「参数校验」阶段，不会真正弹出 Win32 菜单、不会触碰真实配置文件。
    /// </summary>
    public class NativeContextMenuTests
    {
        [Fact]
        public void ZeroHwnd_AllEntryPointsReturnFalse()
        {
            Assert.False(ShellContextMenuService.ShowContextMenu(IntPtr.Zero, "C:\\not-exist", 0, 0));
            Assert.False(ShellContextMenuService.ShowContextMenuForPaths(
                IntPtr.Zero, new[] { "C:\\not-exist" }, 0, 0));
            Assert.False(ShellContextMenuService.ShowFolderBackgroundMenu(
                IntPtr.Zero, "C:\\not-exist", 0, 0));
            Assert.False(ShellContextMenuService.InvokeVerb(IntPtr.Zero, "C:\\not-exist", "delete"));
        }

        [Fact]
        public void EmptyOrMissingPaths_AreRejectedBeforeAnyComCall()
        {
            Assert.False(ShellContextMenuService.ShowContextMenuForPaths(
                new IntPtr(1), Array.Empty<string>(), 0, 0));

            string root = Path.Combine(Path.GetTempPath(), "NiceDockCadTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Assert.False(ShellContextMenuService.ShowContextMenuForPaths(
                    new IntPtr(1), new[] { Path.Combine(root, "missing.txt") }, 0, 0));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public void CrossFolderPaths_AreRejected()
        {
            string root = Path.Combine(Path.GetTempPath(), "NiceDockCadTests", Guid.NewGuid().ToString("N"));
            string a = Path.Combine(root, "a");
            string b = Path.Combine(root, "b");
            Directory.CreateDirectory(a);
            Directory.CreateDirectory(b);
            string fa = Path.Combine(a, "one.txt");
            string fb = Path.Combine(b, "two.txt");
            File.WriteAllText(fa, "1");
            File.WriteAllText(fb, "2");
            try
            {
                // 多选菜单要求所有项同属一个父文件夹；跨目录必须提前拒绝，
                // 否则 GetUIObjectOf 会拿到错误的相对 PIDL。
                Assert.False(ShellContextMenuService.ShowContextMenuForPaths(
                    new IntPtr(1), new[] { fa, fb }, 0, 0));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public void AppConfig_DraftRoundTrip_PreservesNativeMenuFlag()
        {
            var live = new AppConfig
            {
                UseNativeContextMenu = false,
                PagesOrder = new System.Collections.Generic.List<string> { "page-a" }
            };
            var draft = live.Clone();
            Assert.False(draft.UseNativeContextMenu);

            draft.UseNativeContextMenu = true;
            draft.PagesOrder.Clear(); // 运行时状态不得被草稿回滚
            live.ApplySettingsFrom(draft);

            Assert.True(live.UseNativeContextMenu);
            Assert.Single(live.PagesOrder);
            Assert.Equal("page-a", live.PagesOrder[0]);
        }

        [Fact]
        public void AppConfig_ResetDefaults_RestoresNativeMenuFlag()
        {
            var config = new AppConfig { UseNativeContextMenu = false, AlwaysOnTop = false };
            config.ResetSettingsToDefaults();
            Assert.True(config.UseNativeContextMenu);
            Assert.True(config.AlwaysOnTop);
        }
    }
}
