using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 页面管理服务实现
    /// </summary>
    public class PageManagerService : IPageManagerService
    {
        private readonly IConfigService _configService;
        private readonly string _hashMapPath = Path.Combine(
            PathHelper.AppDataDir, "Config", "icon_hash_map.json");
        private Dictionary<string, string> _iconHashMap = [];

        public PageManagerService(IConfigService configService)
        {
            _configService = configService;
            LoadHashMap(); // 加载哈希映射表
        }
        /// <summary>
        /// 加载图标哈希映射表（明文JSON，符合数据独立可查）
        /// </summary>
        private void LoadHashMap()
        {
            try
            {
                if (File.Exists(_hashMapPath))
                {
                    string json = File.ReadAllText(_hashMapPath);
                    var loadedMap = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    //_iconHashMap = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
                    if (loadedMap != null)
                    {
                        _iconHashMap = loadedMap;
                        Debug.WriteLine($"[PageManager] 加载哈希映射表成功，包含 {_iconHashMap.Count} 条记录");
                    }
                    else
                    {
                        _iconHashMap = [];
                        Debug.WriteLine($"[PageManager] 哈希映射表为空，创建新表");
                    }
                }
                else
                {
                    _iconHashMap =[];
                    Debug.WriteLine($"[PageManager] 哈希映射表文件不存在，创建新表");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PageManager] 加载哈希映射表失败：{ex.Message}");
                //_iconHashMap = new Dictionary<string, string>();
                _iconHashMap = [];
            }
        }
        /// <summary>
        /// 保存图标哈希映射表
        /// </summary>
        private void SaveHashMap()
        {
            try
            {
                string json = JsonSerializer.Serialize(_iconHashMap, JsonOptionsCache.Indented);
                File.WriteAllText(_hashMapPath, json);
            }
            catch (Exception ex)
            {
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
        public async Task<string> CreatePageAsync(PageMeta meta, string? sourceIconPath = null, bool isBuiltin = false, BitmapSource? croppedIcon = null)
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

                    if (_iconHashMap.TryGetValue(fileHash, out string? existingPath))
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
                        _iconHashMap[fileHash] = meta.ButtonIconPath;
                        SaveHashMap();
                        Debug.WriteLine($"[PageManager] 裁剪图标保存成功：{targetPath}");
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    Debug.WriteLine($"[PageManager] 裁剪图标保存失败（无权限）：{ex.Message}");
                    meta.ButtonIconPath = "Resources/PageButtons/btn_gray.png";
                }
                catch (IOException ex)
                {
                    Debug.WriteLine($"[PageManager] 裁剪图标保存失败（IO）：{ex.Message}");
                    meta.ButtonIconPath = "Resources/PageButtons/btn_gray.png";
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PageManager] 裁剪图标保存失败：{ex.Message}");
                    meta.ButtonIconPath = "Resources/PageButtons/btn_gray.png";
                }
            }
            // 3. 外部图标文件（旧路径，向后兼容）：验证+去重+复制
            else if (!string.IsNullOrEmpty(sourceIconPath) && ValidateIconFile(sourceIconPath))
            {
                // 计算文件哈希，查重
                string fileHash = await CalculateFileHashAsync(sourceIconPath);
                Debug.WriteLine($"[PageManager] 计算文件哈希: {fileHash} (源文件: {sourceIconPath})");
                // 检查哈希表中是否已存在
                if (_iconHashMap.TryGetValue(fileHash, out string? existingPath))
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
                    _iconHashMap[fileHash] = meta.ButtonIconPath;
                    SaveHashMap(); // 持久化映射表
                    Debug.WriteLine($"[PageManager] 外部图标复制成功：{sourceIconPath} -> {targetPath}");
                }
            }
            else
            {
                // 异常情况使用默认图标，符合「异常兜底」
                meta.ButtonIconPath = "Resources/PageButtons/btn_gray.png";
                Debug.WriteLine($"[PageManager] 图标无效，使用默认图标");
            }
                        
            // 2. 清理路径格式
            meta.ButtonIconPath = PathHelper.GetRelativePath(meta.ButtonIconPath);
            meta.FolderPath = meta.FolderPath?.TrimEnd('\\', '/') ?? string.Empty;

            // 3. 保存页面元数据
            await _configService.SavePageMetaAsync(meta);

            // 4. 更新全局配置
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

        public async Task<bool> UpdatePageAsync(PageMeta meta, string? sourceIconPath = null, bool isBuiltin = false, BitmapSource? croppedIcon = null)
        {
            // 逻辑与Create类似，但不需要更新AppConfig.PagesOrder
            await CreatePageAsync(meta, sourceIconPath, isBuiltin, croppedIcon);
            return true;
        }

        /// <summary>
        /// 从哈希映射表中移除指定图标路径的条目。
        /// 支持绝对路径和相对路径两种匹配方式。
        /// </summary>
        public void RemoveIconHashMapping(string iconPath)
        {
            var keysToRemove = _iconHashMap
                .Where(kv => kv.Value == iconPath ||
                             kv.Value == PathHelper.GetRelativePath(iconPath))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in keysToRemove)
            {
                _iconHashMap.Remove(key);
                Debug.WriteLine($"[PageManager] 从 hash map 移除：{key}");
            }

            if (keysToRemove.Count > 0)
            {
                SaveHashMap();
            }
        }

        public async Task<bool> DeletePageAsync(string pageId)
        {
            // ★ 预先读取页面标题，便于审计日志显示"删除了哪个页面"
            var meta = await _configService.LoadPageMetaAsync(pageId);
            string title = meta?.Title ?? pageId;
            try
            {
                AppLog.Info(LogCategory.Page, $"开始删除页面｜ID={pageId}｜标题={title}");

                // 1. 删除页面元数据 %LOCALAPPDATA%\NiceDockCad\Config\Pages\page_{pageId}.json
                string pagesDir = Path.Combine(PathHelper.AppDataDir, "Config", "Pages");
                string pageFilePath = Path.Combine(pagesDir, $"page_{pageId}.json");
                if (File.Exists(pageFilePath))
                {
                    File.Delete(pageFilePath);
                    Debug.WriteLine($"[PageManager] 删除元数据文件：{pageFilePath}");
                }

                // 2. 更新 AppConfig
                AppConfig appConfig = await _configService.LoadAppConfigAsync();
                if (appConfig.PagesOrder.Remove(pageId))
                {
                    await _configService.SaveAppConfigAsync(appConfig);
                    Debug.WriteLine($"[PageManager] 从AppConfig移除页面ID：{pageId}");
                }

                // 3. 清理内存缓存
                IconCacheManager.PageInstances.TryRemove(pageId, out _);
                Debug.WriteLine($"[PageManager] 清理内存缓存：{pageId}");

                // 4. 删除文件缓存 %LOCALAPPDATA%\NiceDockCad\Config\Cache\page_{pageId}_cache.bin
                string cacheDir = Path.Combine(PathHelper.AppDataDir, "Config", "Cache");
                string cacheFilePath = Path.Combine(cacheDir, $"page_{pageId}_cache.bin");
                if (File.Exists(cacheFilePath))
                {
                    File.Delete(cacheFilePath);
                    Debug.WriteLine($"[PageManager] 清理文件缓存：{cacheFilePath}");
                }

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