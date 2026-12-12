using System.Text.Json;
using System.Windows.Forms;

namespace 文件整理助手;

/// <summary>
/// 批量解压消息桥接服务。
/// </summary>
public class ArchiveBridgeService
{
    private readonly Action<string, object?> _send;
    private readonly ArchiveExtractor _extractor = new();
    private readonly ArchiveFailureExporter _failureExporter = new();
    private CancellationTokenSource? _cancellation;
    private DateTime _lastProgressSent = DateTime.MinValue;

    /// <summary>
    /// 创建批量解压桥接服务。
    /// </summary>
    /// <param name="send">消息发送委托。</param>
    public ArchiveBridgeService(Action<string, object?> send)
    {
        _send = send;
    }

    /// <summary>
    /// 开始批量解压。
    /// </summary>
    /// <param name="payload">前端消息参数。</param>
    /// <param name="scanRoot">本次扫描根目录。</param>
    public async Task StartAsync(JsonElement payload, string? scanRoot)
    {
        if (_cancellation != null)
        {
            Send("archive.done", new { ok = false, message = "已有解压任务正在运行。" });
            return;
        }

        var requested = GetStringArray(payload, "files");
        var conflict = GetString(payload, "conflict") switch
        {
            "merge" => ArchiveConflictMode.Merge,
            "skip" => ArchiveConflictMode.Skip,
            _ => ArchiveConflictMode.Rename
        };

        var invalidItems = new List<object>();
        var accepted = new List<string>();
        foreach (string path in requested.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string reason = ValidateArchive(path, scanRoot);
            if (reason.Length == 0)
                accepted.Add(Path.GetFullPath(path));
            else
                invalidItems.Add(new { path, reason });
        }

        if (accepted.Count == 0)
        {
            Send("archive.done", new
            {
                ok = invalidItems.Count == 0,
                message = invalidItems.Count == 0 ? "没有可解压的压缩文件。" : "所选文件均无法解压。",
                cancelled = false,
                succeeded = 0,
                skipped = 0,
                items = Array.Empty<object>(),
                invalidItems
            });
            return;
        }

        _cancellation = new CancellationTokenSource();
        try
        {
            var progress = new Progress<ArchiveExtractProgress>(OnProgress);
            var result = await _extractor.ExtractAsync(
                accepted,
                conflict,
                progress,
                _cancellation.Token);

            Send("archive.done", new
            {
                ok = true,
                cancelled = result.Cancelled,
                result.Succeeded,
                result.Skipped,
                items = result.Items.Select(item => new
                {
                    item.ArchivePath,
                    item.DestinationFolder,
                    item.Succeeded,
                    item.Skipped,
                    item.Reason
                }).ToArray(),
                invalidItems
            });
        }
        catch (Exception ex)
        {
            Send("archive.done", new { ok = false, message = "解压失败：" + ex.Message });
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
        }
    }

    /// <summary>
    /// 取消当前批量解压。
    /// </summary>
    public void Cancel()
    {
        _cancellation?.Cancel();
    }

    /// <summary>
    /// 导出本次 EXE 运行期间记录的解压失败清单。
    /// </summary>
    /// <param name="payload">包含 items 数组的前端消息参数。</param>
    public async Task ExportFailuresAsync(JsonElement payload)
    {
        var items = ParseFailureItems(payload);
        if (items.Count == 0)
        {
            Send("archive.failures.export.done", new
            {
                ok = false,
                message = "当前没有可导出的解压失败明细。"
            });
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "导出解压失败清单",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            DefaultExt = "xlsx",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"解压失败清单_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
        };
        if (dialog.ShowDialog() != DialogResult.OK)
        {
            Send("archive.failures.export.done", new
            {
                ok = false,
                cancelled = true,
                message = "已取消导出。"
            });
            return;
        }

        try
        {
            await _failureExporter.ExportAsync(items, dialog.FileName);
            Send("archive.failures.export.done", new
            {
                ok = true,
                path = dialog.FileName,
                count = items.Count
            });
        }
        catch (Exception ex)
        {
            Send("archive.failures.export.done", new
            {
                ok = false,
                message = "导出失败：" + ex.Message
            });
        }
    }

    private void OnProgress(ArchiveExtractProgress progress)
    {
        var now = DateTime.UtcNow;
        if (progress.Percent < 100 && (now - _lastProgressSent).TotalMilliseconds < 100)
            return;
        _lastProgressSent = now;

        Send("archive.progress", new
        {
            archivePath = progress.ArchivePath,
            currentEntry = progress.CurrentEntry,
            archiveIndex = progress.ArchiveIndex,
            archiveCount = progress.ArchiveCount,
            percent = progress.Percent
        });
    }

    private static string ValidateArchive(string path, string? scanRoot)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(scanRoot) ||
                !FolderSafety.IsPathWithinRoot(scanRoot, path))
                return "文件不在本次扫描范围内";
            if (!File.Exists(path))
                return "文件已不存在";
            if (!ArchiveExtractor.IsSupportedArchive(path))
                return "不是受支持的压缩文件";
            return "";
        }
        catch
        {
            return "文件路径无效";
        }
    }

    private void Send(string type, object? payload)
    {
        _send(type, payload);
    }

    private static string? GetString(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(name, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static List<string> GetStringArray(JsonElement element, string name)
    {
        var result = new List<string>();
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(name, out var items) ||
            items.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in items.EnumerateArray())
        {
            string? value = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (!string.IsNullOrWhiteSpace(value))
                result.Add(value);
        }
        return result;
    }

    private static List<ArchiveFailureExportItem> ParseFailureItems(JsonElement element)
    {
        var result = new List<ArchiveFailureExportItem>();
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("items", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            string archivePath = GetString(item, "archivePath") ?? "";
            string reason = GetString(item, "reason") ?? "未知原因";
            result.Add(new ArchiveFailureExportItem(
                archivePath,
                GetString(item, "destinationFolder"),
                reason,
                GetString(item, "batchLabel")));
        }
        return result;
    }
}
