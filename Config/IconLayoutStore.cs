using NiceDockCad.Core.Helpers;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 图标布局持久化存储。
    /// 以 FilePath 为稳定键，保存每个图标的 GridRow / GridColumn / OrderIndex。
    /// 存储路径：%LOCALAPPDATA%\NiceDockCad\Config\icon_layout_{pageId}.json
    /// </summary>
    public static class IconLayoutStore
    {
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        /// <summary>布局条目：FilePath → (Row, Col, Order)</summary>
        private class LayoutEntry
        {
            public string Key { get; set; } = string.Empty;
            public int Row { get; set; }
            public int Col { get; set; }
            public int Order { get; set; }
        }

        private static string GetFilePath(string pageId)
        {
            string dir = Path.Combine(PathHelper.AppDataDir, "Config");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"icon_layout_{SanitizeFileName(pageId)}.json");
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        /// <summary>
        /// 保存指定页面的图标布局。
        /// </summary>
        public static void Save(string pageId, IEnumerable<CachedIcon> icons)
        {
            var entries = icons.Select(icon => new LayoutEntry
            {
                Key = icon.FilePath ?? icon.Name, // fallback: 用 Name 做键
                Row = icon.GridRow,
                Col = icon.GridColumn,
                Order = icon.OrderIndex,
            }).ToList();
            SaveEntries(pageId, entries);
        }

        /// <summary>
        /// ★ 重命名后迁移布局键：本存储以 FilePath 为稳定键，路径一变旧槽位就成了孤儿，
        ///   RenderIcons 会以「新键查不到布局」把图标重新分配到别的格子（表现为改名后图标跳位）。
        /// </summary>
        public static void RenameKey(string pageId, string oldKey, string newKey)
        {
            if (string.IsNullOrWhiteSpace(oldKey) || string.IsNullOrWhiteSpace(newKey)
                || string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase)) return;

            var layout = Load(pageId);
            if (!layout.TryGetValue(oldKey, out var pos)) return;
            layout.Remove(oldKey);
            layout[newKey] = pos;
            SaveEntries(pageId, layout.Select(kv => new LayoutEntry
            {
                Key = kv.Key, Row = kv.Value.Row, Col = kv.Value.Col, Order = kv.Value.Order,
            }));
        }

        /// <summary>原子写：独立临时文件 + 单步覆盖替换（与 JsonConfigService 同一约定）。</summary>
        private static void SaveEntries(string pageId, IEnumerable<LayoutEntry> entries)
        {
            // ★ 旧实现 File.WriteAllText 直接覆盖目标文件，写入中途异常/断电会截断布局文件；
            //   临时文件名带 Guid，并发保存同一页面时也不会互相删除对方的文件。
            string? tempPath = null;
            try
            {
                string json = JsonSerializer.Serialize(entries.ToList(), _jsonOptions);
                string filePath = GetFilePath(pageId);
                tempPath = filePath + $".{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, filePath, overwrite: true);
                tempPath = null;
                Debug.WriteLine($"[IconLayoutStore] 已保存布局，PageId={pageId}");
            }
            catch (Exception ex)
            {
                // 只清理本次自己的临时文件，绝不触碰目标文件（旧布局仍完整可读）
                if (tempPath != null)
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
                Debug.WriteLine($"[IconLayoutStore] 保存布局失败：{ex.Message}");
            }
        }

        /// <summary>删除指定页面的布局文件（页面删除时清理，避免孤儿文件残留）。</summary>
        public static void Delete(string pageId)
        {
            try
            {
                string path = GetFilePath(pageId);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconLayoutStore] 删除布局失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 加载指定页面的图标布局。返回以 Key 为索引的字典。
        /// 若文件不存在或格式错误，返回空字典（回退到默认排列）。
        /// </summary>
        public static Dictionary<string, (int Row, int Col, int Order)> Load(string pageId)
        {
            try
            {
                string path = GetFilePath(pageId);
                if (!File.Exists(path))
                {
                    Debug.WriteLine($"[IconLayoutStore] 布局文件不存在，回退默认排列。PageId={pageId}");
                    return new Dictionary<string, (int, int, int)>();
                }

                string json = File.ReadAllText(path);
                var entries = JsonSerializer.Deserialize<List<LayoutEntry>>(json, _jsonOptions);
                if (entries == null || entries.Count == 0)
                    return new Dictionary<string, (int, int, int)>();

                var dict = new Dictionary<string, (int, int, int)>();
                foreach (var entry in entries)
                {
                    if (!string.IsNullOrEmpty(entry.Key))
                        dict[entry.Key] = (entry.Row, entry.Col, entry.Order);
                }

                Debug.WriteLine($"[IconLayoutStore] 已加载布局，PageId={pageId}，条目数={dict.Count}");
                return dict;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconLayoutStore] 加载布局失败，回退默认排列：{ex.Message}");
                return new Dictionary<string, (int, int, int)>();
            }
        }
    }
}
