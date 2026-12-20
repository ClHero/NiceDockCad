using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 外观架构守门测试：用源码扫描防止以后又绕过统一出口直接改窗口外观。
    ///
    /// 约定：
    /// <list type="bullet">
    /// <item>GlassBorder 的背景 / 描边 / 内边距 / 厚度：只允许 MainSurfaceApplier.cs 写；</item>
    /// <item>DWM 合成（SetWindowCompositionAttribute / DwmSetWindowAttribute）：只允许 AcrylicService.cs 调；</item>
    /// <item>旧的扫描光 / 环境光宿主可见性与背景动画开关：只允许 MainSurfaceApplier.cs 碰；</item>
    /// <item>MainWindow.xaml.cs 不再出现任何按模式分支的 if 补丁方法。</item>
    /// </list>
    /// 违反时测试直接失败，并把违规文件与行号打出来。
    /// </summary>
    public class MainSurfaceGuardTests
    {
        private static string ProjectRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NiceDockCad.csproj")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }

        /// <summary>生产代码的全部 .cs 文件（排除 bin / obj / 测试工程）。</summary>
        private static List<string> ProductionFiles()
        {
            string root = ProjectRoot();
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(path =>
                {
                    string rel = Path.GetRelativePath(root, path);
                    return !rel.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && !rel.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && !rel.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && !rel.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && !rel.StartsWith("NiceDockCad.Tests" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
        }

        /// <summary>去掉行注释后再匹配，避免注释里提到接口名被误判。</summary>
        private static string StripLineComment(string line)
        {
            int idx = line.IndexOf("//", StringComparison.Ordinal);
            return idx >= 0 ? line[..idx] : line;
        }

        private static List<string> FindViolations(IEnumerable<string> patterns, params string[] allowedFileNames)
        {
            var allowed = new HashSet<string>(allowedFileNames, StringComparer.OrdinalIgnoreCase);
            var violations = new List<string>();

            foreach (string file in ProductionFiles())
            {
                if (allowed.Contains(Path.GetFileName(file)))
                    continue;

                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    string code = StripLineComment(lines[i]);
                    foreach (string pattern in patterns)
                    {
                        if (code.Contains(pattern, StringComparison.Ordinal))
                        {
                            violations.Add($"{Path.GetFileName(file)}:{i + 1} 命中「{pattern}」→ {lines[i].Trim()}");
                            break;
                        }
                    }
                }
            }

            return violations;
        }

        private static void AssertNoViolations(List<string> violations, string rule)
        {
            Assert.True(violations.Count == 0,
                $"{rule}\n违规位置：\n  " + string.Join("\n  ", violations));
        }

        [Fact]
        public void GlassBorderAppearance_IsWrittenOnlyByMainSurfaceApplier()
        {
            var violations = FindViolations(new[]
            {
                "GlassBorder.Background", "GlassBorder.BorderBrush",
                "GlassBorder.Padding", "GlassBorder.BorderThickness",
                "GlassBorder.CornerRadius"
            }, "MainSurfaceApplier.cs");

            AssertNoViolations(violations,
                "GlassBorder 的背景 / 描边 / 内边距只能由 MainSurfaceApplier 写入");
        }

        [Fact]
        public void DwmCompositionApis_AreCalledOnlyFromAcrylicService()
        {
            var violations = FindViolations(new[]
            {
                "SetWindowCompositionAttribute(", "DwmSetWindowAttribute("
            }, "AcrylicService.cs", "NativeMethods.cs");

            AssertNoViolations(violations,
                "DWM 合成接口只能由 AcrylicService 调用（NativeMethods 仅声明）");
        }

        [Fact]
        public void AcrylicLowLevelApis_OnlyUsedByCompositionEntryAndPopupSkin()
        {
            // 低层 accent / 圆角操作只允许 AcrylicService 内部与弹出页 SkinService 使用；
            // 主界面必须走 AcrylicService.ApplyComposition(handle, plan)
            var violations = FindViolations(new[]
            {
                "AcrylicService.TryEnable(", "AcrylicService.Disable(",
                "AcrylicService.TryRoundCorners("
            }, "AcrylicService.cs", "SkinService.cs");

            AssertNoViolations(violations,
                "主界面不得直接调用亚克力 / 圆角的低层开关，须走 MainSurfaceApplier → ApplyComposition");

            var compositionViolations = FindViolations(new[]
            {
                "AcrylicService.ApplyComposition(", "AcrylicService.PaintSurface("
            }, "MainSurfaceApplier.cs", "SkinService.cs", "AcrylicService.cs");

            AssertNoViolations(compositionViolations,
                "DWM 合成终态与玻璃外壳上色只能由 MainSurfaceApplier（弹出页除外）落盘");
        }

        [Fact]
        public void EffectHostsAndBackgroundAnimations_AreSwitchedOnlyByMainSurfaceApplier()
        {
            var violations = FindViolations(new[]
            {
                "SweepHost.Visibility", "AmbientHost.Visibility",
                "sweepService.SetEnabled(", "ambientService.SetEnabled(",
                "_sweepService.SetEnabled(", "_ambientService.SetEnabled("
            }, "MainSurfaceApplier.cs");

            AssertNoViolations(violations,
                "旧背景特效宿主与背景动画的启停只能由 MainSurfaceApplier 统一处理");
        }

        [Fact]
        public void MainWindow_HasNoModeBranchPatchingLeft()
        {
            string mainWindow = Path.Combine(ProjectRoot(), "MainWindow.xaml.cs");
            string[] lines = File.ReadAllLines(mainWindow);
            string[] forbidden =
            {
                "ApplyMainSurfaceMode", "UpdateDesktopEffectHostVisibility",
                "ApplyDockBackgroundAnimation"
            };

            var hits = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                foreach (string pattern in forbidden)
                {
                    if (code.Contains(pattern, StringComparison.Ordinal))
                    {
                        hits.Add($"MainWindow.xaml.cs:{i + 1} 命中「{pattern}」→ {lines[i].Trim()}");
                        break;
                    }
                }
            }

            AssertNoViolations(hits,
                "MainWindow 不应再有按模式分支的外观补丁方法，统一走 ReapplyPresentation()");

            // 统一出口必须真实存在且被多处调用（启动 / 外观 / 拖拽换向）
            string source = File.ReadAllText(mainWindow);
            int calls = source.Split("ReapplyPresentation();").Length - 1;
            Assert.True(calls >= 3, $"ReapplyPresentation() 调用点过少（{calls} 处），疑似有入口绕过统一出口");
        }
    }
}