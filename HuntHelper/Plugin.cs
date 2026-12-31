using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using HuntHelper.Gui;
using HuntHelper.Gui.Resource;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.MapData;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.IO;

namespace HuntHelper
{
    public sealed class Plugin : IDalamudPlugin
    {
        public string Name => "Hunt Helper";

        private const string MapWindowCommand = "/hh";
        private const string MapWindowPresetOne = "/hh1";
        private const string MapWindowPresetTwo = "/hh2";
        private const string MapWindowPresetOneSave = "/hh1save";
        private const string MapWindowPresetTwoSave = "/hh2save";
        private const string HuntTrainWindowCommand = "/hht";
        private const string NextHuntInTrainCommand = "/hhn";
        private const string NextHuntInTrainAetheryteCommand = "/hhna";
        private const string CounterCommand = "/hhc";
        private const string SpawnPointCommand = "/hhr";
        private const string HistoryCommand = "/hhl";
        private const string DebugCommand = "/hhdebug";
        [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
        private ICommandManager CommandManager { get; init; }
        private Configuration Configuration { get; init; }
        private MapUI MapUi { get; init; }
        private HuntTrainUI HuntTrainUI { get; init; }
        private CounterUI CounterUI { get; init; }
        private PointerUI PointerUI { get; init; }
        private SpawnPointFinderUI SpawnPointFinderUI { get; init; }
        private HuntHistoryUI HuntHistoryUI { get; init; }

        private HuntManager HuntManager { get; init; }
        private TrainManager TrainManager { get; init; }
        private MapDataManager MapDataManager { get; init; }
        private IpcSystem IpcSystem { get; init; }

        public static ICallGateSubscriber<uint, byte, bool> TeleportIpc { get; private set; }
        // 型別須與 Lifestream 的 IPCProvider.Teleport(uint, byte) -> bool 逐字一致（同名改型別＝IpcTypeMismatchError）。
        public static ICallGateSubscriber<uint, byte, bool> LifestreamTeleportIpc { get; private set; }
        public static IChatGui ChatGui { get; private set; }
        public static string PluginDir { get; set; } = string.Empty;

        private DebugUI DebugUI { get; set; }


        public Plugin(
            IDalamudPluginInterface pluginInterface,
            IFramework framework,
            ICommandManager commandManager,
            IClientState clientState,
            IObjectTable objectTable,
            IPlayerState playerState,
            IDataManager dataManager,
            IChatGui chatGui,
            IFlyTextGui flyTextGui,
            IGameGui gameGui,
            IFateTable fateTable,
            IPluginLog pluginLog,
            IAetheryteList aeth)
        {
            this.CommandManager = commandManager;

            PluginLog.Logger = pluginLog;

            PluginDir = pluginInterface.AssemblyLocation.Directory?.FullName!;

            if (!GuiResources.LoadGuiText(clientState.ClientLanguage))
            {
                PluginLog.Error("Unable to find localisation file. What did you do?! gonna crash ok");
            }

            MapHelpers.SetUp(dataManager, clientState);

            Constants.SetCounterLanguage(clientState.ClientLanguage);

            Configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            Configuration.Initialize(pluginInterface);

            var assemblyDir = pluginInterface.AssemblyLocation.Directory;
            var configDir = pluginInterface.ConfigDirectory.FullName;
            var trainFilePath = Path.Combine(configDir, "HuntTrain.json");
            DataFiles.CopyNewestLegacyIfMissing(assemblyDir, @"Data\HuntTrain.json", trainFilePath, "列車清單");
            TrainManager = new TrainManager(chatGui, gameGui, trainFilePath);
            HuntManager = new HuntManager(pluginInterface, TrainManager, chatGui, flyTextGui, objectTable, Configuration.TTSVolume);
            MapDataManager = new MapDataManager(
                Path.Combine(assemblyDir?.FullName!, @"Data\SpawnPointData.json"),
                Path.Combine(configDir, "SpawnPointState.json"),
                DataFiles.FindLegacyCopies(assemblyDir, @"Data\SpawnPointData.json"));

            var huntHistory = new HuntHistory(HuntHistoryDecay.FromSeconds(
                Configuration.HuntHistoryAliveSeconds, Configuration.HuntHistoryAliveSecondsB, Configuration.HuntHistoryDeadSeconds));
            var teleportManager = new TeleportManager(aeth);
            MapUi = new MapUI(this.Configuration, clientState, objectTable, playerState, HuntManager, MapDataManager, gameGui, huntHistory);
            HuntTrainUI = new HuntTrainUI(TrainManager, Configuration, teleportManager);
            HuntHistoryUI = new HuntHistoryUI(huntHistory, TrainManager, teleportManager, Configuration, objectTable);
            MapUi.ToggleHistoryWindow = () => HuntHistoryUI.WindowVisible = !HuntHistoryUI.WindowVisible;
            CounterUI = new CounterUI(clientState, chatGui, gameGui, Configuration, objectTable, fateTable);
            SpawnPointFinderUI = new SpawnPointFinderUI(MapDataManager, Configuration);
            PointerUI = new PointerUI(HuntManager, Configuration, gameGui, () => MapUi.MapVisible || MapUi.BackgroundScanActive);
#if DEBUG
            DebugUI = new DebugUI(aeth, dataManager, clientState, HuntManager, objectTable);
#endif

            TeleportIpc = pluginInterface.GetIpcSubscriber<uint, byte, bool>("Teleport");
            LifestreamTeleportIpc = pluginInterface.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
            ChatGui = chatGui;

            CommandManager.AddHandler(MapWindowCommand, new CommandInfo(HuntMapCommand) { HelpMessage = GuiResources.PluginText["/hh helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetOne, new CommandInfo(ApplyPresetOneCommand) { HelpMessage = GuiResources.PluginText["/hh1 helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetTwo, new CommandInfo(ApplyPresetTwoCommand) { HelpMessage = GuiResources.PluginText["/hh2 helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetOneSave, new CommandInfo(SavePresetOneCommand) { HelpMessage = GuiResources.PluginText["/hh1save helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetTwoSave, new CommandInfo(SavePresetTwoCommand) { HelpMessage = GuiResources.PluginText["/hh2save helpmessage"] });
            CommandManager.AddHandler(HuntTrainWindowCommand, new CommandInfo(HuntTrainCommand) { HelpMessage = GuiResources.PluginText["/hht helpmessage"] });
            CommandManager.AddHandler(NextHuntInTrainCommand, new CommandInfo(GetNextMobCommand) { HelpMessage = GuiResources.PluginText["/hhn helpmessage"] });
            CommandManager.AddHandler(NextHuntInTrainAetheryteCommand, new CommandInfo(GetNextMobAetheryteCommand) { HelpMessage = GuiResources.PluginText["/hhna helpmessage"] }); //todo replace msg
#if DEBUG
            CommandManager.AddHandler(DebugCommand, new CommandInfo(DebugWindowCommand) { HelpMessage = "random data, debug info" });
#endif
            CommandManager.AddHandler(CounterCommand, new CommandInfo(CounterWindowCommand) { HelpMessage = GuiResources.PluginText["/hhc helpmessage"] });
            CommandManager.AddHandler(SpawnPointCommand, new CommandInfo(SpawnPointWindowCommand) { HelpMessage = GuiResources.PluginText["/hhr helpmessage"] });
            CommandManager.AddHandler(HistoryCommand, new CommandInfo(HistoryWindowCommand) { HelpMessage = GuiResources.PluginText["/hhl helpmessage"] });

            pluginInterface.UiBuilder.Draw += DrawUI;
            pluginInterface.UiBuilder.OpenConfigUi += DrawConfigUI;
            pluginInterface.UiBuilder.OpenMainUi += HuntMapCommandGetRidOfValidationMsg;

            // IPC 註冊放最後：之前任何一步擲例外都不會留下已對外公開的端點。
            IpcSystem = new IpcSystem(pluginInterface, framework, TrainManager, HuntManager);
        }

        public void Dispose()
        {
            //save hunttrainui config first
            HuntTrainUI.SaveSettings();
            CounterUI.SaveSettings();
            SpawnPointFinderUI.SaveSettings();

            IpcSystem.Dispose();
            HuntTrainUI.Dispose();
            SpawnPointFinderUI.Dispose();
            CounterUI.Dispose();
            MapUi.Dispose();
#if DEBUG
            CommandManager.RemoveHandler(DebugCommand);
#endif
            CommandManager.RemoveHandler(MapWindowCommand);
            CommandManager.RemoveHandler(MapWindowPresetOne);
            CommandManager.RemoveHandler(MapWindowPresetTwo);
            CommandManager.RemoveHandler(MapWindowPresetOneSave);
            CommandManager.RemoveHandler(MapWindowPresetTwoSave);
            CommandManager.RemoveHandler(HuntTrainWindowCommand);
            CommandManager.RemoveHandler(NextHuntInTrainCommand);
            CommandManager.RemoveHandler(CounterCommand);
            CommandManager.RemoveHandler(SpawnPointCommand);
            CommandManager.RemoveHandler(HistoryCommand);

            HuntManager.Dispose();
            TrainManager.Dispose();
        }

        private void DebugWindowCommand(string command, string args) => DebugUI.RandomDebugWindowVisisble = !DebugUI.RandomDebugWindowVisisble;
        private void HuntMapCommand(string command, string args)
        {
            MapUi.MapVisible = !MapUi.MapVisible;
            Configuration.MapWindowVisible = MapUi.MapVisible;

            //todo idk delete this or comment out after dawntrail maps done
            if (MapUi.MapVisible) _ = MapUi.CheckMapImageVer();
        }
        private void HuntMapCommandGetRidOfValidationMsg()
        {
            MapUi.MapVisible = !MapUi.MapVisible;
            Configuration.MapWindowVisible = MapUi.MapVisible;
        }

        private void ApplyPresetOneCommand(string _, string __) => MapUi.ApplyPreset(1);
        private void ApplyPresetTwoCommand(string _, string __) => MapUi.ApplyPreset(2);
        private void SavePresetOneCommand(string _, string __) => MapUi.SavePresetByCommand(1);
        private void SavePresetTwoCommand(string _, string __) => MapUi.SavePresetByCommand(2);
        private void HuntTrainCommand(string _, string __) => HuntTrainUI.HuntTrainWindowVisible = !HuntTrainUI.HuntTrainWindowVisible;
        //gets next available hunt in the recorded train
        private void GetNextMobCommand(string _, string __) => HuntTrainUI.GetNextMobCommand();
        private void GetNextMobAetheryteCommand(string _, string __) => HuntTrainUI.GetNextMobNearestAetheryte();
        private void CounterWindowCommand(string _, string __) => CounterUI.WindowVisible = !CounterUI.WindowVisible;
        private void SpawnPointWindowCommand(string _, string __) => SpawnPointFinderUI.WindowVisible = !SpawnPointFinderUI.WindowVisible;
        private void HistoryWindowCommand(string _, string __) => HuntHistoryUI.WindowVisible = !HuntHistoryUI.WindowVisible;

        private readonly HashSet<string> _loggedDrawErrors = new();

        // 例外在這裡吞掉＝從 Dalamud 看是正常返回，沒人回收已推的樣式與沒 End 的視窗 ⇒ 自己收回進入前的深度。
        private void DrawUI()
        {
            var depths = ImGuiRecovery.Capture();
            try
            {
                MapUi.Draw();
                HuntTrainUI.Draw();
                CounterUI.Draw();
                SpawnPointFinderUI.Draw();
                HuntHistoryUI.Draw();
                PointerUI.Draw();
#if DEBUG
                DebugUI.Draw();
#endif
            }
            catch (Exception e)
            {
                try
                {
                    ImGuiRecovery.Unwind(depths);
                }
                catch (Exception unwindEx)
                {
                    PluginLog.Information($"[繪製] 收回 ImGui 狀態時又出錯：{unwindEx.Message}");
                }

                if (_loggedDrawErrors.Add($"{e.GetType().FullName}: {e.Message}"))
                    PluginLog.Error(e, "Draw failed, all HuntHelper windows closed: {Message}", e.Message);
                else
                    PluginLog.Debug($"[繪製] 同一個例外再次發生（已記過）：{e.GetType().Name}: {e.Message}");

                if (MapUi.SuspendBackgroundScanForSession())
                    PluginLog.Information("[繪製] 繪製時發生例外，本場已暫停背景掃描；在地圖選項重新勾選背景掃描即可恢復。");

                MapUi.MapVisible = false;
                Configuration.MapWindowVisible = false;
                HuntTrainUI.HuntTrainWindowVisible = false;
                CounterUI.WindowVisible = false;
                SpawnPointFinderUI.WindowVisible = false;
                HuntHistoryUI.WindowVisible = false;
            }
        }

        private void DrawConfigUI()
        {
            MapUi.SettingsVisible = true;
        }
    }
}
