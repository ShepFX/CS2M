using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal;
using Colossal.IO.AssetDatabase;
using CS2M.Util;
using Game.Assets;
using Game.PSI.PdxSdk;
using Game.SceneFlow;
using Game.Serialization;
using Game.Settings;
using Game.UI;
using Game.UI.Menu;
using Unity.Entities;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CS2M.Helpers
{
    /// <summary>
    ///     Saves the city under a name of its own before the player hosts it, so what happens in the session can be
    ///     undone. Works like the game's auto-save (Game.AutoSaveSystem), but leaves "Continue" and the number of
    ///     auto-saves alone.
    /// </summary>
    internal static class CityBackup
    {
        /// <summary>
        ///     Saves the city and deletes its oldest backups. Call it on the main thread.
        /// </summary>
        /// <returns>The name of the save, or null if it failed.</returns>
        public static Task<string> Create()
        {
            var done = new TaskCompletionSource<string>();
            // The queue of the game's own saves and loads. Without a limit, as the game drops what is over it, and
            // the queue returns early when something else is running, so its task says nothing about ours.
            TaskManager.instance.EnqueueTask(SaveHelpers.kSaveLoadTaskName, async () =>
            {
                string name = null;
                try
                {
                    name = await Save();
                }
                catch (Exception e)
                {
                    Log.Error("Backing up the city failed", e);
                }

                done.TrySetResult(name);
            });
            return done.Task;
        }

        private static async Task<string> Save()
        {
            // A session that just ended can still be saving the city for a joiner
            SaveGameSystem saveGameSystem = World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<SaveGameSystem>();
            while (saveGameSystem.Enabled)
            {
                await Task.Yield();
            }

            SaveInfo info = World.DefaultGameObjectInjectionWorld.GetExistingSystemManaged<MenuUISystem>()
                .GetSaveInfo(autoSave: false);
            string name = BackupNames.Create(info.cityName, DateTime.Now);
            SaveGameMetadata lastSave = SharedSettings.instance.userState.lastSaveGameMetadata;
            Log.Info($"Backing up the city as '{name}'");

            bool saved;
            RenderTexture preview = ScreenCaptureHelper.CreateRenderTarget("PreviewSaveGame-CS2M",
                MenuHelpers.kPreviewWidth, MenuHelpers.kPreviewHeight);
            try
            {
                ScreenCaptureHelper.CaptureScreenshot(Camera.main, preview, new MenuHelpers.SaveGamePreviewSettings());
                saved = await GameManager.instance.Save(name, info, AssetDatabase.user, preview);
            }
            finally
            {
                Object.Destroy(preview);
            }

            if (!saved)
            {
                Log.Warn("The game could not write the backup save (is the disk full?)");
                return null;
            }

            // The backup is there by now; nothing below may report it as failed
            try
            {
                RestoreLastSave(lastSave);
                DeleteOutdated(info.cityName);
            }
            catch (Exception e)
            {
                Log.Warn($"Cleaning up after the backup save failed: {e}");
            }

            return name;
        }

        /// <summary>
        ///     The game now takes the backup for the player's last save. "Continue" should still load their own.
        /// </summary>
        private static void RestoreLastSave(SaveGameMetadata lastSave)
        {
            UserState userState = SharedSettings.instance.userState;
            userState.lastSaveGameMetadata = lastSave;
            userState.ApplyAndSave();
            if (lastSave?.target != null)
            {
                Launcher.SaveLastSaveMetadata(lastSave.target);
            }
            else
            {
                Launcher.DeleteLastSaveMetadata();
            }
        }

        private static void DeleteOutdated(string cityName)
        {
            List<SaveGameMetadata> saves = AssetDatabase.user.GetAssets(default(SearchFilter<SaveGameMetadata>))
                .Where(s => s.target?.displayName != null).ToList();
            List<string> outdated = BackupNames.Outdated(cityName,
                saves.Select(s => new KeyValuePair<string, DateTime>(s.target.displayName, s.target.lastModified)));
            foreach (SaveGameMetadata save in saves.Where(s => outdated.Contains(s.target.displayName)).ToList())
            {
                Log.Info($"Deleting the old backup '{save.target.displayName}'");
                SaveHelpers.DeleteSaveGame(save);
            }
        }
    }
}
