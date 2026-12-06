using HuntHelper.Managers.MapData.Models;
using HuntHelper.Utilities;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HuntHelper.Managers.MapData;

public class MapDataManager
{
    //dict storing map id and corresponding spawn points
    public List<MapSpawnPoints> SpawnPointsList { get; private set; }
    public List<MapSpawnPoints> ImportedList { get; private set; }

    public bool ErrorPopUpVisible = false;
    public string ErrorMessage = string.Empty;

    // 出貨的出現點資料（安裝資料夾）唯讀；「記錄中／已佔用」另存在設定目錄，以 MapID＋座標套回。
    private readonly string _filePath;
    private readonly string _stateFilePath;
    private const float SameSpawnPointTolerance = 0.01f;

    private sealed class MapSpawnState
    {
        public ushort MapID { get; set; }
        public bool Recording { get; set; }
        public List<float[]>? Taken { get; set; }
    }

    public MapDataManager(string shippedFilePath, string stateFilePath, IReadOnlyList<string> legacyFiles)
    {
        _filePath = shippedFilePath;
        _stateFilePath = stateFilePath;
        SpawnPointsList = new List<MapSpawnPoints>();
        ImportedList = new List<MapSpawnPoints>();
        LoadSpawnPointData();
        LoadSpawnPointState(legacyFiles);
    }

    public void LoadSpawnPointData()
    {
        ErrorMessage = string.Empty;

        if (!File.Exists(_filePath))
        {
            ErrorPopUpVisible = true;
            ErrorMessage = $"Can't find {_filePath}";
            return;
        }

        try
        {
            var data = JsonConvert.DeserializeObject<List<MapSpawnPoints>>(File.ReadAllText(_filePath));
            if (data != null) SpawnPointsList = data.Where(m => m?.Positions != null).ToList();
        }
        catch (Exception ex)
        {
            ErrorPopUpVisible = true;
            ErrorMessage = $"Can't read {Path.GetFileName(_filePath)}: {ex.Message}";
        }
    }

    private void LoadSpawnPointState(IReadOnlyList<string> legacyFiles)
    {
        var text = DataFiles.TryReadAllText(_stateFilePath, "出現點狀態");
        if (text != null)
        {
            try
            {
                ApplyState(JsonConvert.DeserializeObject<List<MapSpawnState>>(text));
            }
            catch (Exception ex)
            {
                DataFiles.SetAsideBadFile(_stateFilePath, "出現點狀態", ex);
            }
            return;
        }
        if (File.Exists(_stateFilePath)) return;

        // 第一次用設定目錄：從舊版安裝資料夾那份（舊版直接寫在出貨檔上）帶入狀態，之後只讀設定目錄。
        foreach (var legacy in legacyFiles)
        {
            try
            {
                var old = JsonConvert.DeserializeObject<List<MapSpawnPoints>>(File.ReadAllText(legacy));
                var state = old == null ? new List<MapSpawnState>() : BuildState(old);
                if (state.Count == 0) continue;

                var applied = ApplyState(state);
                PluginLog.Information($"[資料檔] 已從舊版資料夾帶入出現點狀態：{state.Count} 張地圖、{applied} 個已佔用點。");
                SaveSpawnPointData();
                return;
            }
            catch (Exception ex)
            {
                PluginLog.Information($"[資料檔] 舊版出現點資料讀不出來，略過：{ex.Message}");
            }
        }
    }

    private static List<MapSpawnState> BuildState(IEnumerable<MapSpawnPoints?> maps) =>
        maps.Where(m => m?.Positions != null && (m.Recording || m.Positions.Any(p => p is { Taken: true })))
            .Select(m => new MapSpawnState
            {
                MapID = m!.MapID,
                Recording = m.Recording,
                Taken = m.Positions.Where(p => p is { Taken: true }).Select(p => new[] { p.X, p.Y }).ToList(),
            })
            .ToList();

    private int ApplyState(List<MapSpawnState>? state)
    {
        if (state == null) return 0;
        var applied = 0;
        foreach (var s in state)
        {
            if (s == null) continue;
            var map = SpawnPointsList.FirstOrDefault(m => m.MapID == s.MapID);
            if (map == null) continue;

            map.Recording = s.Recording;
            foreach (var xy in s.Taken ?? new List<float[]>())
            {
                if (xy is not { Length: >= 2 }) continue;
                var sp = map.Positions.FirstOrDefault(p =>
                    MathF.Abs(p.X - xy[0]) < SameSpawnPointTolerance && MathF.Abs(p.Y - xy[1]) < SameSpawnPointTolerance);
                if (sp == null) continue;
                sp.Taken = true;
                applied++;
            }
        }
        return applied;
    }

    public void SaveSpawnPointData()
    {
        try
        {
            var data = JsonConvert.SerializeObject(BuildState(SpawnPointsList), Formatting.Indented);
            DataFiles.WriteAllTextAtomic(_stateFilePath, data);
        }
        catch (Exception ex)
        {
            PluginLog.Warning($"[資料檔] 出現點狀態存檔失敗：{ex.Message}");
        }
    }

    //search for relevant map, and return list of spawn points, or if null return blank
    public List<SpawnPointPosition> GetSpawnPoints(uint mapID)
    {
        return SpawnPointsList.FirstOrDefault(spawnPoints => spawnPoints.MapID == mapID)?.Positions ?? new List<SpawnPointPosition>();
    }

    public bool IsRecording(uint mapID)
    {
        var msp = SpawnPointsList.FirstOrDefault(msp => msp.MapID == mapID);
        if (msp == null) return false;
        return msp.Recording;
    }

    public void ClearTakenSpawnPoints(uint mapid)
    {
        var map = SpawnPointsList.FirstOrDefault(msp => msp.MapID == mapid);
        if (map == null) return;
        map.Positions.ForEach(sp => sp.Taken = false);
    }

    public void ClearAllTakenSpawnPoints()
    {
        SpawnPointsList.ForEach(msp =>
        {
            if (msp.Recording)
            {
                msp.Recording = false;
                msp.Positions.ForEach(sp => sp.Taken = false);
            }
        });
    }

    /// <summary>
    /// 解析匯入碼；整批先驗過（每張地圖本機都有、出現點數相同、沒有空資料）才放進 <see cref="ImportedList"/>，
    /// 有任何一筆不合＝整批不匯入（匯入視窗顯示「沒有可匯入的資料」），本機資料不動。
    /// </summary>
    public void Import(string importCode)
    {
        ImportedList.Clear();
        var tempList = ExportImport.Import(importCode, new List<MapSpawnPoints>());
        if (tempList.Count == 0) return;

        foreach (var msp in tempList)
        {
            var reason = ValidateImported(msp);
            if (reason == null) continue;
            PluginLog.Information($"[匯入] 出現點匯入碼不符合本機資料，整批不匯入：{reason}");
            return;
        }
        ImportedList.AddRange(tempList);
    }

    private string? ValidateImported(MapSpawnPoints? msp)
    {
        if (msp?.Positions == null) return "空資料";
        if (msp.Positions.Any(p => p == null)) return $"地圖 {msp.MapID} 有空的出現點";
        var local = SpawnPointsList.FirstOrDefault(m => m.MapID == msp.MapID);
        if (local == null) return $"本機沒有地圖 {msp.MapID}";
        if (local.Positions.Count != msp.Positions.Count)
            return $"地圖 {msp.MapID} 出現點數不同（本機 {local.Positions.Count}、匯入 {msp.Positions.Count}）";
        return null;
    }

    // 只取記錄狀態與已佔用旗標；地圖名稱與座標一律用本機出貨資料（名稱會用來組底圖下載網址與檔名）。
    public void ImportOverwrite()
    {
        foreach (var msp in ImportedList)
        {
            var local = SpawnPointsList.FirstOrDefault(item => item.MapID == msp.MapID);
            if (local == null) continue;
            local.Recording = msp.Recording;
            var count = Math.Min(local.Positions.Count, msp.Positions.Count);
            for (var i = 0; i < count; i++) local.Positions[i].Taken = msp.Positions[i].Taken;
        }
        ImportedList.Clear();
    }

    public void ImportOnlyNew()
    {
        foreach (var msp in ImportedList)
        {
            var local = SpawnPointsList.FirstOrDefault(item => item.MapID == msp.MapID);
            if (local == null) continue;
            var toUpdate = local.Positions;
            var count = Math.Min(toUpdate.Count, msp.Positions.Count);
            for (int i = 0; i < count; i++)
            {   //update new taken positions
                if (msp.Positions[i].Taken) toUpdate[i].Taken = true;
            }
        }
        ImportedList.Clear();
    }

    public void SortSpawnlistByRecordingStatus()
    {
        Sort(0, 1);
    }

    private void Sort(int previous, int current)
    {
        if (previous < 0) return;
        if (current >= SpawnPointsList.Count) return;
        //if prev false, curr true, swap
        if (!SpawnPointsList[previous].Recording && SpawnPointsList[current].Recording)
        {
            (SpawnPointsList[previous], SpawnPointsList[current]) =
                (SpawnPointsList[current], SpawnPointsList[previous]);
        }
        Sort(previous + 1, current + 1);
    }

    public override string ToString()
    {
        var text = string.Empty;

        foreach (var map in SpawnPointsList)
        {
            text += $"{map.MapName} - {map.MapID}\n" +
                    $"-------------------\n";
            foreach (var sp in map.Positions)
            {
                text += $"({sp.Position.X:00.00}), ({sp.Position.Y:00.00}) \t {sp.A} {sp.B} {sp.S}\n";
            }
            text += $"-----------------------------------------\n";
        }
        return text;
    }
}