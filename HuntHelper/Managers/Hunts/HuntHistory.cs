using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.Managers.Hunts;

/// <summary>
/// 狩獵紀錄的鍵：世界＋區域＋副本號＋魔物。SS 的手下會同時有好幾隻，另帶 <c>GameObjectId</c>；
/// 其餘一格一筆，同一格換了另一隻（重新湧現）就把那筆重設成新的。
/// </summary>
internal readonly record struct HuntHistoryKey(uint WorldId, uint TerritoryId, uint Instance, uint NameId, ulong MinionObjectId);

/// <summary>掃描當幀從魔物抄下的純值；不含任何遊戲物件包裝。</summary>
internal readonly record struct HuntSighting(
    uint WorldId, uint TerritoryId, uint MapId, uint Instance, uint NameId, ulong GameObjectId,
    HuntRank Rank, Vector2 MapCoord, uint CurrentHp, uint MaxHp);

/// <summary>衰退時間：存活中（S／A 與 B 分開）以上次看到起算，已擊殺以擊殺時間起算。</summary>
internal readonly record struct HuntHistoryDecay(TimeSpan Alive, TimeSpan AliveB, TimeSpan Dead)
{
    public static HuntHistoryDecay FromSeconds(int alive, int aliveB, int dead) =>
        new(TimeSpan.FromSeconds(alive), TimeSpan.FromSeconds(aliveB), TimeSpan.FromSeconds(dead));
}

internal sealed class HuntHistoryEntry
{
    public HuntHistoryKey Key { get; init; }
    public ulong GameObjectId;
    public HuntRank Rank;
    public uint MapId;
    public Vector2 MapCoord;
    /// <summary>NaN＝不知道（最大 HP 讀到 0）。</summary>
    public float HpPercent = float.NaN;
    public DateTime FirstSeenUtc;
    public DateTime LastSeenUtc;
    /// <summary>null＝沒看到牠死；離開掃描範圍後被打倒的也是 null（分不出來）。</summary>
    public DateTime? LastKilledUtc;
    public DateTime? LastUntouchedUtc;
    public string Name = string.Empty;
    public string MapName = string.Empty;
    public string WorldName = string.Empty;
}

/// <summary>
/// 本機看過的狩獵魔物紀錄。只存記憶體、重載即清空；純資料、不碰任何遊戲物件。
/// 契約：只在單一執行緒（UI 執行緒）使用，不加鎖。
/// </summary>
internal sealed class HuntHistory
{
    public const int MaxEntries = 512;

    /// <summary>已過衰退但這段時間內還被看到的不刪：屍體留在物件表時，不會被當成新的一筆重新出現。</summary>
    public static readonly TimeSpan PruneGrace = TimeSpan.FromSeconds(60);

    /// <summary>B 級打倒後幾秒就重新湧現，擊殺後最多只留這麼久（與擊殺後顯示時間取小）。</summary>
    public static readonly TimeSpan DeadBCap = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(10);

    // SS 的手下（遊戲表列為 B，HuntRankOverrides.json 覆寫成 S），一次湧現多隻。
    private static readonly HashSet<uint> SsMinionNameIds = new() { 8916, 10616, 13407 };

    private readonly Dictionary<HuntHistoryKey, HuntHistoryEntry> _entries = new();
    private DateTime _lastPruneUtc = DateTime.MinValue;

    public HuntHistoryDecay Decay { get; set; }

    public DateTime LastScanUtc { get; private set; } = DateTime.MinValue;

    public int Count => _entries.Count;

    public IEnumerable<HuntHistoryEntry> Entries => _entries.Values;

    public HuntHistory(HuntHistoryDecay decay)
    {
        Decay = decay;
    }

    /// <summary>每次掃描開頭呼叫一次（附近沒有魔物也要叫）：「目前有沒有在記錄」只看這個時間。</summary>
    public void MarkScanned(DateTime nowUtc)
    {
        LastScanUtc = nowUtc;
        if (nowUtc - _lastPruneUtc < PruneInterval) return;
        _lastPruneUtc = nowUtc;
        Prune(nowUtc);
    }

    public bool IsRecording(DateTime nowUtc, TimeSpan window) => nowUtc - LastScanUtc <= window;

    /// <summary>
    /// 記一次看見。<paramref name="isNew"/>＝這一筆剛建立或因換了另一隻而重設，呼叫端只在這時補名稱等字串。
    /// 擊殺＝看見 HP 為 0 的那一刻（最大 HP 為 0 時不判）；消失不算擊殺。
    /// </summary>
    public HuntHistoryEntry Observe(in HuntSighting s, DateTime nowUtc, out bool isNew)
    {
        var key = new HuntHistoryKey(s.WorldId, s.TerritoryId, s.Instance, s.NameId,
            SsMinionNameIds.Contains(s.NameId) ? s.GameObjectId : 0);

        isNew = false;
        if (!_entries.TryGetValue(key, out var e))
        {
            if (_entries.Count >= MaxEntries) RemoveOldest();
            e = new HuntHistoryEntry { Key = key };
            _entries[key] = e;
            ResetAsNew(e, s, nowUtc);
            isNew = true;
        }
        else if (e.GameObjectId != s.GameObjectId)
        {
            ResetAsNew(e, s, nowUtc);
            isNew = true;
        }

        e.LastSeenUtc = nowUtc;
        e.MapCoord = s.MapCoord;
        e.MapId = s.MapId;
        e.Rank = s.Rank;
        if (s.MaxHp > 0)
        {
            e.HpPercent = 100f * s.CurrentHp / s.MaxHp;
            if (s.CurrentHp == 0) e.LastKilledUtc ??= nowUtc;
            else if (s.CurrentHp >= s.MaxHp) e.LastUntouchedUtc = nowUtc;
        }
        return e;
    }

    public bool IsVisible(HuntHistoryEntry e, DateTime nowUtc)
    {
        if (e.LastKilledUtc is { } killed)
        {
            var limit = e.Rank == HuntRank.B && DeadBCap < Decay.Dead ? DeadBCap : Decay.Dead;
            return nowUtc - killed <= limit;
        }
        return nowUtc - e.LastSeenUtc <= (e.Rank == HuntRank.B ? Decay.AliveB : Decay.Alive);
    }

    public bool Remove(HuntHistoryKey key) => _entries.Remove(key);

    public void Clear() => _entries.Clear();

    public void Prune(DateTime nowUtc)
    {
        List<HuntHistoryKey>? expired = null;
        foreach (var (key, e) in _entries)
        {
            if (!IsVisible(e, nowUtc) && nowUtc - e.LastSeenUtc > PruneGrace) (expired ??= new()).Add(key);
        }
        if (expired == null) return;
        foreach (var k in expired) _entries.Remove(k);
    }

    private static void ResetAsNew(HuntHistoryEntry e, in HuntSighting s, DateTime nowUtc)
    {
        e.GameObjectId = s.GameObjectId;
        e.FirstSeenUtc = nowUtc;
        e.LastKilledUtc = null;
        e.LastUntouchedUtc = null;
        e.HpPercent = float.NaN;
    }

    private void RemoveOldest()
    {
        HuntHistoryKey? oldest = null;
        var oldestSeen = DateTime.MaxValue;
        foreach (var (key, e) in _entries)
        {
            if (e.LastSeenUtc >= oldestSeen) continue;
            oldestSeen = e.LastSeenUtc;
            oldest = key;
        }
        if (oldest is { } k) _entries.Remove(k);
    }
}
