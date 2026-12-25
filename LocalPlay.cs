using System;
using System.IO;
using Kitchen;
namespace ChefBot
{
    public partial class ChefBotSystem
    {
        string localPlayPath, localPlayKey, localDirectory, directoryKey;
        bool returnedToLobby;
        Unity.Entities.Entity localLayout;
        int localSlot;
        int localDish;
        string TrainingRoot => liveAuto || localDirectory == null ? Dump.Dir : localDirectory;
        void SelectTrainingSave()
        {
            if (!HasSingleton<SSelectedLocation>() || !HasSingleton<SFixedSeed>()) return;
            var current = GetSingleton<SSelectedLocation>();
            if (!current.Valid || current.Selected.Slot <= 0) return;
            var layout = GetSingletonEntity<SLayout>();
            if (directoryKey != null && !returnedToLobby && localLayout == layout && localSlot == current.Selected.Slot) return;
            string key = LocalPlayKey();
            if (key == null) return;
            if (key == directoryKey && !returnedToLobby) { localLayout = layout; return; }
            string directory = Path.Combine(Dump.Dir, "learning", key);
            var choice = GetSingleton<SSelectedLocation>().Selected;
            if (choice.State == SaveState.Empty && GetSingleton<SDay>().Day <= 1 && Directory.Exists(directory))
                Directory.Move(directory, directory + "-previous-" + Guid.NewGuid().ToString("N"));
            try { string from = LocalLearning.CarryOver(Path.Combine(Dump.Dir, "learning"), directory); if (from != null) Log("LEARN new restaurant starts with what was learned in " + from); }
            catch (Exception ex) { Log("LEARN nothing carried over: " + ex.Message); }
            WorkshopSeed.Install(typeof(ChefBotSystem).Assembly, directory);
            returnedToLobby = false;
            if (livePpoActive) LivePpoStop();
            ledger = null;
            livePhase = "idle";
            historyDay = false;
            trainingLoaded = dishLoaded = deliveryLoaded = rareReserveLoaded = false;
            liveLoaded = liveMissing = hobExplorationLoaded = hobOutcomeLoaded = false;
            hobPendingMeals.Clear();
            hobExplorationDecisions = 0;
            localLayout = layout;
            localSlot = choice.Slot;
            directoryKey = key;
            localDirectory = directory;
            localDish = RestaurantDish(choice);
        }
        int RestaurantDish(CLocationChoice choice) =>
            HasSingleton<SRunHeat>() ? GetSingleton<SRunHeat>().Dish : choice.MainDish;
        string LocalPlayKey()
        {
            // SLayout is the authoritative kitchen simulation, absent on remote clients.
            if (!HasSingleton<SLayout>() || !HasSingleton<SSelectedLocation>() || HasSingleton<SPracticeMode>()) return null;
            var selected = GetSingleton<SSelectedLocation>();
            if (!selected.Valid) return null;
            var choice = selected.Selected;
            // Newly opened slots may have no menu or seed in the lobby choice.
            if (choice.Slot <= 0 || !HasSingleton<SFixedSeed>()) return null;
            var seed = GetSingleton<SFixedSeed>().Seed;
            return "slot-" + choice.Slot + "-dish-" + RestaurantDish(choice) + "-seed-" + LocalSeed(seed.Value.ToString());
        }
        static string LocalSeed(string value) =>
            BitConverter.ToString(System.Text.Encoding.UTF8.GetBytes(value)).Replace("-", "");
        bool LocalPlayMatches() => localPlayKey != null && localPlayKey == directoryKey
            && HasSingleton<SSelectedLocation>() && GetSingleton<SSelectedLocation>().Selected.Slot == localSlot;
        void LocalPlayStart()
        {
            LivePpoStop();
            localPlayKey = LocalPlayKey();
            if (localPlayKey == null || localPlayKey != directoryKey) return;
            localPlayPath = Path.Combine(TrainingRoot, "ppo15.bin");
            LivePpoStart();
        }
    }
}
