using System;
using System.Collections.Generic;
using System.Linq;
using DinaoCoop.Json;
using Steamworks;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// z14x test commands, group Steam join (REVIEW-STEAM S1-S7) without real Steam: the Steam transport runs in SIM mode
    /// (SteamTransport.Sim: no Steam API call, sends recorded). DINAO_COOP_TESTMODE=1 only; null = not my command.
    /// Never starts a real Steam session, never invites, never reads the clipboard. Fake SteamIDs only.
    /// Commands (menu and game world), all "steamsim ...":
    ///   state                       role, link, join page error, pending join, buttons, pumps/runners, transport counters
    ///   peek                        real dispatcher activity (no simulated session)
    ///   layout                      S3 native layout check (same line StartCoop logs)
    ///   guest &lt;id&gt; [timeout s]      sim on, connect timeout (default 20), CoopMenu.Join(id), join page opened
    ///   code &lt;text&gt;                 CoopMenu.Join(text) as typed (wrong code check), sim on
    ///   host                        sim on, CoopMenu.Host()
    ///   failed [id]                 S2 a SessionFailed (callback 1252) for id (default: my peer) through the real handler
    ///   alive                       the host answers (keepalive arrived now)
    ///   kaerr &lt;EResult|OK&gt;          S2 result of every simulated send (k_EResultNoConnection, ...)
    ///   request &lt;id&gt;               S5 host: a session request from id
    ///   part &lt;session&gt; &lt;id&gt; &lt;part&gt; &lt;parts&gt; &lt;len&gt;   S5 a received channel-0 part (test type, never in the inbox)
    ///   hold on|off                 S5 keep parts in the outbox
    ///   send &lt;bytes&gt;                S5 queue a test frame of that size (400 KB per part)
    ///   timeout &lt;s&gt;                 S1b connect timeout
    ///   open                        open the co-op page on the join panel
    ///   press &lt;label&gt;              the next repaint clicks that button (ABBRECHEN, BEITRETEN, ...)
    ///   abort                       S1c CoopMenu.Abort() (what ABBRECHEN does)
    ///   stop                        end a simulated host or guest (Plugin.StopCoop) between stages
    ///   joinreq &lt;id&gt;               S4 a Steam join request "+coopjoin id" (as SteamJoin delivers it), sim on
    ///   friends &lt;id:host|idle,...&gt;|off   S1a fixed friend list on the join panel (sim on)
    ///   restart                     S6 StartCoop again with the same role
    ///   savename &lt;name&gt;            S7 would the guest write this file name from the host
    ///   loopback                    z14z A: Steam socket pair on this PC (no network, no second player): keepalive,
    ///                               113 B and 70 KB through the transport's Il2CppStructArray receive path (needs Steam)
    ///   status                      z14z B: native GetSessionConnectionInfo for a fake SteamID (no session: state None)
    ///   layoutfail on|off           z14z 8.3 the layout self test reports MISMATCH (next StartCoop blocks Steam co-op)
    ///   failstart &lt;n&gt;              z14z N1 the next n transport setups throw (sim)
    ///   ka &lt;protocol|old&gt;           z14z N2 a keepalive with that protocol (old = a build before z14z) from the peer
    ///   joincheck                   z14z S7 the guest's check of "save" messages (good, bad name, missing, bad data)
    ///   off                         sim off, all test settings back
    /// </summary>
    internal static class TestApiSteam
    {
        private static string Err(string e) => TestApiExt.Err(e);
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        internal static string Handle(World w, EntityManager em, string[] a) => Common(a);
        internal static string Menu(string[] a) => Common(a);

        private static SteamTransport T => Plugin.Net as SteamTransport;

        private static string Common(string[] a)
        {
            if (a.Length == 0 || a[0] != "steamsim") return null;
            if (!Plugin.TestMode) return Err("test mode only");
            string op = a.Length > 1 ? a[1] : "state";
            string arg = a.Length > 2 ? a[2] : "";
            switch (op)
            {
                case "state": return State();
                case "peek": return Ok(new JObject
                {
                    ["installed"] = SteamPeek.Installed, ["calls"] = SteamPeek.Calls, ["callbacks"] = SteamPeek.Callbacks,
                    ["role"] = Plugin.Role.ToString(), ["version"] = Plugin.Version,
                });
                case "layout":
                {
                    string line = SteamTransport.SelfTest(out bool ok);
                    Plugin.Write("test: " + line);
                    return Ok(new JObject { ["layoutOk"] = ok, ["line"] = line });
                }
                case "guest":
                {
                    if (Plugin.Role != Role.Off) return Err("role is " + Plugin.Role);
                    SteamTransport.Sim = true;
                    if (a.Length > 3) CoopMenu.ConnectTimeout = TestApiExt.F(a[3]);
                    string r = CoopMenu.Join(arg);
                    if (r == "ok") CoopMenu.OpenJoin();
                    Plugin.Write($"test: steamsim guest -> {r} (timeout {CoopMenu.ConnectTimeout} s)");
                    return Ok(new JObject { ["join"] = r });
                }
                case "code":
                {
                    if (Plugin.Role != Role.Off) return Err("role is " + Plugin.Role);
                    SteamTransport.Sim = true;
                    return Ok(new JObject { ["join"] = CoopMenu.Join(string.Join(" ", a.Skip(2))) });
                }
                case "host":
                {
                    if (Plugin.Role != Role.Off) return Err("role is " + Plugin.Role);
                    SteamTransport.Sim = true;
                    return Ok(new JObject { ["host"] = CoopMenu.Host() });
                }
                case "joinreq":
                {
                    SteamTransport.Sim = true; // a join it starts must not touch the (absent) Steam API
                    string r = CoopMenu.JoinRequest(CoopMenu.ConnectPrefix + arg);
                    return Ok(new JObject { ["result"] = r });
                }
                case "timeout": CoopMenu.ConnectTimeout = TestApiExt.F(arg); return Ok(new JObject { ["timeout"] = CoopMenu.ConnectTimeout });
                case "open": return Ok(new JObject { ["open"] = CoopMenu.OpenJoin() });
                case "press": return Ok(new JObject { ["press"] = CoopMenu.Press(string.Join(" ", a.Skip(2))) });
                case "abort": return Ok(new JObject { ["abort"] = CoopMenu.Abort() });
                case "stop":
                {
                    // end any simulated session (host or guest) between bot stages
                    if (Plugin.Role != Role.Off && Plugin.UseSteam && !SteamTransport.Sim) return Err("real steam session: not stopped by a test");
                    if (Plugin.Role != Role.Off) Plugin.StopCoop("test stop (steamsim)");
                    return Ok(new JObject { ["role"] = Plugin.Role.ToString() });
                }
                case "friends":
                {
                    if (arg == "off" || arg == "") { CoopMenu.TestFriends = null; return Ok(new JObject { ["friends"] = 0 }); }
                    var l = new List<(ulong, string, bool)>();
                    foreach (var f in arg.Split(','))
                    {
                        var kv = f.Split(':');
                        if (kv.Length != 2 || !ulong.TryParse(kv[0], out ulong id)) return Err("friends id:host|idle,...");
                        l.Add((id, "Testfreund " + (l.Count + 1), kv[1] == "host"));
                    }
                    CoopMenu.TestFriends = l;
                    SteamTransport.Sim = true; // a BEITRETEN press on a test friend starts a simulated join only
                    return Ok(new JObject { ["friends"] = l.Count });
                }
                case "restart":
                {
                    if (Plugin.Role == Role.Off) return Err("no co-op running");
                    if (Plugin.UseSteam && !SteamTransport.Sim) return Err("steam without sim");
                    Plugin.StartCoop(Plugin.Role, Plugin.SteamHostId, Plugin.UseSteam);
                    return State();
                }
                case "savename": return Ok(new JObject { ["name"] = string.Join(" ", a.Skip(2)), ["safe"] = Join.SafeFile(string.Join(" ", a.Skip(2))) });
                case "kaerr":
                {
                    if (arg == "OK" || arg == "") SteamTransport.SimSendResult = EResult.k_EResultOK;
                    else SteamTransport.SimSendResult = (EResult)Enum.Parse(typeof(EResult), arg.StartsWith("k_EResult") ? arg : "k_EResult" + arg, true);
                    return Ok(new JObject { ["result"] = SteamTransport.SimSendResult.ToString() });
                }
                case "hold": SteamTransport.SimHold = arg == "on"; return Ok(new JObject { ["hold"] = SteamTransport.SimHold });
                case "loopback":
                {
                    var v = SteamNative.Loopback(out var d);
                    d["empty_total"] = SteamTransport.EmptyPointers;
                    return Ok(d);
                }
                case "status":
                {
                    var id = new SteamNetworkingIdentity();
                    id.SetSteamID64(76561197960287931UL); // fake, never a session
                    bool ok = SteamNative.SessionStatus(ref id, out int st, out int rate, out long pend);
                    return Ok(new JObject { ["available"] = SteamNative.Available, ["why"] = SteamNative.Why, ["native"] = ok,
                        ["state"] = st, ["rate"] = rate, ["pending"] = pend, ["calls"] = SteamNative.Calls,
                        ["layoutErrors"] = SteamNative.LayoutErrors, ["text"] = SteamNative.State });
                }
                case "layoutfail":
                {
                    SteamTransport.TestLayoutFail = arg == "on";
                    return Ok(new JObject { ["layoutfail"] = SteamTransport.TestLayoutFail });
                }
                case "failstart":
                {
                    SteamTransport.SimFailStarts = int.Parse(arg);
                    return Ok(new JObject { ["failstart"] = SteamTransport.SimFailStarts });
                }
                case "joincheck": return JoinCheck();
                case "off":
                {
                    SteamTransport.SimHold = false;
                    SteamTransport.SimSendResult = EResult.k_EResultOK;
                    CoopMenu.TestFriends = null;
                    CoopMenu.ConnectTimeout = 20f;
                    SteamTransport.TestLayoutFail = false;
                    SteamTransport.SimFailStarts = 0;
                    CoopMenu.SteamBlocked = "";
                    if (Plugin.Role == Role.Off) SteamTransport.Sim = false;
                    return Ok(new JObject { ["sim"] = SteamTransport.Sim });
                }
            }
            // transport ops: only on a simulated Steam transport
            var t = T;
            if (t == null || !SteamTransport.Sim) return Err("no simulated steam transport (steamsim guest|host first)");
            switch (op)
            {
                case "failed":
                {
                    ulong id = arg != "" ? ulong.Parse(arg) : t.PeerId;
                    t.FakeFailed(id);
                    return State();
                }
                case "alive": t.FakeAlive(); return State();
                case "ka":
                {
                    byte[] d;
                    if (arg == "old") { d = new byte[9]; d[0] = (byte)'K'; }
                    else { d = SteamTransport.KeepAliveBytes(); d[2] = byte.Parse(arg); }
                    t.FakeKeepAlive(d);
                    return State();
                }
                case "request": t.FakeRequest(ulong.Parse(arg)); return State();
                case "part":
                {
                    if (a.Length < 7) return Err("part <session> <id> <part> <parts> <len>");
                    uint session = a[2].StartsWith("0x") ? Convert.ToUInt32(a[2].Substring(2), 16) : uint.Parse(a[2]);
                    t.FakePart(SteamTransport.TestType, session, uint.Parse(a[3]), int.Parse(a[4]), int.Parse(a[5]), int.Parse(a[6]));
                    return State();
                }
                case "send":
                {
                    bool sent = t.Send(SteamTransport.TestType, new byte[int.Parse(arg)]);
                    var o = JObject.Parse(State());
                    o["sent"] = sent;
                    return o.ToString(Formatting.None);
                }
            }
            return Err("steamsim: unknown op " + op);
        }

        private static string State()
        {
            var t = T;
            string buttons = CoopMenu.Buttons();
            var (pumps, runners) = Plugin.CoopComponents();
            var o = new JObject
            {
                ["role"] = Plugin.Role.ToString(),
                ["useSteam"] = Plugin.UseSteam,
                ["sim"] = SteamTransport.Sim,
                ["scene"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                ["transport"] = Plugin.Net == null ? "none" : Plugin.Net.GetType().Name,
                ["connected"] = Plugin.Net?.Connected ?? false,
                ["connection"] = Plugin.Net?.Connection ?? 0,
                ["connError"] = CoopMenu.ConnectError,
                ["errorVisible"] = buttons.Split('|').Any(b => b.StartsWith("error:")),
                ["joinWaited"] = Math.Round(CoopMenu.JoinWaited, 1),
                ["timeout"] = CoopMenu.ConnectTimeout,
                ["pendingJoin"] = CoopMenu.PendingJoin ?? "",
                ["status"] = CoopMenu.Status,
                ["page"] = CoopMenu.PageOpen,
                ["buttons"] = buttons,
                ["pumps"] = pumps,
                ["runners"] = runners,
            };
            if (t != null)
            {
                o["kaFlags"] = t.LastKeepAliveFlags;
                o["kaAutoRestart"] = t.LastKeepAliveFlags >= 0 && (t.LastKeepAliveFlags & Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession) != 0;
                o["keepalives"] = t.KeepAlives;
                o["kaLogs"] = t.KeepAliveLogs;
                o["simCloses"] = t.SimCloses;
                o["failures"] = t.PeerFailures;
                o["lastFailure"] = t.LastFailure;
                o["peer"] = t.PeerId.ToString();
                o["session"] = t.Session.ToString("x8");
                o["peerSession"] = t.PeerSession.ToString("x8");
                o["partial"] = t.PartialCount;
                o["outbox"] = t.OutboxCount;
                o["outboxCleared"] = t.OutboxCleared;
                o["assembled"] = t.Assembled;
                o["lastAssembledLen"] = t.LastAssembledLen;
                o["partsDropped"] = t.PartsDropped;
                o["peerProtocol"] = t.PeerProtocol;
                o["protocolMismatch"] = t.ProtocolMismatch;
                o["startFailures"] = t.StartFailures;
                o["started"] = t.Started;
            }
            o["protocol"] = (int)SteamTransport.Protocol;
            o["steamBlocked"] = CoopMenu.SteamBlocked;
            o["emptyPointers"] = SteamTransport.EmptyPointers;
            o["loopback"] = SteamNative.LastVerdict.ToString();
            o["nativeState"] = SteamNative.State;
            return Ok(o);
        }

        /// <summary>z14z S7: what the guest does with "save" messages; nothing is written (Accept only checks).</summary>
        private static string JoinCheck()
        {
            string b64 = Convert.ToBase64String(new byte[] { 1, 2, 3 });
            JObject Msg(params (string name, string data)[] files)
            {
                var f = new JObject();
                foreach (var x in files) f[x.name] = x.data;
                return new JObject { ["t"] = "save", ["name"] = "other_name", ["files"] = f };
            }
            var cases = new (string what, JObject msg, bool want)[]
            {
                ("good", Msg((Join.Files[0], b64), (Join.Files[1], b64)), true),
                ("bad name", Msg((Join.Files[0], b64), (Join.Files[1], b64), ("..\\evil.dat", b64)), false),
                ("folder", Msg(("sub\\" + Join.Files[0], b64), (Join.Files[1], b64)), false),
                ("missing", Msg((Join.Files[0], b64)), false),
                ("bad data", Msg((Join.Files[0], "%%%"), (Join.Files[1], b64)), false),
                ("no files", new JObject { ["t"] = "save", ["name"] = Join.SaveName }, false),
            };
            var o = new JObject();
            bool all = true;
            foreach (var c in cases)
            {
                bool got = Join.Accept(c.msg, out string why) != null;
                all &= got == c.want;
                o[c.what] = new JObject { ["accepted"] = got, ["want"] = c.want, ["why"] = why ?? "" };
            }
            o["allAsExpected"] = all;
            o["loadName"] = Join.SaveName;
            return Ok(o);
        }
    }
}
