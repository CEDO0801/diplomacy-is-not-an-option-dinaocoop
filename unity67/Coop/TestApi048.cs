// 0.4.8 (update worker): test commands for the update check and the game-version warning (ModUpdate.cs). Test copies only.
//   upd [state]              state, newest version, page link, error, download percent, checksums, helper, game build,
//                            update folder content, result of the last update, opened download pages
//   upd url <http://127.0.0.1:port/...>   release API address (a local mock); "upd url off" = none
//   upd check                ask again (mock); "upd check real" = once against GitHub (smoke test)
//   upd download             the UPDATE button's work without the button (the bots press the button)
//   upd build <n>|off        Steam build id as if the game reported it
//   upd gasha <hex>|none|off GameAssembly.dll hash as if read ("none" = not readable)
//   upd timeout <ms>|off     shorter HTTP timeout for the no-network case
//   upd helper on|off|kill   start the install helper after a download (off in test mode) / stop a waiting helper
//   upd cmp <a> <b>          the version compare (-1/0/1) and what is read from both
//   upd page open|close      the co-op page; upd press <label> presses a page button by its DE or EN label
using System;
using System.IO;
using System.Linq;
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    internal static class TestApi048
    {
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        internal static string Handle(World w, EntityManager em, string[] a) => Menu(a);

        internal static string Menu(string[] a)
        {
            if (a.Length == 0 || a[0] != "upd") return null;
            string op = a.Length > 1 ? a[1] : "state";
            string arg = a.Length > 2 ? a[2] : "";
            try
            {
                switch (op)
                {
                    case "state": return State();
                    case "url":
                        if (arg != "off" && !arg.StartsWith("http://127.0.0.1:")) return TestApiExt.Err("only http://127.0.0.1:<port>/... or off");
                        ModUpdate.TestApiUrl = arg == "off" ? "" : arg;
                        ModUpdate.TestRealCheck = false;
                        return Ok(new JObject { ["url"] = ModUpdate.TestApiUrl });
                    case "check":
                        if (arg == "real") { ModUpdate.TestApiUrl = ""; ModUpdate.TestRealCheck = true; }
                        return Ok(new JObject { ["start"] = ModUpdate.StartCheck(true) });
                    case "download": return Ok(new JObject { ["start"] = ModUpdate.StartDownload() });
                    case "page": return Ok(new JObject { ["page"] = arg == "close" ? CoopMenu.ClosePage() : CoopMenu.OpenPage() });
                    case "press": return Ok(new JObject { ["press"] = CoopMenu.Press(string.Join(" ", a.Skip(2))) });
                    case "build":
                        ModUpdate.TestBuild = arg == "off" ? -1 : int.Parse(arg);
                        return Ok(new JObject { ["build"] = ModUpdate.TestBuild, ["changed"] = ModUpdate.GameChanged });
                    case "gasha":
                        ModUpdate.TestGaSha = arg == "off" ? null : arg.ToLowerInvariant();
                        return Ok(new JObject { ["gasha"] = ModUpdate.TestGaSha ?? "", ["changed"] = ModUpdate.GameChanged });
                    case "timeout":
                        ModUpdate.TestTimeoutMs = arg == "off" ? 0 : int.Parse(arg);
                        return Ok(new JObject { ["timeout"] = ModUpdate.TestTimeoutMs });
                    case "helper":
                        if (arg == "kill")
                        {
                            int pid = ModUpdate.HelperPid;
                            bool killed = false;
                            if (pid > 0) try { System.Diagnostics.Process.GetProcessById(pid).Kill(); killed = true; } catch (Exception) { }
                            return Ok(new JObject { ["pid"] = pid, ["killed"] = killed });
                        }
                        ModUpdate.TestHelper = arg == "on";
                        return Ok(new JObject { ["helper"] = ModUpdate.TestHelper });
                    case "cmp":
                    {
                        string b = a.Length > 3 ? a[3] : "";
                        var x = ModUpdate.ParseVersion(arg); var y = ModUpdate.ParseVersion(b);
                        return Ok(new JObject
                        {
                            ["a"] = x == null ? "null" : string.Join(".", x), ["b"] = y == null ? "null" : string.Join(".", y),
                            ["cmp"] = ModUpdate.Compare(x, y),
                        });
                    }
                    default: return TestApiExt.Err("upd state|url|check|download|page|press|build|gasha|timeout|helper|cmp");
                }
            }
            catch (Exception ex) { return TestApiExt.Err(ex.GetType().Name + ": " + ex.Message); }
        }

        private static string State()
        {
            var o = new JObject
            {
                ["state"] = ModUpdate.St.ToString(),
                ["latest"] = ModUpdate.Latest,
                ["version"] = Plugin.Version,
                ["page"] = ModUpdate.PageUrl,
                ["error"] = ModUpdate.LastError,
                ["percent"] = ModUpdate.Percent,
                ["canDownload"] = ModUpdate.CanDownload,
                ["wantSha"] = ModUpdate.WantSha,
                ["gotSha"] = ModUpdate.GotSha,
                ["helperPid"] = ModUpdate.HelperPid,
                ["helperOn"] = ModUpdate.TestHelper,
                ["gaSha"] = ModUpdate.GaSha,
                ["steamBuild"] = ModUpdate.SteamBuild,
                ["shownBuild"] = ModUpdate.ShownBuild,
                ["gameChanged"] = ModUpdate.GameChanged,
                ["url"] = ModUpdate.TestApiUrl,
                ["pageOpened"] = ModUpdate.PageOpened,
                ["pageOpenedUrl"] = ModUpdate.PageOpenedUrl,
                ["resultVersion"] = ModUpdate.ResultVersion,
                ["resultCode"] = ModUpdate.ResultCode,
                ["role"] = Plugin.Role.ToString(),
            };
            string stage = ModUpdate.Stage;
            var files = new JArray();
            if (stage != null && Directory.Exists(stage))
                foreach (var f in Directory.GetFileSystemEntries(stage).OrderBy(x => x)) files.Add(Path.GetFileName(f));
            o["stage"] = stage ?? "";
            o["stageExists"] = stage != null && Directory.Exists(stage);
            o["stageFiles"] = files;
            return Ok(o);
        }
    }
}
