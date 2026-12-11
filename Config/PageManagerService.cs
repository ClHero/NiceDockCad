using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 页面管理服务实现
    /// </summary>
    public class PageManagerService : IPageManagerService
    {
        private readonly IConfigService _configService;
        private readonly string _hashMapPath;
        // ★ static：调用点「即用即 new」，实例字段会让每个实例各持一份 hashmap 并互相覆盖写盘
        private static Dictionary<string, string>? _iconHashMap;
        private static readonly object HashMapLock = new();

        /// <summary>
        /// 图标哈希映射表（惰性加载）。
        /// 不在构造函数中读取：删除/编辑等路径并不使用该表，而本服务在各调用点是即用即 new，
        /// 急切加载会让每次删除都白白多一次文件 IO。
        /// </summary>
        private Dictionary<string, string> IconHashMap
        {
            get { lock (HashMapLock) return _iconHashMap ??= LoadHashMap(); }
        }

        public PageManagerService(IConfigService configService)
        {
            _configService = configService;
            // 路径统一经配置接口获取，不再硬编码 AppDataDir/Config 拼接
            _hashMapPath = Path.Combine(configService.GetConfigFolderPath(), "icon_hash_map.json");
        }
        /// <summary>
        /// 加载图标哈希映射表（明文JSON，符合数据独立可查）
        /// </summary>
        private Dictionary<string, string> LoadHashMap()
        {
            try
            {
                if (File.Exists(_hashMapPath))
                {
                    string json = File.ReadAllText(_hashMapPath);
                    var loadedMap = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    if (loadedMap != null)
                    {
                        Debug.WriteLine($"[PageManager] 加载哈希映射表成功，包含 {loadedMap.Count} 条记录");
                        return loadedMap;
                    }
                    Debug.WriteLine($"[PageManager] 哈希映射表为空，创建新表");
                }
                else
                {
                    Debug.WriteLine($"[PageManager] 哈希映射表文件不存在，创建新表");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PageManager] 加载哈希映射表失败：{ex.Message}");
            }
            return [];
        }
        /// <summary>
        /// 保存图标哈希映射表
        /// </summary>
        private void SaveHashMap()
        {
            // ★ 原子写：独立临时文件 + 单步覆盖替换（与 app.json / 布局文件同一约定）。
            //   旧实现 File.WriteAllText 直接覆盖目标文件，写入中途异常/断电会截断哈希映射表。
            string? tempPath = null;
            try
            {
                string json = JsonSerializer.Serialize(IconHashMap, JsonOptionsCache.Indented);
                string? dir = Path.GetDirectoryName(_hashMapPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                tempPath = _hashMapPath + $".{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _hashMapPath, overwrite: true);
                tempPath = null;
            }
            catch (Exception ex)
            {
                if (tempPath != null)
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
                Debug.WriteLine($"[PageManager] 保存哈希映射表失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 计算文件MD5哈希（后台线程执行，不阻塞UI）
        /// </summary>
        private static async Task<string> CalculateFileHashAsync(string filePath)
        {
            return await Task.Run(() =>
            {
                using MD5 md5 = MD5.Create();
                using FileStream stream = File.OpenRead(filePath);
                byte[] hashBytes = md5.ComputeHash(stream);
                return BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
            });
        }
        /// <summary>
        /// 验证图标文件是否有效
        /// </summary>
        private static bool ValidateIconFile(string filePath)
        {
            try
            {
                // 仅验证后缀+可解码，符合「不做过度容错」
                if (!filePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                    !filePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) &&
                    !filePath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                    return false;

                // 验证文件可正常解码，避免损坏文件
                using FileStream stream = File.OpenRead(filePath);
                BitmapFrame.Create(stream);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 将 BitmapSource 编码为 PNG 字节数组
        /// </summary>
        private static byte[] EncodeToPng(BitmapSource bitmap)
        {
            using var stream = new MemoryStream();
            BitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
            return stream.ToArray();
        }

        /// <summary>
        /// 计算字节数组的 MD5 哈希（小写十六进制）
        /// </summary>
        private static string ComputeMd5Bytes(byte[] data)
        {
            using MD5 md5 = MD5.Create();
            byte[] hash = md5.ComputeHash(data);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
        /// <summary>
        /// 处理页面图标（内置 / 裁剪 / 外部文件）并保存页面元数据。
        /// 新建与更新共用此逻辑；顺序表（<c>AppConfig.PagesOrder</c>）的登记由 <see cref="CreatePageAsync"/> 单独负责。
        /// </summary>
        private async Task SavePageCoreAsync(PageMeta meta, string? sourceIconPath = null, bool isBuiltin = false, BitmapSource? croppedIcon = null)
        {
            // 单文件自包含模式兼容：外部图标存入 %LOCALAPPDATA%\NiceDockCad\Icons\
            string targetIconsDir = Path.Combine(PathHelper.AppDataDir, "Icons");
            PathHelper.EnsureDirectoryExists(Path.Combine(targetIconsDir, "dummy.txt"));

            // 1. 内置图标：直接使用，无需处理
            if (isBuiltin)
            {
                meta.ButtonIconPath = PathHelper.GetRelativePath(PathHelper.GetFullPath(sourceIconPath!));
                Debug.WriteLine($"[PageManager] 内置图标，跳过复制：{meta.ButtonIconPath}");
            }
            // 2. 裁剪后的外部图标：编码为 PNG → MD5 去重 → 保存
            else if (croppedIcon != null)
            {
                try
                {
                    byte[] pngBytes = EncodeToPng(croppedIcon);
                    string fileHash = ComputeMd5Bytes(pngBytes);
                    Debug.WriteLine($"[PageManager] 裁剪图标哈希: {fileHash}");

                    if (IconHashMap.TryGetValue(fileHash, out string? existingPath))
                    {
                        meta.ButtonIconPath = existingPath;
                        Debug.WriteLine($"[PageManager] 裁剪图标去重命中：{existingPath}");
                    }
                    else
                    {
                        string fileName = $"external_{Guid.NewGuid():N}.png";
                        string targetPath = Path.Combine(targetIconsDir, fileName);
                        PathHelper.EnsureDirectoryExists(targetPath);
                        await File.WriteAllBytesAsync(targetPath, pngBytes);
                        meta.ButtonIconPath = PathHelper.GetRelativePath(targetPath);
                        IconHashMap[fileHash] = meta.ButtonIconPath;
                        SaveHashMap();
                        Debug.WriteLine($"[PageManager] 裁剪图标保存成功：{targetPath}");
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    Debug.WriteLine($"[PageManager] 裁剪图标保存失败（无权限）：{ex.Message}");
                    meta.ButtonIconPath = BuiltInIconCatalog.Default.ImagePath;
                }
                catch (IOException ex)
                {
                    Debug.WriteLine($"[PageManager] 裁剪图标保存失败（IO）：{ex.Message}");
                    meta.ButtonIconPath = BuiltInIconCatalog.Default.ImagePath;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PageManager] 裁剪图标保存失败：{ex.Message}");
                    meta.ButtonIconPath = BuiltInIconCatalog.Default.ImagePath;
                }
            }
            // 3. 外部图标文件（旧路径，向后兼容）：验证+去重+复制
            else if (!string.IsNullOrEmpty(sourceIconPath) && ValidateIconFile(sourceIconPath))
            {
                // 计算文件哈希，查重
                string fileHash = await CalculateFileHashAsync(sourceIconPath);
                Debug.WriteLine($"[PageManager] 计算文件哈希: {fileHash} (源文件: {sourceIconPath})");
                // 检查哈希表中是否已存在
                if (IconHashMap.TryGetValue(fileHash, out string? existingPath))
                {
                    // 命中缓存，直接使用现有图标
                    meta.ButtonIconPath = existingPath;
                    Debug.WriteLine($"[PageManager] 图标去重命中：{existingPath}");
                }
                else
                {
                    // 未命中，复制文件并更新映射表
                    string extension = Path.GetExtension(sourceIconPath);
                    string fileName = $"external_{Guid.NewGuid():N}{extension}";
                    string targetPath = Path.Combine(targetIconsDir, fileName);

                    PathHelper.EnsureDirectoryExists(targetPath);
                    File.Copy(sourceIconPath, targetPath, true);
                    meta.ButtonIconPath = PathHelper.GetRelativePath(targetPath);
                    // 立即更新哈希表并保存
                    IconHashMap[fileHash] = meta.ButtonIconPath;
                    SaveHashMap(); // 持久化映射表
                    Debug.WriteLine($"[PageManager] 外部图标复制成功：{sourceIconPath} -> {targetPath}");
                }
            }
            else
            {
                // 异常情况使用默认图标，符合「异常兜底」
                meta.ButtonIconPath = BuiltInIconCatalog.Default.ImagePath;
                Debug.WriteLine($"[PageManager] 图标无效，使用默认图标");
            }

            // 2. 清理路径格式
            meta.ButtonIconPath = PathHelper.GetRelativePath(meta.ButtonIconPath);
            meta.FolderPath = meta.FolderPath?.TrimEnd('\\', '/') ?? string.Empty;

            // 3. 保存页面元数据
            await _configService.SavePageMetaAsync(meta);
        }

        /// <summary>
        /// 新建页面：处理图标并落盘，然后把页面 ID 登记进 <c>AppConfig.PagesOrder</c>。
        /// </summary>
        public async Task<string> CreatePageAsync(PageMeta meta, string? sourceIconPath = null, bool isBuiltin = false, BitmapSource? croppedIcon = null)
        {
            await SavePageCoreAsync(meta, sourceIconPath, isBuiltin, croppedIcon);

            // 登记到全局配置的页面顺序表
            AppConfig appConfig = await _configService.LoadAppConfigAsync();
            if (!appConfig.PagesOrder.Contains(meta.Id))
            {
                appConfig.PagesOrder.Add(meta.Id);
                await _configService.SaveAppConfigAsync(appConfig);
                AppLog.Action(LogCategory.Page,
                    $"新增页面｜ID={meta.Id}｜标题={meta.Title}｜文件夹={meta.FolderPath}");
            }

            return meta.Id;
        }

        /// <summary>
        /// 更新已有页面。
        /// 与 <see cref="CreatePageAsync"/> 的唯一区别是<b>不触碰 AppConfig.PagesOrder</b>：
        /// 此前本方法直接委托 Create，等于让"编辑页面"附带了"可能把页面重新登记进顺序表"的副作用，
        /// 语义不清。现两者共用图标处理与落盘逻辑，仅顺序表登记与否不同。
        /// </summary>
        public async Task<bool> UpdatePageAsync(PageMeta meta, string? sourceIconPath = null, bool isBuiltin = false, BitmapSource? croppedIcon = null)
        {
            await SavePageCoreAsync(meta, sourceIconPath, isBuiltin, croppedIcon);
            return true;
        }

        /// <summary>
        /// 从哈希映射表中移除指定图标路径的条目。
        /// 支持绝对路径和相对路径两种匹配方式。
        /// </summary>
        public void RemoveIconHashMapping(string iconPath)
        {
            var keysToRemove = IconHashMap
                .Where(kv => kv.Value == iconPath ||
                             kv.Value == PathHelper.GetRelativePath(iconPath))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in keysToRemove)
            {
                IconHashMap.Remove(key);
                Debug.WriteLine($"[PageManager] 从 hash map 移除：{key}");
            }

            if (keysToRemove.Count > 0)
            {
                SaveHashMap();
            }
        }

        /// <summary>
        /// 统一的「带确认的页面删除」入口，供主界面右键删除（ButtonBuilder）与
        /// 管理页面对话框（ManagePagesDialog）共用，避免两处各写一遍确认 + 删除逻辑。
        /// 确认提示会带上页面标题，让用户明确知道要删的是哪一个页面。
        /// </summary>
        /// <returns>true=已删除；false=用户取消或删除失败</returns>
        public async Task<bool> DeletePageWithConfirmAsync(string pageId)
        {
            var meta = await _configService.LoadPageMetaAsync(pageId);
            string title = meta?.Title ?? string.Empty;
            if (string.IsNullOrWhiteSpace(title)) title = pageId;

            bool confirm = ConfirmDialog.Show(
                "确认删除",
                $"确定删除页面「{title}」吗？删除后无法恢复。");

            return confirm && await DeletePageAsync(pageId);
        }

        public async Task<bool> DeletePageAsync(string pageId)
        {
            // ★ 预先读取页面标题，便于审计日志显示"删除了哪个页面"
            var meta = await _configService.LoadPageMetaAsync(pageId);
            string title = meta?.Title ?? pageId;
            try
            {
                AppLog.Info(LogCategory.Page, $"开始删除页面｜ID={pageId}｜标题={title}");

                // 1. 删除页面元数据：统一走配置服务，路径不再手工拼接
                await _configService.DeletePageMetaAsync(pageId);
                Debug.WriteLine($"[PageManager] 删除元数据文件：ID={pageId}");

                // 2. 更新 AppConfig
                AppConfig appConfig = await _configService.LoadAppConfigAsync();
                if (appConfig.PagesOrder.Remove(pageId))
                {
                    await _configService.SaveAppConfigAsync(appConfig);
                    Debug.WriteLine($"[PageManager] 从AppConfig移除页面ID：{pageId}");
                }

                // 3. 清理内存缓存（页面实例 / 图标数据 / 布局条目）
                // ★ 先 Dispose 再摘除：旧实现只 TryRemove，被删页面的弹窗实例没有任何人释放
                //   （主窗口的全量刷新只遍历注册表里的残留项），弹窗会留在屏幕上靠关闭倒计时收尾。
                if (IconPageRegistry.Shared.TryRemove(pageId, out var removedPage))
                {
                    try
                    {
                        removedPage.CancelCloseDelay();
                        removedPage.IsOpen = false;
                        removedPage.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[PageManager] 释放被删页面实例失败：{pageId}｜{ex.Message}");
                    }
                }
                IconDataStore.Shared.TryRemove(pageId, out _);
                IconCacheManager.IconData.TryRemove(pageId, out _);
                Debug.WriteLine($"[PageManager] 清理内存缓存：{pageId}");

                // 4. 删除文件缓存：旧实现手工拼 _cache.bin，而 v1.0.4 起实际文件已是
                //    _cache.json → 孤儿文件永久残留。统一走 DeletePageCache（同时清历史 .bin）。
                _configService.DeletePageCache(pageId);
                IconLayoutStore.Delete(pageId);
                Debug.WriteLine($"[PageManager] 清理文件缓存：ID={pageId}");

                AppLog.Action(LogCategory.Page, $"删除页面｜ID={pageId}｜标题={title}");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Page, $"删除页面「{title}」失败", ex);
                return false;
            }
        }
    }
}