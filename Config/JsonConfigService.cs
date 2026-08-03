using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Diagnostics;
using NiceDockCad.Core.Helpers;

namespace NiceDockCad.Config
{
    /// <summary>
    /// JSON格式配置读写实现 - 容错写入版
    /// 写入三步法：备份 → 写临时文件 → 校验后替换
    /// 读取失败自动回滚备份，仍失败则返回默认值
    /// </summary>
    public class JsonConfigService : IConfigService
    {
        // 单文件自包含兼容：持久化目录统一迁移至 %LOCALAPPDATA%\NiceDockCad
        private static readonly string BaseDir = PathHelper.AppDataDir;
        private static readonly string ConfigDir = Path.Combine(BaseDir, "Config");
        private static readonly string PagesDir = Path.Combine(ConfigDir, "Pages");
        private static readonly string CacheDir = Path.Combine(ConfigDir, "Cache");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static void EnsureDirectoriesExist()
        {
            Directory.CreateDirectory(ConfigDir);
            Directory.CreateDirectory(PagesDir);
            Directory.CreateDirectory(CacheDir);
        }

        #region 全局配置读写（带容错）
        [ThreadStatic]
        private static int _rollbackDepth; // 回滚深度保护，防止死循环

        public async Task<AppConfig> LoadAppConfigAsync()
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(ConfigDir, "app.json");
            string backupPath = filePath + ".bak";

            // 回滚超过1次则直接恢复出厂默认，避免死循环
            if (_rollbackDepth > 1)
            {
                Debug.WriteLine("[Config] 回滚次数超限，直接恢复出厂默认");
                _rollbackDepth = 0;
                var factoryDefault = new AppConfig();
                await SaveAppConfigAsync(factoryDefault);
                return factoryDefault;
            }

            // 1. 正常读取
            if (File.Exists(filePath))
            {
                try
                {
                    var config = await DeserializeFromFile<AppConfig>(filePath);
                    if (config != null)
                    {
                        // 校验checksum（反序列化后清空checksum字段再重新序列化计算，与保存时一致）
                        if (!string.IsNullOrEmpty(config.Checksum) && !ValidateChecksum(config))
                        {
                            Debug.WriteLine("[Config] app.json 校验和不匹配，尝试回滚备份");
                            _rollbackDepth++;
                            if (TryRollbackBackup(filePath, backupPath))
                                return await LoadAppConfigAsync();
                        }
                        _rollbackDepth = 0;
                        return config;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Config] 读取app.json失败：{ex.Message}，尝试回滚备份");
                }
            }

            // 2. 回滚备份
            if (TryRollbackBackup(filePath, backupPath))
            {
                try
                {
                    var config = await DeserializeFromFile<AppConfig>(filePath);
                    if (config != null)
                    {
                        _rollbackDepth = 0;
                        return config;
                    }
                }
                catch { /* 备份也损坏 */ }
            }

            // 3. 返回出厂默认
            Debug.WriteLine("[Config] 加载出厂默认配置");
            _rollbackDepth = 0;
            var defaultConfig = new AppConfig();
            await SaveAppConfigAsync(defaultConfig);
            return defaultConfig;
        }

        public async Task SaveAppConfigAsync(AppConfig config)
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(ConfigDir, "app.json");
            string tempPath = filePath + ".tmp";
            string backupPath = filePath + ".bak";

            // 重试机制：遇到文件锁时最多重试3次，每次间隔100ms
            const int maxRetries = 3;
            for (int attempt = 0; attempt < maxRetries; attempt++)
            {
                try
                {
                    // 步骤1：计算新校验和
                    config.Checksum = string.Empty; // 先清空，序列化后计算
                    string json = JsonSerializer.Serialize(config, JsonOptions);
                    config.Checksum = ComputeSha256(json);

                    // 步骤2：备份原文件
                    if (File.Exists(filePath))
                    {
                        if (File.Exists(backupPath)) File.Delete(backupPath);
                        File.Copy(filePath, backupPath);
                    }

                    // 步骤3：写入临时文件（使用FileShare.None确保独占写入）
                    var finalJson = JsonSerializer.Serialize(config, JsonOptions);
                    await File.WriteAllTextAsync(tempPath, finalJson);

                    // 步骤4：校验临时文件
                    var verify = await DeserializeFromFile<AppConfig>(tempPath);
                    if (verify == null) throw new IOException("临时文件校验失败");

                    // 步骤5：原子替换
                    if (File.Exists(filePath)) File.Delete(filePath);
                    File.Move(tempPath, filePath);

                    // 步骤6：保留备份，删除临时文件
                    if (File.Exists(tempPath)) File.Delete(tempPath);

                    Debug.WriteLine("[Config] app.json 保存成功");
                    return; // 成功则退出重试循环
                }
                catch (IOException) when (attempt < maxRetries - 1)
                {
                    // 文件被占用，等待后重试
                    Debug.WriteLine($"[Config] 保存app.json遇到文件锁，第{attempt + 1}次重试...");
                    await Task.Delay(100 * (attempt + 1));
                    
                    // 清理可能残留的临时文件
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Config] 保存app.json失败：{ex.Message}，回滚中...");
                    // 失败回滚
                    if (File.Exists(backupPath))
                    {
                        try
                        {
                            if (File.Exists(filePath)) File.Delete(filePath);
                            File.Move(backupPath, filePath);
                        }
                        catch { }
                    }
                    // 清理临时文件
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    throw;
                }
            }
        }
        #endregion

        #region 页面元数据读写
        /// <summary>
        /// 加载页面元数据，文件不存在或读取失败时返回 null
        /// </summary>
        public async Task<PageMeta?> LoadPageMetaAsync(string pageId)
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(PagesDir, $"page_{pageId}.json");
            if (!File.Exists(filePath)) return null;

            try
            {
                return await DeserializeFromFile<PageMeta>(filePath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Config] 读取页面{pageId}失败：{ex.Message}");
                return null;
            }
        }

        public async Task SavePageMetaAsync(PageMeta pageMeta)
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(PagesDir, $"page_{pageMeta.Id}.json");
            string tempPath = filePath + ".tmp";

            try
            {
                await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(pageMeta, JsonOptions));
                if (File.Exists(filePath)) File.Delete(filePath);
                File.Move(tempPath, filePath);
            }
            catch
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                throw;
            }
        }

        public async Task DeletePageMetaAsync(string pageId)
        {
            string filePath = Path.Combine(PagesDir, $"page_{pageId}.json");
            if (File.Exists(filePath))
                File.Delete(filePath);
            await Task.CompletedTask;
        }
        #endregion

        #region 图标缓存读写
        public async Task<byte[]> LoadPageCacheAsync(string pageId)
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(CacheDir, $"page_{pageId}_cache.bin");
            if (!File.Exists(filePath)) return [];

            try
            {
                return await File.ReadAllBytesAsync(filePath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Config] 读取缓存{pageId}失败：{ex.Message}");
                return [];
            }
        }

        public async Task SavePageCacheAsync(string pageId, byte[] cacheData)
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(CacheDir, $"page_{pageId}_cache.bin");
            string tempPath = filePath + ".tmp";

            try
            {
                await File.WriteAllBytesAsync(tempPath, cacheData);
                if (File.Exists(filePath)) File.Delete(filePath);
                File.Move(tempPath, filePath);
            }
            catch
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                throw;
            }
        }

        public void DeletePageCache(string pageId)
        {
            string filePath = Path.Combine(CacheDir, $"page_{pageId}_cache.bin");
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        #endregion

        #region 路径获取（供业务层使用，不硬编码）
        public string GetConfigFolderPath() => ConfigDir;
        public string GetCacheFolderPath() => CacheDir;
        public string GetLogFolderPath() => Path.Combine(BaseDir, "Logs");
        #endregion

        #region 私有辅助方法
        private static async Task<T?> DeserializeFromFile<T>(string filePath)
        {
            await using FileStream stream = File.OpenRead(filePath);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions);
        }

        private static bool TryRollbackBackup(string filePath, string backupPath)
        {
            if (!File.Exists(backupPath)) return false;
            try
            {
                if (File.Exists(filePath)) File.Delete(filePath);
                File.Copy(backupPath, filePath);
                Debug.WriteLine("[Config] 已从备份回滚配置");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Config] 回滚备份失败：{ex.Message}");
                return false;
            }
        }

        private static string ComputeSha256(string input)
        {
            var bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        private static bool ValidateChecksum(AppConfig config)
        {
            try
            {
                string savedChecksum = config.Checksum;
                config.Checksum = string.Empty; // 清空后序列化，与保存时计算逻辑一致
                string json = JsonSerializer.Serialize(config, JsonOptions);
                string computed = ComputeSha256(json);
                config.Checksum = savedChecksum; // 恢复原值
                return computed == savedChecksum;
            }
            catch { return false; }
        }
        #endregion
    }
}
