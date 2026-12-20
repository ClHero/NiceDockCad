using NiceDockCad.Config;
using System.IO;
using System.Text.Json;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// #16 补测：JsonConfigService 的并发保存（静态写锁 + 独立临时文件名 + 单步原子覆盖），
    /// 以及 #18 引入的 AppConfig 草稿模型（Clone / ApplySettingsFrom / ResetSettingsToDefaults）。
    /// <para>
    /// ★ 所有写盘都经 <c>new JsonConfigService(tempRoot)</c> 重定向到临时目录，
    /// 绝不触碰用户真实的 %LOCALAPPDATA%\NiceDockCad\Config。
    /// </para>
    /// </summary>
    public class JsonConfigAndDraftTests
    {
        private static string NewTempRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "NiceDockCadTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        [Fact]
        public async Task ConcurrentSaveAppConfig_LeavesValidJsonAndNoTempFiles()
        {
            string root = NewTempRoot();
            var svc = new JsonConfigService(root);

            // 12 路并发保存，模拟「防抖定时器 + 多个设置控件同时变更」
            var tasks = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
                svc.SaveAppConfigAsync(new AppConfig
                {
                    IconScale = 1.0 + i * 0.1,
                    PopupOpacity = 0.5 + i * 0.01,
                    PagesOrder = new List<string> { $"p{i}" }
                }))).ToArray();

            await Task.WhenAll(tasks);

            string dir = svc.GetConfigFolderPath();
            string path = Path.Combine(dir, "app.json");
            Assert.True(File.Exists(path), "并发保存后 app.json 必须存在");

            // 不得被并发写截断成半截 JSON
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.True(doc.RootElement.TryGetProperty("PagesOrder", out _));

            // 独立 Guid 临时文件名 + 原子 Move：不应残留任何 .tmp
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            // 单步覆盖备份：.bak 必须存在，供下次启动回滚
            Assert.True(File.Exists(path + ".bak"));

            // 结果必须是某一次完整保存的内容，而不是多路混合体
            var loaded = await svc.LoadAppConfigAsync();
            Assert.Single(loaded.PagesOrder);
        }

        [Fact]
        public void Clone_IsIndependentIncludingPagesOrder()
        {
            var live = new AppConfig { PagesOrder = new List<string> { "p1" }, AlwaysOnTop = false };
            var draft = live.Clone();
            draft.PagesOrder.Add("p2");
            draft.AlwaysOnTop = true;
            draft.PopupOpacity = 0.42;

            Assert.Single(live.PagesOrder);
            Assert.False(live.AlwaysOnTop);
            Assert.Equal(0.88, live.PopupOpacity, 6);
        }

        [Fact]
        public void ApplySettingsFrom_DoesNotRollbackRuntimeState()
        {
            var live = new AppConfig
            {
                PagesOrder = new List<string> { "p1", "p2" },
                WindowLeft = 321,
                WindowTop = 654,
                CurrentLayoutMode = LayoutMode.Right,
                IsLocked = true
            };
            var snapshot = new AppConfig
            {
                PopupOpacity = 0.33,
                AlwaysOnTop = false,
                Enable3DDesktop = true
            };

            live.ApplySettingsFrom(snapshot);

            Assert.Equal(0.33, live.PopupOpacity, 6);
            Assert.False(live.AlwaysOnTop);
            Assert.True(live.Enable3DDesktop);
            // 「取消」只允许回滚设置项，页面顺序 / 窗口位置 / 布局 / 锁定状态不得被退回
            Assert.Equal(new[] { "p1", "p2" }, live.PagesOrder);
            Assert.Equal(321, live.WindowLeft);
            Assert.Equal(654, live.WindowTop);
            Assert.Equal(LayoutMode.Right, live.CurrentLayoutMode);
            Assert.True(live.IsLocked);
        }

        [Fact]
        public void ResetSettingsToDefaults_KeepsPagesAndWindowPosition()
        {
            var cfg = new AppConfig
            {
                PopupOpacity = 0.1,
                MainWindowOpacity = 0.2,
                IconScale = 2.0,
                AlwaysOnTop = false,
                ActiveSkinId = "lavender",
                CustomBackgroundColor = "#FF0000",
                PagesOrder = new List<string> { "keep-me" },
                WindowLeft = 111,
                CurrentLayoutMode = LayoutMode.Left
            };

            cfg.ResetSettingsToDefaults();

            var defaults = new AppConfig();
            Assert.Equal(defaults.PopupOpacity, cfg.PopupOpacity, 6);
            Assert.Equal(defaults.MainWindowOpacity, cfg.MainWindowOpacity, 6);
            Assert.Equal(defaults.IconScale, cfg.IconScale, 6);
            Assert.Equal(defaults.AlwaysOnTop, cfg.AlwaysOnTop);
            Assert.Equal(defaults.ActiveSkinId, cfg.ActiveSkinId);
            Assert.Null(cfg.CustomBackgroundColor);
            Assert.Equal(new[] { "keep-me" }, cfg.PagesOrder);
            Assert.Equal(111, cfg.WindowLeft);
            Assert.Equal(LayoutMode.Left, cfg.CurrentLayoutMode);
        }
    }
}
