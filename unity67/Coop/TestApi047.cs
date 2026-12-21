// 0.4.7 (save worker): test commands for the save copy (SaveCopy.cs). Test copies only.
//   scopy [state]            role, feature, host/guest counters, last copy name, last refusal, last notice text, the
//                            "Co-op ..." saves and left-over temp files in the profile folder
//   scopy file <name>        one save (name may hold spaces): size and SHA-256 of both files, and whether the game's own
//                            save list (SavedGames.GetSaveFilesListOrdered with the panel's configuration) shows it
//   scopy fault badsha|off   host: the next copy is sent with a wrong checksum (the guest must refuse it)
//   scopy forget             guest: forget which copies this run wrote (= the game was restarted): the next copy must
//                            take a new name instead of replacing a file
//   scopy plant <name>       write a small foreign file with a "Co-op ..." save name; scopy unplant <name> removes it
//                            (only if it still is that file)
//   scopy autosave [name]    host, in a game: the save request of the game's own autosave (default AutoSave_1)
//   scopy host [port]        a copy that plays alone starts hosting over the test TCP transport
using System;
using System.IO;
using System.Linq;
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    internal static class TestApi047
    {
        private const string Decoy = "coop-test decoy, not a save";

        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length > 1 && a[0] == "scopy" && a[1] == "autosave")
            {
                // the request the game's own autosave makes (SaveLoadSystem: "AutoSave_<n>", IsAutoSave)
                string name = a.Length > 2 ? a[2] : "AutoSave_1";
                if (!name.StartsWith("AutoSave_")) return TestApiExt.Err("only AutoSave_<n>");
                if (new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>()).Any(em)) return TestApiExt.Err("a save request is waiting");
                var e = Ecs.Create(em, Ecs.RW<Components.RawComponents.SaveRequest>());
                Ecs.Set(em, e, new Components.RawComponents.SaveRequest { SaveName = new Unity.Collections.FixedString128Bytes(name), IsAutoSave = true });
                return Ok(new JObject { ["name"] = name });
            }
            return Menu(a);
        }

        internal static string Menu(string[] a)
        {
            if (a.Length == 0 || a[0] != "scopy") return null;
            string op = a.Length > 1 ? a[1] : "state";
            string rest = string.Join(" ", a.Skip(2));
            try
            {
                switch (op)
                {
                    case "state": return State();
                    case "file": return FileInfoOf(rest);
                    case "fault":
                        SaveCopy.TestFault = rest == "off" ? "" : rest;
                        return Ok(new JObject { ["fault"] = SaveCopy.TestFault });
                    case "forget":
                        return Ok(new JObject { ["forgot"] = SaveCopy.TestForget() });
                    case "plant":
                    case "unplant":
                    {
                        if (!rest.StartsWith("Co-op ") || Path.GetFileName(rest) != rest || rest.IndexOf('.') >= 0) return TestApiExt.Err("only a plain 'Co-op ...' name");
                        string p = Path.Combine(Join.ProfileDir(), rest);
                        if (op == "plant")
                        {
                            if (File.Exists(p) || File.Exists(p + ".dat")) return TestApiExt.Err("exists already");
                            File.WriteAllText(p, Decoy);
                            return Ok(new JObject { ["planted"] = rest });
                        }
                        bool mine = File.Exists(p) && new FileInfo(p).Length == Decoy.Length && File.ReadAllText(p) == Decoy;
                        if (mine) File.Delete(p);
                        return Ok(new JObject { ["removed"] = mine, ["exists"] = File.Exists(p) });
                    }
                    case "host":
                        if (Plugin.Role != Role.Off) return Ok(new JObject { ["r"] = "role " + Plugin.Role });
                        // a copy started without -coop has the default port: the test pair's port comes with the command
                        if (int.TryParse(rest, out int port) && port > 1024 && port < 65536) Plugin.Port = port;
                        Plugin.StartCoop(Role.Host, 0, false);
                        return Ok(new JObject { ["r"] = "ok", ["role"] = Plugin.Role.ToString(), ["port"] = Plugin.Port });
                }
            }
            catch (Exception ex) { return TestApiExt.Err($"{ex.GetType().Name}: {ex.Message}"); }
            return TestApiExt.Err("scopy state|file|fault|forget|plant|unplant|autosave|host");
        }

        private static string State()
        {
            string dir = Join.ProfileDir();
            var copies = new JArray(); var temps = new JArray();
            if (Directory.Exists(dir))
            {
                foreach (var f in Directory.GetFiles(dir, "Co-op *").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)) copies.Add(f);
                foreach (var f in Directory.GetFiles(dir, SaveCopy.TempPrefix + "*").Select(Path.GetFileName)) temps.Add(f);
            }
            string gameDir = "?";
            try { gameDir = UI.Profiles.CurrentProfilePath; } catch (Exception ex) { gameDir = "err " + ex.GetType().Name; }
            return Ok(new JObject
            {
                ["role"] = Plugin.Role.ToString(), ["on"] = Features.On(SaveCopy.Feature), ["connected"] = Plugin.Net != null && Plugin.Net.Connected,
                ["guestReady"] = HostSnapshotSystem.GuestReady, ["guestLeft"] = Join.GuestLeft, ["loadGen"] = ReplaySession.LoadGen,
                ["hostSaves"] = SaveCopy.HostSaves, ["hostSent"] = SaveCopy.HostSent, ["hostSkipped"] = SaveCopy.HostSkipped,
                ["hostDropped"] = SaveCopy.HostDropped, ["hostFailed"] = SaveCopy.HostFailed, ["lastHostSave"] = SaveCopy.LastHostSave,
                ["done"] = SaveCopy.GuestDone, ["refused"] = SaveCopy.GuestRefused, ["dropped"] = SaveCopy.GuestDropped,
                ["lastFile"] = SaveCopy.LastFile, ["lastRefusal"] = SaveCopy.LastRefusal, ["notice"] = SaveCopy.LastNotice,
                ["fault"] = SaveCopy.TestFault, ["dir"] = dir, ["gameDir"] = gameDir, ["copies"] = copies, ["temps"] = temps,
                ["now"] = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"),
            });
        }

        private static string FileInfoOf(string name)
        {
            if (name == "" || Path.GetFileName(name) != name) return TestApiExt.Err("scopy file <save name>");
            string p = Path.Combine(Join.ProfileDir(), name);
            var o = new JObject { ["name"] = name };
            bool ex = File.Exists(p), dat = File.Exists(p + ".dat");
            o["exists"] = ex; o["dat"] = dat;
            if (ex) { var b = File.ReadAllBytes(p); o["size"] = b.Length; o["sha"] = SaveCopy.Sha(b); o["mtime"] = File.GetLastWriteTime(p).ToString("HH:mm:ss.fff"); }
            if (dat) { var b = File.ReadAllBytes(p + ".dat"); o["datSize"] = b.Length; o["datSha"] = SaveCopy.Sha(b); }
            // what the game's own save list would show: files without extension whose header reads and whose DLC is there
            try
            {
                var panel = UnityEngine.Resources.FindObjectsOfTypeAll<SavedGames>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
                var cfg = panel != null ? panel._commonConfiguration : null;
                o["panel"] = panel != null; o["cfg"] = cfg != null;
                var list = SavedGames.GetSaveFilesListOrdered(cfg);
                bool listed = false;
                for (int i = 0; i < list.Count; i++) if (list[i].Name == name) listed = true;
                o["listed"] = listed; o["listCount"] = list.Count;
                o["newest"] = list.Count > 0 ? list[list.Count - 1].Name : "";
                // "header": the list above was built WITH the panel's configuration, so the game itself read this save's
                // header and found its DLC. (Not Profiles.GetHeaderFromSave from here: its out value is a struct the
                // interop hands over wrongly; reading a field of it crashed the game, run f047s-a1.)
                o["header"] = listed && cfg != null;
            }
            catch (Exception e) { o["listErr"] = $"{e.GetType().Name}: {e.Message}"; }
            return Ok(o);
        }
    }
}
