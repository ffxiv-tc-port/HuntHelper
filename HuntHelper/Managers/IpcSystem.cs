using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace HuntHelper.Managers;

public class IpcSystem : IDisposable
{
    private const uint HuntHelperApiVersion = 1;
    private const string IpiFuncNameEnable = "HH.Enable";
    private const string IpcFuncNameDisable = "HH.Disable";
    private const string IpcFuncNameGetVersion = "HH.GetVersion";
    private const string IpcFuncNameGetTrainList = "HH.GetTrainList";
    private const string IpcFuncNameImportTrainList = "HH.ImportTrainList";
    private const string IpcChannelNameMarkSeen = "HH.channel.MarkSeen";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IFramework _framework;
    private readonly TrainManager _trainManager;
    private readonly HuntManager _huntManager;

    private readonly ICallGateProvider<uint> _cgGetVersion;
    private readonly ICallGateProvider<List<MobRecord>> _cgGetTrainList;
    private readonly ICallGateProvider<List<MobRecord>, bool> _cgImportTrainList;
    private readonly CancellationTokenSource _disposeCts = new();

    public IpcSystem(IDalamudPluginInterface pluginInterface, IFramework framework, TrainManager trainManager, HuntManager huntManager)
    {
        _pluginInterface = pluginInterface;
        _framework = framework;
        _trainManager = trainManager;
        _huntManager = huntManager;

        _cgGetVersion = pluginInterface.GetIpcProvider<uint>(IpcFuncNameGetVersion);
        _cgGetTrainList = pluginInterface.GetIpcProvider<List<MobRecord>>(IpcFuncNameGetTrainList);
        _cgImportTrainList = pluginInterface.GetIpcProvider<List<MobRecord>, bool>(IpcFuncNameImportTrainList);

        _cgGetVersion.RegisterFunc(GetVersion);
        _cgGetTrainList.RegisterFunc(GetTrainList);
        _cgImportTrainList.RegisterAction(ImportTrainList);

        _huntManager.MarkSeen += MarkSeen;

        TrySend(IpiFuncNameEnable, () => pluginInterface.GetIpcProvider<uint, bool>(IpiFuncNameEnable).SendMessage(HuntHelperApiVersion));
    }

    public void Dispose()
    {
        _disposeCts.Cancel();
        _huntManager.MarkSeen -= MarkSeen;

        _cgGetVersion.UnregisterFunc();
        _cgGetTrainList.UnregisterFunc();
        _cgImportTrainList.UnregisterAction();

        TrySend(IpcFuncNameDisable, () => _pluginInterface.GetIpcProvider<bool>(IpcFuncNameDisable).SendMessage());
    }

    // SendMessage 逐一呼叫訂閱端、不接例外：訂閱端擲例外不可打斷建構、卸載或繪製路徑。
    private static void TrySend(string channel, Action send)
    {
        try
        {
            send();
        }
        catch (Exception ex)
        {
            var inner = ex.InnerException ?? ex;
            PluginLog.Information($"[IPC] {channel} 的訂閱端擲例外，已略過：{inner.GetType().Name}: {inner.Message}");
        }
    }

    private static uint GetVersion() => HuntHelperApiVersion;

    private void MarkSeen(HuntTrainMob mob) =>
        TrySend(IpcChannelNameMarkSeen, () =>
            _pluginInterface.GetIpcProvider<MobRecord, bool>(IpcChannelNameMarkSeen).SendMessage(AsMobRecord(mob)));

    private List<MobRecord> GetTrainList() =>
        _framework.RunOnFrameworkThread(() =>
            _trainManager.HuntTrain.Select(AsMobRecord).ToList()
        ).Result;

    // 呼叫端可能在任何執行緒；ImportedTrain 是繪製路徑在列舉的裸 List ⇒ 排回框架執行緒再改。
    private void ImportTrainList(List<MobRecord> trainList)
    {
        var records = trainList?.ToArray() ?? Array.Empty<MobRecord>();
        _ = _framework.Run(() =>
        {
            if (_disposeCts.IsCancellationRequested) return;
            try
            {
                _trainManager.Import(records.Select(FromMobRecord).ToList());
                _trainManager.ImportFromIPC = true;
            }
            catch (Exception ex)
            {
                PluginLog.Information($"[IPC] {IpcFuncNameImportTrainList} 匯入失敗：{ex.GetType().Name}: {ex.Message}");
            }
        }, _disposeCts.Token);
    }

    private static MobRecord AsMobRecord(HuntTrainMob mob) =>
        new MobRecord(mob.Name, mob.MobID, mob.TerritoryID, mob.MapID, mob.Instance, mob.Position, mob.Dead, mob.LastSeenUTC);

    private static HuntTrainMob FromMobRecord(MobRecord mob) =>
        new HuntTrainMob(mob.Name, mob.MobID, mob.TerritoryID, mob.MapID, mob.Instance, string.Empty, mob.Position, mob.LastSeenUTC, mob.Dead);

    private record struct MobRecord(
        string Name,
        uint MobID,
        uint TerritoryID,
        uint MapID,
        uint Instance,
        Vector2 Position,
        bool Dead,
        DateTime LastSeenUTC
    );
}
