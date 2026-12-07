using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace KSPDashboard
{
    using Obj = Dictionary<string, object>;

    /// <summary>The save files of the game being played, newest first.</summary>
    public static class Saves
    {
        const int MaxSaves = 10;
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static object List()
        {
            if (HighLogic.CurrentGame == null || string.IsNullOrEmpty(HighLogic.SaveFolder))
                throw new CommandException("No game is loaded");
            string dir = Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "saves"),
                HighLogic.SaveFolder);
            var files = new List<FileInfo>();
            if (Directory.Exists(dir))
                files.AddRange(new DirectoryInfo(dir).GetFiles("*.sfs"));
            files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));

            var list = new List<object>();
            foreach (FileInfo file in files)
            {
                if (list.Count >= MaxSaves) break;
                var item = new Obj
                {
                    { "name", Path.GetFileNameWithoutExtension(file.Name) },
                    // Milliseconds since 1970, as the browser counts time.
                    { "saved", (file.LastWriteTimeUtc - Epoch).TotalMilliseconds },
                };
                ReadMeta(Path.ChangeExtension(file.FullName, ".loadmeta"), item);
                list.Add(item);
            }
            return new Obj { { "game", HighLogic.SaveFolder }, { "saves", list } };
        }

        /// <summary>
        /// saves.load {name, backup}: loads a save the way the game's own quickload
        /// does, optionally after saving the current state under a new name.
        /// Returns the name of that backup, or null.
        /// </summary>
        public static object Load(Args a)
        {
            GameScenes scene = HighLogic.LoadedScene;
            if (HighLogic.CurrentGame == null || string.IsNullOrEmpty(HighLogic.SaveFolder) ||
                (scene != GameScenes.FLIGHT && scene != GameScenes.SPACECENTER &&
                 scene != GameScenes.TRACKSTATION && scene != GameScenes.EDITOR))
                throw new CommandException("A save cannot be loaded from here");

            string name = a.String("name");
            string folder = HighLogic.SaveFolder;
            string dir = Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "saves"), folder);
            if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) ||
                !File.Exists(Path.Combine(dir, name + ".sfs")))
                throw new CommandException("That save no longer exists");

            string backup = null;
            if (a.Has("backup") && a.Bool("backup"))
            {
                if (scene == GameScenes.FLIGHT)
                {
                    ClearToSaveStatus status = FlightGlobals.ClearToSave();
                    if (status != ClearToSaveStatus.CLEAR)
                        throw new CommandException("The game cannot be saved right now (" +
                            status.ToString().Replace('_', ' ').ToLower() +
                            "), so nothing was loaded");
                }
                backup = "backup " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
                string written = GamePersistence.SaveGame(backup, folder, SaveMode.OVERWRITE);
                if (string.IsNullOrEmpty(written))
                    throw new CommandException("The backup could not be saved, so nothing was loaded");
            }

            ConfigNode node = GamePersistence.LoadSFSFile(name, folder);
            if (node == null) throw new CommandException("That save could not be read");
            Version original = SaveUpgradePipeline.NodeUtil.GetCfgVersion(node,
                SaveUpgradePipeline.LoadContext.SFS);
            KSPUpgradePipeline.Process(node, name, SaveUpgradePipeline.LoadContext.SFS,
                upgraded => Start(upgraded, name, original),
                (option, failed) => Core.Log("Save '" + name + "' could not be upgraded, not loaded"));
            return backup;
        }

        // The same steps as the game's quickload, once the save is in today's format.
        static void Start(ConfigNode node, string name, Version original)
        {
            Game game = GamePersistence.LoadGameCfg(node, name, true, false);
            if (game == null || game.flightState == null || !game.compatible)
            {
                Core.Log("Save '" + name + "' is not compatible, not loaded");
                return;
            }
            FlightDriver.SetPause(false, false);
            if (GamePersistence.UpdateScenarioModules(game))
                GameEvents.onGameStatePostLoad.Fire(node);
            if (game.startScene == GameScenes.FLIGHT || original < new Version(0, 24, 0))
            {
                FlightDriver.StartAndFocusVessel(game, game.flightState.activeVesselIdx);
            }
            else
            {
                GamePersistence.SaveGame(game, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                HighLogic.LoadScene(GameScenes.SPACECENTER);
            }
        }

        // The game writes a few facts about each save next to it, so that its load
        // dialog need not open the save itself. The same file serves here.
        static void ReadMeta(string path, Obj item)
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (string line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    double number;
                    bool isNumber = double.TryParse(value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out number);
                    if (key == "UT" && isNumber) item["ut"] = number;
                    else if (key == "vesselCount" && isNumber) item["vessels"] = number;
                    else if (key == "funds" && isNumber) item["funds"] = number;
                }
            }
            catch (Exception)
            {
                // The save is listed without its details.
            }
        }
    }
}
