using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Controllers;
using Kitchen;
using Kitchen.NetworkSupport;
using KitchenMods;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace ChefBot
{
    // The game freezes without focus, which silently stops a supervised run on the title screen.
    // Only an active training lease changes that; a normal player's game keeps its own behaviour.
    public sealed class LiveBackground : IModInitializer
    {
        public void PostActivate(Mod mod) => Apply();
        public void PreInject() => Apply();
        public void PostInject() => Apply();
        static bool titleHelper;
        static void Apply()
        {
            try
            {
                string lease = Path.Combine(Application.persistentDataPath, "ChefBot", "real-days", "session.lease");
                if (!File.Exists(lease) || (DateTime.UtcNow - File.GetLastWriteTimeUtc(lease)).TotalSeconds > 30) return;
                Application.runInBackground = true;
                Debug.Log("[parzisfriend] LIVE keeps running without focus");
                if (titleHelper) return;
                titleHelper = true;
                TitlePasser.Begin();
            }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] background: " + ex.Message); }
        }
    }

    // "Press any key" cannot be reached from outside while another app has focus. Runs only in a
    // supervised session, stops as soon as the kitchen systems exist or after three minutes.
    static class TitlePasser
    {
        static readonly DateTime started = DateTime.UtcNow;
        static DateTime next = DateTime.UtcNow.AddSeconds(5);
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static bool down, active, starting;
        static int ticks, presses;
        static Timer watch;
        static double Age => (DateTime.UtcNow - started).TotalSeconds;

        public static void Begin()
        {
            active = true;
            InputSystem.onBeforeUpdate += Tick;
            Canvas.willRenderCanvases += Tick;
            // Says whether the game's own loop is alive even when nothing on the main thread runs.
            watch = new Timer(_ => Debug.Log($"[parzisfriend] LIVE title {Age:0}s ticks={ticks} presses={presses}"), null, 15000, 30000);
        }
        static void End(string result)
        {
            active = false;
            InputSystem.onBeforeUpdate -= Tick;
            Canvas.willRenderCanvases -= Tick;
            watch?.Dispose();
            Debug.Log($"[parzisfriend] LIVE title {result} after {Age:0}s presses={presses}");
        }
        static void Tick()
        {
            if (!active) return;
            ticks++;
            Application.runInBackground = true;
            bool ready = ChefBotSystem.Instance != null;
            if (!down && (ready || Age > 180)) { End(ready ? "passed" : "could not be passed"); return; }
            if (starting || DateTime.UtcNow < next) return;
            try
            {
                object source = InputSourceIdentifier.DefaultInputSource;
                int player = Player(source);
                if (player != 0 && !down) { StartOffline(player); return; }
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                Keyboard keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
                if (!keyboard.enabled) InputSystem.EnableDevice(keyboard);
                down = !down;
                InputSystem.QueueStateEvent(keyboard, down ? new KeyboardState(Key.Space) : new KeyboardState());
                next = DateTime.UtcNow.AddSeconds(down ? .15 : 2);
                // A queued key joins a player only if the unpaired-device listener sees it; ask directly too.
                if (!down || ++presses < 3 || source == null) return;
                source.GetType().GetMethod("AssignController", Any)?.Invoke(source, new object[] { keyboard });
            }
            catch (Exception ex) { End("failed: " + ex.GetBaseException().Message); }
        }
        static int Player(object source)
        {
            for (Type t = source?.GetType(); t != null; t = t.BaseType)
                if (t.GetField("Players", Any | BindingFlags.DeclaredOnly)?.GetValue(source) is IDictionary players)
                    return players.Keys.Cast<int>().FirstOrDefault();
            return 0;
        }
        // The same calls the menu's offline play button makes, with the first existing profile.
        static void StartOffline(int player)
        {
            var store = ProfileStore.Main;
            store.Load();
            var profiles = store.AvailableProfiles();
            if (profiles.Count == 0) { End("needs a player profile"); return; }
            starting = true;
            Session.RetainedPlayers.Clear();
            Session.RetainedPlayers.Add(new RetainedPlayer { PlayerProfile = profiles[0], InputPlayerID = player });
            PropertyInfo network = typeof(NetworkHelpers).GetProperty("CurrentNetworkPermissions");
            network.SetValue(null, Enum.ToObject(network.PropertyType, 1));
            Session.CreateGame(false, false);
            Debug.Log($"[parzisfriend] LIVE title offline game requested after {Age:0}s");
        }
    }
}
