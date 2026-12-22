using System;
using System.IO;
namespace ChefBot
{
    static class HobOutcomeTests
    {
        static int checks;
        static void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
        static void Main()
        {
            var model = new HobOutcomeModel();
            var direct = HobOutcomeModel.Features(12, 16, 8, true, true, false, true, 0);
            var loose = HobOutcomeModel.Features(12, 16, 8, true, false, false, false, 2);
            Check(model.Estimate(20, direct) == 20, "unseen uses physical seconds");
            for (int i=0; i<80; i++)
            {
                model.Observe(20, loose, 43, true);
                model.Observe(20, direct, 22, true);
            }
            Check(model.Estimate(20, loose) > model.Estimate(20, direct) + 10, "learns secondary assembly overhead");
            var equivalent = HobOutcomeModel.Features(12,16,8,true,true,false,true,0);
            Check(model.Estimate(20,equivalent) == model.Estimate(20,direct), "positions and recipe IDs cannot fragment evidence");
            float previous = model.Estimate(20,direct);
            model.Observe(20,direct,22,false);
            Check(model.Estimate(20,direct) > previous, "mistakes increase cost");
            int count = model.Updates;
            Check(!model.Observe(20,direct,float.NaN,true) && model.Updates == count, "invalid observation rejected");
            Check(HobOutcomeModel.Close(20,21.5f) && !HobOutcomeModel.Close(20,23), "exploration bounded by seconds and percentage");
            var isolated = new HobOutcomeModel();
            var normalParallel = HobOutcomeModel.Features(12, 8, 8, true, true, false, false, 0);
            var reverseParallel = HobOutcomeModel.Features(12, 8, 8, true, true, true, false, 0);
            var serial = HobOutcomeModel.Features(12, 8, 8, false, false, false, false, 0);
            isolated.Observe(15.3f, reverseParallel, 15.73f, true);
            float reverseBefore = isolated.Estimate(15.3f, reverseParallel);
            isolated.Observe(13.23f, normalParallel, 51.64f, false);
            Check(isolated.Estimate(15.3f, reverseParallel) == reverseBefore,
                "missed normal deadline does not penalize proven offheat schedule");
            Check(isolated.Estimate(18.17f, serial) == 18.17f,
                "parallel failure does not alter serial timing evidence");
            Check(isolated.Estimate(13.23f, normalParallel) > 13.23f,
                "failed execution mode retains penalty");
            Check(isolated.Estimate(15.3f, reverseParallel) < isolated.Estimate(18.17f, serial),
                "viable observed 15 second offheat pair remains preferable to slower serial");
            var schedule = HobOutcomeModel.ScheduleFeatures(new[]{13.33f,13.33f,3f}, 5, true, true, new[]{2,0,1}, 2);
            var scheduleLoose = HobOutcomeModel.ScheduleFeatures(new[]{13.33f,13.33f,3f}, 5, true, false, new[]{2,0,1}, 2);
            var scheduleSerial = HobOutcomeModel.ScheduleFeatures(new[]{13.33f,13.33f,3f}, 5, false, true, new[]{2,0,1}, 2);
            Check(isolated.Estimate(20, schedule) == 20 && isolated.Samples(schedule) == 0,
                "pair failures do not seed flexible direct plate service");
            isolated.Observe(20, schedule, 48, true);
            Check(isolated.Estimate(20, schedule) > 20 && isolated.Samples(schedule) == 1,
                "flexible service learns observed assembly time");
            Check(isolated.Estimate(20, scheduleLoose) == 20 && isolated.Estimate(20, scheduleSerial) == 20,
                "flexible direct parallel service separated from loose and serial modes");
            var changedLaunch = HobOutcomeModel.ScheduleFeatures(new[]{3f,13.33f,13.33f}, 5, true, true, new[]{0,1,2}, 2);
            var changedFinish = HobOutcomeModel.ScheduleFeatures(new[]{13.33f,13.33f,3f}, 5, true, true, new[]{0,1,2}, 2);
            Check(schedule[11] != changedLaunch[11] && schedule[15] != changedFinish[15],
                "launch and finish timing order have continuous features");
            var wide = HobOutcomeModel.ScheduleFeatures(new[]{4f,5f,6f,7f,8f}, 5, true, true, new[]{0,1,2,3,4}, 0);
            var widerDuration = HobOutcomeModel.ScheduleFeatures(new[]{4f,5f,6f,7f,9f}, 5, true, true, new[]{0,1,2,3,4}, 0);
            Check(wide[19] == 1.25f && wide[20] != widerDuration[20] && wide[21] != widerDuration[21]
                && wide[22] != widerDuration[22], "portions beyond fourth contribute timing moments");
            string path = Path.GetTempFileName();
            try
            {
                model.Save(path); var restored = new HobOutcomeModel(); restored.Load(path);
                Check(restored.Updates == model.Updates && restored.Estimate(20,loose) == model.Estimate(20,loose), "persistent generalized evidence");
                Check(isolated.RankingEstimate(13.23f, normalParallel) > 13.23f,
                    "observed failure retains confidence-weighted ranking penalty");
                isolated.Save(path); var restoredModes = new HobOutcomeModel(); restoredModes.Load(path);
                Check(restoredModes.Estimate(15.3f, reverseParallel) == isolated.Estimate(15.3f, reverseParallel)
                    && restoredModes.Estimate(13.23f, normalParallel) == isolated.Estimate(13.23f, normalParallel)
                    && restoredModes.Estimate(18.17f, serial) == isolated.Estimate(18.17f, serial),
                    "independent execution modes survive persistence");
                Check(restoredModes.Estimate(20, schedule) == isolated.Estimate(20, schedule)
                    && restoredModes.Samples(schedule) == 1 && restoredModes.Samples(scheduleLoose) == 0,
                    "flexible service modes survive v4 persistence");
                Check(restoredModes.Samples(normalParallel) == 1 && restoredModes.Samples(serial) == 0
                    && restoredModes.RankingEstimate(13.23f, normalParallel) == isolated.RankingEstimate(13.23f, normalParallel),
                    "per-mode confidence survives persistence");
                using (var legacy = new BinaryWriter(File.Create(path)))
                { legacy.Write(1); legacy.Write(7); for (int i = 0; i < 10; i++) legacy.Write(i == 0 ? 3f : 0f); }
                var migrated = new HobOutcomeModel(); migrated.Load(path);
                Check(migrated.Updates == 7 && migrated.Estimate(20, normalParallel) == 23
                    && migrated.Estimate(20, reverseParallel) == 23, "legacy model estimates preserved across modes");
                Check(migrated.RankingEstimate(20, normalParallel) == 20,
                    "unsupported legacy residual cannot dominate physical timing");
                // Reproduce a v2 file polluted by a shared historical failure.
                using (var v2 = new BinaryWriter(File.Create(path)))
                { v2.Write(2); v2.Write(7); for (int i = 0; i < 40; i++) v2.Write(i % 10 == 0 ? 30f : 0f); }
                var polluted = new HobOutcomeModel(); polluted.Load(path);
                Check(polluted.Estimate(29.95f, normalParallel) > 41.71f
                    && polluted.RankingEstimate(29.95f, normalParallel) < polluted.RankingEstimate(41.71f, serial),
                    "contaminated v2 residual does not exclude faster safe parallel plan");
                polluted.Observe(29.95f, normalParallel, 31, true);
                Check(polluted.Samples(normalParallel) == 1 && polluted.Samples(serial) == 0,
                    "new observations support only executed mode");
                migrated.Observe(20, normalParallel, 60, false);
                Check(migrated.Estimate(20, reverseParallel) == 23, "legacy migration isolates future outcomes");
                using (var v3 = new BinaryWriter(File.Create(path)))
                {
                    v3.Write(3); v3.Write(7);
                    for (int i = 0; i < 40; i++) v3.Write(i % 10 == 0 ? 2f : 0f);
                    for (int i = 0; i < 4; i++) v3.Write(i == 1 ? 3 : 0);
                }
                var migratedV3 = new HobOutcomeModel(); migratedV3.Load(path);
                Check(migratedV3.Estimate(20,normalParallel) == 22 && migratedV3.Samples(normalParallel) == 3,
                    "v3 pair weights and confidence migrate");
                Check(migratedV3.Estimate(20,schedule) == 20 && migratedV3.Samples(schedule) == 0,
                    "v3 historical evidence leaves schedule mode cold");
                File.WriteAllText(path,"bad"); restored.Load(path);
                Check(restored.Updates == model.Updates, "corrupt read preserves existing model");
            }
            finally { File.Delete(path); }
            Console.WriteLine("HobOutcome: " + checks + " checks passed");
        }
    }
}
