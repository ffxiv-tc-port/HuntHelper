using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Plugin.Services;
using HuntHelper.Gui.Resource;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Numerics;
using TcUiKit;

namespace HuntHelper.Gui;

/// <summary>
/// 狩獵紀錄視窗：列出 <see cref="HuntHistory"/> 裡還沒衰退的魔物。只讀紀錄、不碰遊戲物件；
/// 動作（標記、傳送、印到聊天欄）都要使用者點擊。
/// </summary>
internal sealed class HuntHistoryUI
{
    // 超過這麼久沒掃描＝目前沒有在記錄（掃描每幀跑，留一點餘裕給掉幀與讀取畫面）。
    private static readonly TimeSpan RecordingWindow = TimeSpan.FromSeconds(2);
    // 這麼久內看過＝現在還在範圍內。
    private static readonly TimeSpan InRangeWindow = TimeSpan.FromSeconds(3);
    private const int MaxMinutes = 7 * 24 * 60;

    private static readonly Comparison<HuntHistoryEntry> ByFirstSeenDesc = (a, b) => b.FirstSeenUtc.CompareTo(a.FirstSeenUtc);

    private readonly HuntHistory _history;
    private readonly TrainManager _trainManager;
    private readonly TeleportManager _teleportManager;
    private readonly Configuration _config;
    private readonly IObjectTable _objectTable;
    private readonly List<HuntHistoryEntry> _rows = new();

    private bool _windowVisible;

    public bool WindowVisible
    {
        get => _windowVisible;
        set => _windowVisible = value;
    }

    public HuntHistoryUI(HuntHistory history, TrainManager trainManager, TeleportManager teleportManager, Configuration config, IObjectTable objectTable)
    {
        _history = history;
        _trainManager = trainManager;
        _teleportManager = teleportManager;
        _config = config;
        _objectTable = objectTable;
    }

    private static string T(string key) => GuiResources.HistoryGuiText[key];

    public void Draw()
    {
        if (!_windowVisible) return;

        ImGui.SetNextWindowSize(UiScale.Px(640, 320), ImGuiCond.FirstUseEver);
        if (ImGui.Begin($"{T("WindowTitle")}##HuntHistoryWindow", ref _windowVisible))
            DrawBody(DateTime.UtcNow);
        ImGui.End();
    }

    private void DrawBody(DateTime nowUtc)
    {
        if (_history.IsRecording(nowUtc, RecordingWindow))
        {
            TcUi.Status(TcTone.Ok, T("Recording"));
            TcUi.InfoMarker(T("RecordingToolTip"));
        }
        else
        {
            TcUi.Status(TcTone.Warning, T("NotRecording"));
            TcUi.InfoMarker(T("NotRecordingToolTip"));
        }

        ImGui.SameLine();
        if (ImGui.Button(T("ClearButton"))) _history.Clear();
        ImGui.SameLine();
        if (ImGuiComponents.IconButton("##HuntHistorySettings", FontAwesomeIcon.Cog)) ImGui.OpenPopup("##HuntHistorySettingsPopup");
        TcUi.HoverTip(T("SettingsHeader"));
        DrawSettingsPopup();
        TcUi.InfoMarker(T("UsageToolTip"));

        if (!ImGui.BeginTabBar("##HuntHistoryTabs")) return;
        DrawTab(T("TabAll"), null, nowUtc);
        DrawTab("S", HuntRank.S, nowUtc);
        DrawTab("A", HuntRank.A, nowUtc);
        DrawTab("B", HuntRank.B, nowUtc);
        ImGui.EndTabBar();
    }

    private void DrawTab(string label, HuntRank? rank, DateTime nowUtc)
    {
        if (!ImGui.BeginTabItem(label)) return;
        CollectRows(rank, nowUtc);
        if (_rows.Count == 0) ImGui.TextDisabled(T("Empty"));
        else DrawTable(nowUtc);
        ImGui.EndTabItem();
    }

    private void CollectRows(HuntRank? rank, DateTime nowUtc)
    {
        _rows.Clear();
        foreach (var e in _history.Entries)
        {
            if (!_history.IsVisible(e, nowUtc)) continue;
            if (rank is { } r && (r == HuntRank.S ? e.Rank < HuntRank.S : e.Rank != r)) continue;
            _rows.Add(e);
        }
        _rows.Sort(ByFirstSeenDesc);
    }

    private void DrawTable(DateTime nowUtc)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable
                                      | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit;
        if (!ImGui.BeginTable("##HuntHistoryTable", 7, flags)) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(T("ColName"), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(T("ColLocation"), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(T("ColWorld"));
        ImGui.TableSetupColumn(T("ColHp"));
        ImGui.TableSetupColumn(T("ColStatus"));
        ImGui.TableSetupColumn(T("ColLastSeen"));
        ImGui.TableSetupColumn(T("ColKilled"));
        ImGui.TableHeadersRow();

        var currentWorld = _objectTable.LocalPlayer?.CurrentWorld.RowId ?? 0;
        foreach (var e in _rows) DrawRow(e, nowUtc, currentWorld);

        ImGui.EndTable();
    }

    private void DrawRow(HuntHistoryEntry e, DateTime nowUtc, uint currentWorld)
    {
        var killed = e.LastKilledUtc is not null;
        var inRange = nowUtc - e.LastSeenUtc <= InRangeWindow;
        var k = e.Key;

        ImGui.TableNextRow();
        ImGui.PushID($"{k.WorldId}_{k.TerritoryId}_{k.Instance}_{k.NameId}_{k.MinionObjectId}");
        var dimmed = killed;
        if (dimmed) ImGui.PushStyleColor(ImGuiCol.Text, ImGuiColors.DalamudGrey3);

        ImGui.TableNextColumn();
        if (ImGui.Selectable($"{RankLabel(e.Rank)}  {e.Name}", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap))
            _trainManager.OpenMap(ToTrainMob(e), true);
        DrawContextMenu(e, currentWorld);

        ImGui.TableNextColumn();
        ImGui.TextUnformatted($"{e.MapName}{k.Instance.GetInstanceGlyph()} ({e.MapCoord.X:0.0}, {e.MapCoord.Y:0.0})");

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(e.WorldName);

        ImGui.TableNextColumn();
        if (float.IsNaN(e.HpPercent)) ImGui.TextDisabled("?");
        else if (inRange || killed) ImGui.TextUnformatted($"{e.HpPercent:0}%");
        else
        {
            ImGui.TextDisabled($"{e.HpPercent:0}%");
            TcUi.HoverTip(T("HpLastKnownToolTip"));
        }

        ImGui.TableNextColumn();
        if (killed) ImGui.TextUnformatted(T("StatusKilled"));
        else if (inRange) TcUi.Status(TcTone.Ok, T("StatusAlive"));
        else if (TcUi.Status(TcTone.Unknown, T("StatusOutOfRange"))) TcUi.Tooltip(T("StatusOutOfRangeToolTip"));

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(Ago(nowUtc - e.LastSeenUtc));
        if (TcUi.Hovered()) TcUi.Tooltip(SeenDetails(e));

        ImGui.TableNextColumn();
        if (e.LastKilledUtc is { } killedAt)
        {
            ImGui.TextUnformatted(Ago(nowUtc - killedAt));
            if (TcUi.Hovered()) TcUi.Tooltip(killedAt.ToLocalTime().ToString("HH:mm:ss"));
        }
        else if (inRange) ImGui.TextDisabled("-");
        else
        {
            ImGui.TextDisabled("?");
            TcUi.HoverTip(T("KilledUnknownToolTip"));
        }

        if (dimmed) ImGui.PopStyleColor();
        ImGui.PopID();
    }

    private void DrawContextMenu(HuntHistoryEntry e, uint currentWorld)
    {
        if (!ImGui.BeginPopupContextItem("##HuntHistoryRowMenu")) return;
        // 已擊殺的列推了灰字，選單要恢復正常字色。
        ImGui.PushStyleColor(ImGuiCol.Text, ImGuiColors.DalamudWhite);

        if (ImGui.MenuItem(T("MenuPrintToChat"))) PrintToChat(e);
        // 傳送用的是目前所在世界的乙太之光，別的世界的紀錄傳過去也不是那隻。
        var sameWorld = currentWorld != 0 && currentWorld == e.Key.WorldId;
        if (ImGui.MenuItem(T("MenuTeleport"), string.Empty, false, sameWorld)) _teleportManager.TeleportToHunt(ToTrainMob(e));
        if (!sameWorld && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) TcUi.Tooltip(T("MenuTeleportOtherWorldToolTip"));
        if (ImGui.MenuItem(T("MenuRemove"))) _history.Remove(e.Key);

        ImGui.PopStyleColor();
        ImGui.EndPopup();
    }

    private void DrawSettingsPopup()
    {
        if (!ImGui.BeginPopup("##HuntHistorySettingsPopup")) return;

        ImGui.TextUnformatted(T("SettingsHeader"));
        ImGui.Separator();
        var changed = false;
        changed |= MinutesInput(T("AliveMinutes"), T("AliveMinutesToolTip"), _config.HuntHistoryAliveSeconds, 1, v => _config.HuntHistoryAliveSeconds = v);
        changed |= MinutesInput(T("AliveMinutesB"), T("AliveMinutesBToolTip"), _config.HuntHistoryAliveSecondsB, 1, v => _config.HuntHistoryAliveSecondsB = v);
        changed |= MinutesInput(T("DeadMinutes"), T("DeadMinutesToolTip"), _config.HuntHistoryDeadSeconds, 0, v => _config.HuntHistoryDeadSeconds = v);
        if (changed)
        {
            _history.Decay = HuntHistoryDecay.FromSeconds(_config.HuntHistoryAliveSeconds, _config.HuntHistoryAliveSecondsB, _config.HuntHistoryDeadSeconds);
            _config.Save();
        }

        ImGui.EndPopup();
    }

    private static bool MinutesInput(string label, string tooltip, int seconds, int minMinutes, Action<int> store)
    {
        var minutes = seconds / 60;
        ImGui.SetNextItemWidth(UiScale.Px(110));
        var edited = ImGui.InputInt(label, ref minutes);
        TcUi.HoverTip(tooltip);
        if (!edited) return false;
        minutes = Math.Clamp(minutes, minMinutes, MaxMinutes);
        if (minutes * 60 == seconds) return false;
        store(minutes * 60);
        return true;
    }

    private void PrintToChat(HuntHistoryEntry e)
    {
        var mob = ToTrainMob(e);
        var sb = new SeStringBuilder();
        sb.AddText($"{RankLabel(e.Rank)} {e.Name}{e.Key.Instance.GetInstanceGlyph()} ");
        sb.Append(mob.MapLink);
        Plugin.ChatGui.Print(sb.BuiltString);
    }

    private static HuntTrainMob ToTrainMob(HuntHistoryEntry e) =>
        new(e.Name, e.Key.NameId, e.Key.TerritoryId, e.MapId, e.Key.Instance, e.MapName, e.MapCoord, e.LastSeenUtc, e.LastKilledUtc is not null);

    private static string RankLabel(HuntRank rank) => rank switch
    {
        HuntRank.SS => "SS",
        HuntRank.S => "S",
        HuntRank.A => "A",
        _ => "B",
    };

    private static string Ago(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalSeconds < 60) return string.Format(T("SecondsAgo"), (int)span.TotalSeconds);
        if (span.TotalMinutes < 60) return string.Format(T("MinutesAgo"), (int)span.TotalMinutes);
        return string.Format(T("HoursAgo"), (int)span.TotalHours, span.Minutes);
    }

    private static string SeenDetails(HuntHistoryEntry e)
    {
        var untouched = e.LastUntouchedUtc is { } u ? u.ToLocalTime().ToString("HH:mm:ss") : T("Unknown");
        return string.Format(T("SeenDetailsToolTip"),
            e.FirstSeenUtc.ToLocalTime().ToString("HH:mm:ss"),
            e.LastSeenUtc.ToLocalTime().ToString("HH:mm:ss"),
            untouched);
    }
}
