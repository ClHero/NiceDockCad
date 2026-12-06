using NiceDockCad.Core.Helpers;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace NiceDockCad.Config
{
    /// <summary>
    /// JSON格式配置读写实现 - 容错写入版
    /// 写入三步法：备份 → 写临时文件 → 校验后替换
    /// 读取失败自动回滚备份，仍失败则返回默认值
    /// </summary>
    public class JsonConfigService : IConfigService
    {
        // 单文件自包含兼容：持久化目录统一迁移至 %LOCALAPPDATA%\NiceDockCad。
        // ★ 改为【实例字段】而非 static readonly：原实现把路径焊死在类型上，
        //   单元测试无法把写盘重定向到临时目录（跑一次测试就会污染用户真实配置）。
        //   WriteLock 仍保持 static —— 并发保存的串行化语义与实例数量无关。
        private readonly string _baseDir;
        private readonly string _configDir;
        private readonly string _pagesDir;
        private readonly string _cacheDir;

        /// <summary>
        /// 默认使用 %LOCALAPPDATA%\NiceDockCad；传入 configRoot 可把整套目录重定向到临时目录，
        /// 仅供单元测试 / 备份演练。生产代码一律用无参构造，行为与改造前完全一致。
        /// </summary>
        public JsonConfigService(string? configRoot = null)
        {
            _baseDir = string.IsNullOrWhiteSpace(configRoot) ? PathHelper.AppDataDir : configRoot;
            _configDir = Path.Combine(_baseDir, "Config");
            _pagesDir = Path.Combine(_configDir, "Pages");
            _cacheDir = Path.Combine(_configDir, "Cache");
        }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        /// <summary>
        /// 写盘串行锁：同一时刻只允许一个「备份 → 写临时 → 原子替换」序列在跑。
        /// <para>
        /// ★ 为什么必须：拖不透明度滑块等高频操作会触发多路并发保存（防抖定时器 + 其它事件路径），
        /// 旧实现各保存共享同一个 <c>app.json.tmp</c> / <c>.bak</c> 路径 —— 一路的清理/回滚会删掉
        /// 另一路刚写好的临时文件，最终抛出 "Could not find file '...app.json.tmp'"
        /// 且异常从 async void 冒到 Dispatcher 导致崩溃（正是用户遇到的报错）。
        /// 用 static（而非实例）锁，因为各处 new 出的 JsonConfigService 是不同实例，
        /// 实例锁管不住它们之间的并发。
        /// </para>
        /// </summary>
        private static readonly SemaphoreSlim WriteLock = new(1, 1);

        private void EnsureDirectoriesExist()
        {
            Directory.CreateDirectory(_configDir);
            Directory.CreateDirectory(_pagesDir);
            Directory.CreateDirectory(_cacheDir);
        }

        #region 全局配置读写（容错合并版）
        public async Task<AppConfig> LoadAppConfigAsync()
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(_configDir, "app.json");
            string backupPath = filePath + ".bak";

            // 1. 文件不存在：首次运行，写入出厂默认
            if (!File.Exists(filePath))
            {
                var defaultConfig = new AppConfig();
                await SaveAppConfigAsync(defaultConfig);
                return defaultConfig;
            }

            // ★ 仅在“确实发生了迁移/修复”时才回写磁盘。
            //   此前无论配置是否已是最新的，Load 末尾都无条件 Save 一次，
            //   使“读一次配置”实际变成 1 次读 + 1 次写（约 6 次文件操作），
            //   而启动路径上会 Load 多次，纯属浪费。未变化时不写盘不影响正确性：
            //   缺失字段由 System.Text.Json 在反序列化时补默认值，运行时读到的是完整对象。
            bool needsWrite = false;

            // 2. 读取并合并：以出厂默认为基础，叠加磁盘上的已有值。
            //    System.Text.Json 反序列化会为缺失字段自动补默认值，因此即使 app.json
            //    被手动编辑或升级后新增了字段，旧配置也不会整体失效（新字段采用默认值）。
            AppConfig? config = null;
            try
            {
                string raw = await File.ReadAllTextAsync(filePath);
                config = DeserializeOrDefault(raw);
                if (config != null && MigrateLegacyFields(config, raw)) needsWrite = true;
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
                    if (config != null && MigrateLegacyFields(config, raw)) needsWrite = true;
                }
                catch { config = null; }
                // 已从备份恢复，磁盘内容需要固化一次
                if (config != null) needsWrite = true;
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
                    needsWrite = true;
                    Debug.WriteLine($"[Config] 从磁盘恢复 {recovered.Count} 个页面到 PagesOrder");
                }
            }

            // 6. 旧默认热键 Win+` 与 Windows PowerShell 快捷键冲突，迁移为 Shift+`
            if (config.HotkeyMainToggle == "Win+Oem3")
            {
                config.HotkeyMainToggle = "Shift+Oem3";
                needsWrite = true;
            }

            // 7. 仅在需要时回写：使旧 app.json 与新字段兼容（满足“新配置采用默认设置，添加到旧 app.json”）。
            if (needsWrite)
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
        private List<string> RecoverPagesOrderFromDisk()
        {
            var ids = new List<string>();
            try
            {
                if (!Directory.Exists(_pagesDir)) return ids;
                foreach (var file in Directory.EnumerateFiles(_pagesDir, "page_*.json")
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
        /// <returns>是否实际发生了迁移（供调用方判断是否需要回写磁盘）</returns>
        private static bool MigrateLegacyFields(AppConfig config, string raw)
        {
            // 旧字段 HideLogo（勾选隐藏）→ ShowLogo（勾选显示）
            if (TryGetJsonBool(raw, "HideLogo", out bool legacyHideLogo))
            {
                config.ShowLogo = !legacyHideLogo;
                return true;
            }
            return false;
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

        /// <summary>
        /// 保存应用配置（三步法：备份 → 写临时文件 → 校验后单步覆盖替换）。
        /// <para>
        /// 关于校验和：原先每次保存都会把 SHA256 写进 <c>AppConfig.Checksum</c>，但读取路径从未校验它，
        /// 属于"只写不验"的死机制。且它无法可靠工作——校验需把对象再序列化一遍比对，
        /// 而序列化往返不保证字节级一致（double 的 1.0/1 等），误判会把用户配置回滚成旧备份，
        /// 代价远大于收益。故移除该字段，容错改由「解析失败 → 回滚 .bak → PagesOrder 从磁盘恢复」承担。
        /// </para>
        /// </summary>
        public async Task SaveAppConfigAsync(AppConfig config)
        {
            EnsureDirectoriesExist();
            string filePath = Path.Combine(_configDir, "app.json");
            string backupPath = filePath + ".bak";

            // 写盘串行化：防并发保存互相删除 tmp/backup（见 WriteLock 注释）
            await WriteLock.WaitAsync();
            try
            {
                // ★ 每个调用使用独立的临时文件名：即使将来出现绕过锁的并发
                //   （例如两个进程同时跑本应用），也不会误删另一路的临时文件。
                string tempPath = filePath + $".{Guid.NewGuid():N}.tmp";

                // 重试机制：遇到文件锁时最多重试3次，每次间隔100ms
                const int maxRetries = 3;
                for (int attempt = 0; attempt < maxRetries; attempt++)
                {
                    try
                    {
                        // 步骤1：序列化（不再计算 Checksum —— 见方法末注释）
                        var finalJson = JsonSerializer.Serialize(config, JsonOptions);

                        // 步骤2：备份原文件。单步覆盖，禁止「先删后拷」——
                        // 删除与拷贝之间若失败（文件锁/磁盘满），.bak 会凭空消失且旧配置再也无法回滚。
                        if (File.Exists(filePath))
                            File.Copy(filePath, backupPath, overwrite: true);

                        // 步骤3：写入临时文件
                        await File.WriteAllTextAsync(tempPath, finalJson);

                        // 步骤4：校验临时文件
                        var verify = await DeserializeFromFile<AppConfig>(tempPath);
                        if (verify == null) throw new IOException("临时文件校验失败");

                        // 步骤5：原子替换。
                        // 用单步 overwrite 移动，取代原先的「先 Delete 再 Move」——
                        // 那两步之间若进程被杀/断电，app.json 会被删掉而临时文件尚未就位，配置直接丢失。
                        File.Move(tempPath, filePath, overwrite: true);

                        Debug.WriteLine("[Config] app.json 保存成功");
                        return; // 成功则退出重试循环
                    }
                    catch (IOException) when (attempt < maxRetries - 1)
                    {
                        // 文件被占用，等待后重试
                        Debug.WriteLine($"[Config] 保存app.json遇到文件锁，第{attempt + 1}次重试...");
                        await Task.Delay(100 * (attempt + 1));

                        // 只清理本次调用自己的临时文件（路径唯一，不会误删其它保存的）
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[Config] 保存app.json失败：{ex.Message}，回滚中...");
                        // 清理本次临时文件（路径唯一）
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                        // 失败回滚：单步覆盖，避免删除后移动失败导致两头空。
                        // 用 Copy 而非 Move，保留 .bak 供后续启动再次恢复。
                        if (File.Exists(backupPath))
                        {
                            try
                            {
                                File.Copy(backupPath, filePath, overwrite: true);
                            }
                            catch { }
                        }
                        throw;
                    }
                }
            }
            finally
            {
                WriteLock.Release();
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
            string filePath = Path.Combine(_pagesDir, $"page_{pageId}.json");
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
            string filePath = Path.Combine(_pagesDir, $"page_{pageMeta.Id}.json");
            string tempPath = filePath + $".{Guid.NewGuid():N}.tmp";

            // 与 app.json 共用写锁：同页并发保存时不再互相删除临时文件
            await WriteLock.WaitAsync();
            try
            {
                await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(pageMeta, JsonOptions));
                // 单步覆盖替换：避免「先 Delete 再 Move」两步之间异常导致文件丢失
                File.Move(tempPath, filePath, overwrite: true);
            }
            catch
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                throw;
            }
            finally
            {
                WriteLock.Release();
            }
        }

        public async Task DeletePageMetaAsync(string pageId)
        {
            string filePath = Path.Combine(_pagesDir, $"page_{pageId}.json");
            if (File.Exists(filePath))
                File.Delete(filePath);
            await Task.CompletedTask;
        }
        #endregion

        #region 图标缓存读写
        /// <summary>
        /// 页面图标缓存文件名。扩展名用 <c>.json</c>：
        /// 内容是 <c>List&lt;CachedIcon&gt;</c> 的 JSON（<c>IconPage</c> 写入），
        /// 历史上叫 <c>.bin</c> 是沿用了早期二进制方案的命名，长期误导。
        /// </summary>
        private string PageCachePath(string pageId)
            => Path.Combine(_cacheDir, $"page_{pageId}_cache.json");

        /// <summary>历史遗留的同名 .bin 路径（内容与 .json 版一致，仅扩展名不同）</summary>
        private string LegacyPageCachePath(string pageId)
            => Path.Combine(_cacheDir, $"page_{pageId}_cache.bin");

        public async Task<byte[]> LoadPageCacheAsync(string pageId)
        {
            EnsureDirectoriesExist();
            string filePath = PageCachePath(pageId);

            // 历史迁移：老版本写的是同名的 .bin（内容同为 JSON），读一次后搬到新路径
            if (!File.Exists(filePath))
            {
                string legacy = LegacyPageCachePath(pageId);
                if (File.Exists(legacy))
                {
                    try
                    {
                        File.Move(legacy, filePath, overwrite: true);
                        Debug.WriteLine($"[Config] 已迁移历史缓存文件：{Path.GetFileName(legacy)} → {Path.GetFileName(filePath)}");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[Config] 迁移历史缓存文件失败：{ex.Message}");
                    }
                }
            }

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
            string filePath = PageCachePath(pageId);
            string tempPath = filePath + $".{Guid.NewGuid():N}.tmp";

            // 与 app.json 共用写锁：同页并发保存时不再互相删除临时文件
            await WriteLock.WaitAsync();
            try
            {
                await File.WriteAllBytesAsync(tempPath, cacheData);
                // 单步覆盖替换：避免「先 Delete 再 Move」两步之间异常导致文件丢失
                File.Move(tempPath, filePath, overwrite: true);

                // 清理历史遗留的同名 .bin，避免同一份数据留两份
                string legacy = LegacyPageCachePath(pageId);
                if (File.Exists(legacy))
                {
                    try { File.Delete(legacy); } catch { }
                }
            }
            catch
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                throw;
            }
            finally
            {
                WriteLock.Release();
            }
        }

        public void DeletePageCache(string pageId)
        {
            foreach (var path in new[] { PageCachePath(pageId), LegacyPageCachePath(pageId) })
            {
                if (File.Exists(path))
                {
                    try { File.Delete(path); } catch { }
                }
            }
        }
        #endregion

        #region 路径获取（供业务层使用，不硬编码）
        public string GetConfigFolderPath() => _configDir;
        public string GetCacheFolderPath() => _cacheDir;
        public string GetLogFolderPath() => Path.Combine(_baseDir, "Logs");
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
                // ★ 单步覆盖回滚：旧实现先 Delete(app.json) 再 Copy，
                //   Copy 一旦失败（文件锁/权限/磁盘满），app.json 就凭空消失；
                //   下次启动命中「文件不存在」分支写入出厂默认，用户配置永久丢失
                //   （.bak 明明还在，却再也不会被读取）。
                File.Copy(backupPath, filePath, overwrite: true);
                Debug.WriteLine("[Config] 已从备份回滚配置");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Config] 回滚备份失败：{ex.Message}");
                return false;
            }
        }

        #endregion
    }
}
