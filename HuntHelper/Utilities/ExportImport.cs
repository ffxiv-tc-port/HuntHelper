using Newtonsoft.Json;
using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace HuntHelper.Utilities;

public static class ExportImport
{
    public static string Export<T>(T objectToSerialise)
    {
        var byteArr = Compress(JsonConvert.SerializeObject(objectToSerialise));
        return Convert.ToBase64String(byteArr);
    }


    // 匯入碼解壓後的上限；正常的列車／出現點碼遠小於此。
    private const int MaxDecompressedBytes = 4 * 1024 * 1024;

    //if failed, returns original object. 
    public static T Import<T>(string importCode, T objectToDeserialiseTo)
    {
        try
        {
            var decompressed = Decompress(importCode);
            var result = JsonConvert.DeserializeObject<T>(decompressed);
            return result ?? objectToDeserialiseTo;
        }
        catch (Exception e)
        {
            PluginLog.Information($"[匯入] 匯入碼讀不出來：{e.GetType().Name}: {e.Message}");
            return objectToDeserialiseTo;
        }
    }

    //copied from https://github.com/goatcorp/Dalamud/blob/2085cb03cad9554f82cb520d6216ba09fc550266/Dalamud/Utility/Util.cs#L442
    private static byte[] Compress(string toCompress)
    {
        var byteArr = Encoding.UTF8.GetBytes(toCompress);
        using var input = new MemoryStream(byteArr);
        using var output = new MemoryStream();
        using (var compressor = new GZipStream(output, CompressionMode.Compress))
        {
            input.CopyTo(compressor);
        }
        return output.ToArray();
    }

    private static string Decompress(string toDecompress)
    {
        var byteArr = Convert.FromBase64String(toDecompress);
        using var input = new MemoryStream(byteArr);
        using var output = new MemoryStream();
        using (var decompresser = new GZipStream(input, CompressionMode.Decompress))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = decompresser.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > MaxDecompressedBytes)
                    throw new InvalidDataException($"decompressed size exceeds {MaxDecompressedBytes} bytes");
                output.Write(buffer, 0, read);
            }
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }
}