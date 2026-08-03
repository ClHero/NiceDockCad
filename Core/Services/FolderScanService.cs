using System.Diagnostics;
using System.IO;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 文件夹扫描服务 - 扫描指定目录下的exe和lnk文件
    /// 支持增量对比，返回新增/删除/修改三组文件
    /// </summary>
    public class FolderScanService
    {
        private static readonly HashSet<string> ValidExtensions = new()
        {
            ".exe", ".lnk"
        };

        /// <summary>
        /// 扫描结果
        /// </summary>
        public class ScanResult
        {
            public List<FileEntry> AllFiles { get; set; } = new();
            public int TotalScanned { get; set; }
            public int ValidCount { get; set; }
            public long ScanDurationMs { get; set; }
            public bool FolderAvailable { get; set; } = true;
            public string? ErrorMessage { get; set; }
        }

        /// <summary>
        /// 文件条目
        /// </summary>
        public class FileEntry
        {
            public string FilePath { get; set; } = string.Empty;
            public string DisplayName { get; set; } = string.Empty;
            public DateTime LastWriteTime { get; set; }
        }

        /// <summary>
        /// 全量扫描文件夹
        /// </summary>
        public ScanResult ScanFolder(string folderPath)
        {
            var sw = Stopwatch.StartNew();
            var result = new ScanResult();

            try
            {
                if (!Directory.Exists(folderPath))
                {
                    result.FolderAvailable = false;
                    result.ErrorMessage = "文件夹不存在";
                    return result;
                }

                var files = Directory.GetFiles(folderPath, "*.*", SearchOption.TopDirectoryOnly);
                result.TotalScanned = files.Length;

                foreach (var file in files)
                {
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (!ValidExtensions.Contains(ext)) continue;

                    try
                    {
                        var fi = new FileInfo(file);
                        result.AllFiles.Add(new FileEntry
                        {
                            FilePath = file,
                            DisplayName = Path.GetFileNameWithoutExtension(file),
                            LastWriteTime = fi.LastWriteTimeUtc
                        });
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[FolderScan] 跳过文件 {file}：{ex.Message}");
                    }
                }

                result.ValidCount = result.AllFiles.Count;
            }
            catch (UnauthorizedAccessException)
            {
                result.FolderAvailable = false;
                result.ErrorMessage = "无访问权限";
            }
            catch (Exception ex)
            {
                result.FolderAvailable = false;
                result.ErrorMessage = ex.Message;
            }

            sw.Stop();
            result.ScanDurationMs = sw.ElapsedMilliseconds;

            Debug.WriteLine($"[FolderScan] 扫描完成：总{result.TotalScanned}个，有效{result.ValidCount}个，耗时{result.ScanDurationMs}ms");
            return result;
        }

        /// <summary>
        /// 增量对比：对比缓存与当前文件列表，返回新增/删除/修改三组
        /// </summary>
        public (List<FileEntry> Added, List<string> Removed, List<FileEntry> Modified) Diff(
            List<FileEntry> cachedFiles, List<FileEntry> currentFiles)
        {
            var cachedDict = cachedFiles.ToDictionary(f => f.FilePath, StringComparer.OrdinalIgnoreCase);
            var currentDict = currentFiles.ToDictionary(f => f.FilePath, StringComparer.OrdinalIgnoreCase);

            var added = new List<FileEntry>();
            var removed = new List<string>();
            var modified = new List<FileEntry>();

            // 新增 & 修改
            foreach (var kvp in currentDict)
            {
                if (!cachedDict.ContainsKey(kvp.Key))
                {
                    added.Add(kvp.Value);
                }
                else if (cachedDict[kvp.Key].LastWriteTime != kvp.Value.LastWriteTime)
                {
                    modified.Add(kvp.Value);
                }
            }

            // 删除
            foreach (var kvp in cachedDict)
            {
                if (!currentDict.ContainsKey(kvp.Key))
                {
                    removed.Add(kvp.Key);
                }
            }

            Debug.WriteLine($"[FolderScan] 增量对比：新增{added.Count}，删除{removed.Count}，修改{modified.Count}");
            return (added, removed, modified);
        }
    }
}
