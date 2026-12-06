using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public class ImageDownloader
{
    private readonly List<string> _urls;
    private readonly string _savePath;



    public ImageDownloader(List<string> urls, string savePath)
    {
        _urls = urls;
        _savePath = savePath;
    }


    public async Task<List<string>> BeginDownloadAsync()
    {
        var BATCH_SIZE = 4;
        List<string> results = new List<string>();
        foreach (var batch in _urls.Chunk(BATCH_SIZE))
        {
            var tasks = batch.Select(url => DownloadAsync(url));
            var batch_results = await Task.WhenAll(tasks);
            results.AddRange(batch_results.Where(s => s != string.Empty));            
        }

        return results; //return list of strings where failed
    }

    private async Task<string> DownloadAsync(string url)
    {
        var filename = url.Replace(Constants.BaseImageUrl, "");

        try
        {
            // 只寫進底圖資料夾本身：檔名不可帶目錄、正規化後也不可跳出資料夾。
            var folder = Path.GetFullPath(_savePath);
            var target = Path.GetFullPath(Path.Combine(folder, filename));
            if (Path.GetFileName(filename) != filename ||
                !string.Equals(Path.GetDirectoryName(target)?.TrimEnd(Path.DirectorySeparatorChar), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return $"Skipped invalid file name: {filename}";

            using var httpc = new HttpClient();
            var res = await httpc.GetAsync(url);
            //res.EnsureSuccessStatusCode(); //throws if fail
            if (!res.IsSuccessStatusCode) return $"Failed to download: {filename}";

            var content = await res.Content.ReadAsByteArrayAsync();
            await File.WriteAllBytesAsync(target, content);
            return string.Empty;
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }
}
