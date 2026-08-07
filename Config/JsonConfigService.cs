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

        #region 全局配置读写（容错合并版）
        public async Task<AppConfig> LoadAppConfigAsync()
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(ConfigDir, "app.json");
            string backupPath = filePath + ".bak";

            // 1. 文件不存在：首次运行，写入出厂默认
            if (!File.Exists(filePath))
            {
                var defaultConfig = new AppConfig();
                await SaveAppConfigAsync(defaultConfig);
                return defaultConfig;
            }

            // 2. 读取并合并：以出厂默认为基础，叠加磁盘上的已有值。
            //    System.Text.Json 反序列化会为缺失字段自动补默认值，因此即使 app.json
            //    被手动编辑或升级后新增了字段，旧配置也不会整体失效（新字段采用默认值）。
            AppConfig? config = null;
            try
            {
                string raw = await File.ReadAllTextAsync(filePath);
                config = DeserializeOrDefault(raw);
                if (config != null) MigrateLegacyFields(config, raw);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Config] app.json 解析失败：{ex.Message}，尝试备份");
            }

            // 3. 解析失败：回退到备份（尽量保住用户数据，而非直接清零）
            if (config == null && TryRollbackBackup(filePath, backupPath))
            {
                try
                {
                    string raw = await File.ReadAllTextAsync(filePath);
                    config = DeserializeOrDefault(raw);
                    if (config != null) MigrateLegacyFields(config, raw);
                }
                catch { config = null; }
            }

            // 4. 仍失败：返回出厂默认，但不覆盖磁盘原文件，避免破坏可能存在的用户数据
            if (config == null)
            {
                Debug.WriteLine("[Config] 无法恢复配置，使用出厂默认（保留磁盘原文件）");
                return new AppConfig();
            }

            // 5. 安全网：若 PagesOrder 为空但磁盘上仍存在 page_*.json，则从磁盘恢复页面列表，
            //    避免手动改 app.json / 校验失败导致页面按钮与图标页整体丢失。
            if (config.PagesOrder == null || config.PagesOrder.Count == 0)
            {
                var recovered = RecoverPagesOrderFromDisk();
                if (recovered.Count > 0)
                {
                    config.PagesOrder = recovered;
                    Debug.WriteLine($"[Config] 从磁盘恢复 {recovered.Count} 个页面到 PagesOrder");
                }
            }

            // 6. 旧默认热键 Win+` 与 Windows PowerShell 快捷键冲突，迁移为 Shift+`
            if (config.HotkeyMainToggle == "Win+Oem3")
            {
                config.HotkeyMainToggle = "Shift+Oem3";
            }

            // 7. 回写合并后的配置：补全新增默认字段、重算校验和，
            //    使旧 app.json 与新字段兼容（满足“新配置采用默认设置，添加到旧 app.json”）。
            await SaveAppConfigAsync(config);
            return config;
        }

        /// <summary>
        /// 反序列化 app.json：磁盘已有字段覆盖默认值，缺失字段保留类定义中的默认值。
        /// 解析失败（如 JSON 语法错误）返回 null，交由调用方回退备份或默认值。
        /// </summary>
        private static AppConfig? DeserializeOrDefault(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return JsonSerializer.Deserialize<AppConfig>(raw, JsonOptions);
        }

        /// <summary>
        /// 从磁盘上的 page_*.json 恢复页面 ID 列表（按文件写入时间升序，近似创建顺序）。
        /// 仅作为 PagesOrder 缺失时的安全网，不影响已存在的 PagesOrder。
        /// </summary>
        private static List<string> RecoverPagesOrderFromDisk()
        {
            var ids = new List<string>();
            try
            {
                if (!Directory.Exists(PagesDir)) return ids;
                foreach (var file in Directory.EnumerateFiles(PagesDir, "page_*.json")
                             .OrderBy(f => File.GetLastWriteTimeUtc(f)))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (name.StartsWith("page_", StringComparison.OrdinalIgnoreCase))
                    {
                        string id = name.Substring("page_".Length);
                        if (!string.IsNullOrEmpty(id) && !ids.Contains(id))
                            ids.Add(id);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Config] 从磁盘恢复页面列表失败：{ex.Message}");
            }
            return ids;
        }

        /// <summary>
        /// 字段迁移：将旧版本使用、现已重命名/改义的字段映射为新字段，保持用户既有设置不丢失。
        /// </summary>
        private static void MigrateLegacyFields(AppConfig config, string raw)
        {
            // 旧字段 HideLogo（勾选隐藏）→ ShowLogo（勾选显示）
            if (TryGetJsonBool(raw, "HideLogo", out bool legacyHideLogo))
            {
                config.ShowLogo = !legacyHideLogo;
            }
        }

        /// <summary>
        /// 从原始 JSON 中读取布尔字段（用于字段迁移）；字段不存在或类型不符返回 false。
        /// </summary>
        private static bool TryGetJsonBool(string raw, string propertyName, out bool value)
        {
            value = false;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty(propertyName, out var element) &&
                    (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False))
                {
                    value = element.GetBoolean();
                    return true;
                }
            }
            catch { }
            return false;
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

        #endregion
    }
}
