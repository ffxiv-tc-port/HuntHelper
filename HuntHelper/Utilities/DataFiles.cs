using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Utility;

namespace HuntHelper.Utilities;

/// <summary>
/// 使用者資料檔（列車清單、出現點狀態）的讀寫。
/// 契約：寫入一律先寫暫存檔、落盤再取代，寫到一半被中斷時舊檔仍完整；讀不出來的檔改名保留、不擲例外。
/// 這次載入沒讀到、也沒另存成功的檔，覆蓋前一定先另存一份；另存不了就不寫，下次存檔再試。
/// 資料檔放設定目錄：插件更新會換新的版本資料夾，放安裝資料夾＝每次更新都歸零。
/// </summary>
internal static class DataFiles
{
    private static readonly HashSet<string> UnreadFiles = new(StringComparer.OrdinalIgnoreCase);

    public static void WriteAllTextAtomic(string path, string content)
    {
        if (UnreadFiles.Contains(path) && !TryKeepUnread(path)) return;

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        FilesystemUtil.WriteAllTextSafe(path, content);
    }

    // 失敗原因在沒讀到的當下記過，這裡不再記，免得每次存檔都一行。
    private static bool TryKeepUnread(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var aside = AsidePath(path);
                File.Copy(path, aside, true);
                PluginLog.Information($"[資料檔] 先前沒讀到的 {Path.GetFileName(path)} 已另存為 {Path.GetFileName(aside)}，恢復正常存檔。");
            }

            UnreadFiles.Remove(path);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>檔案不存在或讀取失敗回 null（失敗記一行 Information）。</summary>
    public static string? TryReadAllText(string path, string what)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex)
        {
            UnreadFiles.Add(path);
            PluginLog.Information($"[資料檔] 讀不到{what}（{Path.GetFileName(path)}）：{ex.Message}。存檔前會先另存原檔，另存不了就不覆寫。");
            return null;
        }
    }

    /// <summary>把讀壞的檔另存一份 <c>.bad-時間</c>；<paramref name="keepOriginal"/> 為 false 時原檔改名移走。</summary>
    public static void SetAsideBadFile(string path, string what, Exception reason, bool keepOriginal = false)
    {
        var aside = AsidePath(path);
        try
        {
            if (keepOriginal) File.Copy(path, aside, true);
            else File.Move(path, aside, true);
            PluginLog.Information($"[資料檔] {what}有讀不出來的內容（{reason.Message}），已另存為 {Path.GetFileName(aside)}。");
        }
        catch (Exception ex)
        {
            UnreadFiles.Add(path);
            PluginLog.Information($"[資料檔] {what}有讀不出來的內容（{reason.Message}），另存也失敗：{ex.Message}。存檔前會再試一次，另存不了就不覆寫。");
        }
    }

    private static string AsidePath(string path) => $"{path}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";

    /// <summary>本版與同層其他版本資料夾裡的舊資料檔（相對路徑相同者），由新到舊。</summary>
    public static List<string> FindLegacyCopies(DirectoryInfo? assemblyDir, string relativePath)
    {
        var found = new List<FileInfo>();
        if (assemblyDir == null) return new List<string>();
        try
        {
            var dirs = new List<DirectoryInfo> { assemblyDir };
            var versionsRoot = assemblyDir.Parent;
            if (versionsRoot is { Exists: true })
            {
                dirs.AddRange(versionsRoot.EnumerateDirectories()
                    .Where(d => !string.Equals(d.FullName, assemblyDir.FullName, StringComparison.OrdinalIgnoreCase)));
            }

            foreach (var dir in dirs)
            {
                var file = new FileInfo(Path.Combine(dir.FullName, relativePath));
                if (file.Exists) found.Add(file);
            }
        }
        catch (Exception ex)
        {
            PluginLog.Information($"[資料檔] 找舊版資料夾的 {Path.GetFileName(relativePath)} 失敗：{ex.Message}");
        }

        return found.OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).ToList();
    }

    /// <summary>設定目錄還沒有這個檔時，從最新的舊版資料夾複製一份過來（只複製、不搬不刪）。</summary>
    public static void CopyNewestLegacyIfMissing(DirectoryInfo? assemblyDir, string relativePath, string destination, string what)
    {
        try
        {
            if (File.Exists(destination)) return;
            var source = FindLegacyCopies(assemblyDir, relativePath).FirstOrDefault();
            if (source == null) return;

            var dir = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(source, destination, false);
            PluginLog.Information($"[資料檔] 已從安裝資料夾 {Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(source)))} 複製{what}到設定目錄。");
        }
        catch (Exception ex)
        {
            PluginLog.Information($"[資料檔] 複製舊版{what}失敗：{ex.Message}");
        }
    }
}
