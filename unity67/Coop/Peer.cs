using System;
using System.Linq;
using System.Text;
using DinaoCoop.Json;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.5 W1/W2 (owner playtest 0.4.3): the host sees who joined, the guest sees whose game it is, and the host can
    /// remove the guest. Both sides send their Steam name once per connection ("who"); the name is data from the other
    /// PC: control characters and rich-text brackets go, at most 32 characters. Before the first "who" (or from a
    /// 0.4.4 partner) the Steam friend name of the peer is used.
    /// </summary>
    internal static class Peer
    {
        private static string _name = "";
        private static int _sentOn = -1;
        private static int _logs;
        /// <summary>Guest: the host removed it; handled on the main thread (Plugin.Update).</summary>
        public static volatile bool KickPending;

        public static string Clean(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder();
            foreach (char c in raw)
            {
                if (char.IsControl(c) || c == '<' || c == '>') continue;
                sb.Append(c);
                if (sb.Length >= 32) break;
            }
            if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1])) sb.Length--; // no half emoji at the cut
            return sb.ToString().Trim();
        }

        /// <summary>The other player's name, "" while unknown.</summary>
        public static string Name
        {
            get
            {
                if (_name != "") return _name;
                try
                {
                    if (Plugin.Net is SteamTransport st && !SteamTransport.Sim && st.PeerId != 0)
                        return Clean(Steamworks.SteamFriends.GetFriendPersonaName(new Steamworks.CSteamID(st.PeerId)));
                }
                catch (Exception) { }
                return "";
            }
        }

        public static void Received(JObject msg)
        {
            string n = Clean((string)msg["n"]);
            if (n == _name) return;
            _name = n;
            if (_logs++ < 10) Plugin.Write($"partner name received ({n.Length} characters)");
        }

        /// <summary>Main thread, every frame: send my name once per connection.</summary>
        public static void Tick()
        {
            var net = Plugin.Net;
            if (Plugin.Role == Role.Off || net == null || !net.Connected) return;
            if (_sentOn == net.Connection) return;
            _sentOn = net.Connection;
            net.Send(Replay.Line(new JObject { ["t"] = "who", ["n"] = Clean(PartnerView.MyName()) }));
        }

        /// <summary>Plugin.StopCoop.</summary>
        public static void Reset() { _name = ""; _sentOn = -1; }

        // ---- kick

        /// <summary>Host: remove the guest. It gets "kick", the session closes, and the same Steam account cannot come
        /// back until hosting stops (SteamTransport.Kick).</summary>
        public static string Kick()
        {
            var net = Plugin.Net;
            if (Plugin.Role != Role.Host || net == null || !net.Connected) return "no guest";
            string who = Name;
            net.Send(Replay.Line(new JObject { ["t"] = "kick" }));
            HostSnapshotSystem.GuestReady = false;
            Join.GuestLeft = true;
            Join.HostRequested = false;
            _kickAt = Time.realtimeSinceStartup + 0.5f; // the message leaves first
            _name = "";
            CoopMenu.Status = Txt.KickedGuest.F(who == "" ? Txt.Guest.S : who);
            Plugin.Write("host removes the guest");
            return "ok";
        }

        private static float _kickAt = -1f;

        /// <summary>Main thread, every frame.</summary>
        public static void KickTick()
        {
            StopTick(); // 0.4.6: stop hosting (same main-thread slot)
            if (_kickAt > 0f && Time.realtimeSinceStartup >= _kickAt)
            {
                _kickAt = -1f;
                try { Plugin.Net?.Kick(); } catch (Exception ex) { Plugin.Write("kick: " + ex.Message); }
            }
            if (!KickPending) return;
            KickPending = false;
            if (Plugin.Role != Role.Guest) return;
            Plugin.StopCoop("the host removed this player");
            CoopMenu.Status = Txt.Kicked.S;
            CoopMenu.Notice(Txt.Kicked.S, 10f);
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameWorld") return;
            var mm = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
            try { mm?.QuitToMenu(); Plugin.Write("kicked: guest goes to its main menu"); }
            catch (Exception ex) { Plugin.Write("kicked: quit failed: " + (ex.InnerException ?? ex).Message); }
        }

        // ---- 0.4.6 (worker ui): stop hosting

        /// <summary>Guest: the host stopped hosting; handled on the main thread (StopTick).</summary>
        public static volatile bool StopPending;
        /// <summary>Host: the loading-screen count of the game in which hosting stopped (-1: not stopped). While the
        /// same game runs, the in-game co-op box offers HOST AGAIN.</summary>
        public static int StoppedGen = -1;
        /// <summary>Test: how many host stops ran to the end, and how many had to drop a guest selection after the cap.</summary>
        public static int Stops, StopsForced;
        private static float _stopAt = -1f, _stopCap = -1f;
        private static bool _lastHostSteam;
        private static bool _menuNotice;

        /// <summary>Host: end the session. The guest gets "stophost" (notice, back to its menu); the transport closes a
        /// moment later, once no guest command still holds the host's selection. The host plays on alone.</summary>
        public static string StopHosting()
        {
            if (Plugin.Role != Role.Host) return "not host";
            if (_stopAt > 0f) return "already stopping";
            var net = Plugin.Net;
            bool connected = net != null && net.Connected;
            if (connected && Features.On("stophostmsg")) net.Send(Replay.Line(new JObject { ["t"] = "stophost" }));
            HostSnapshotSystem.GuestReady = false;
            Join.GuestLeft = true;
            Join.HostRequested = false;
            float now = Time.realtimeSinceStartup;
            // the message leaves first (as with kick); without a guest at once
            _stopAt = connected && Features.On("stophostclean") ? now + 0.5f : now;
            _stopCap = now + 3.5f;
            _lastHostSteam = Plugin.UseSteam;
            Plugin.Write($"host stops hosting (guest connected {connected})");
            return "ok";
        }

        /// <summary>Main thread, every frame (Runner.Update).</summary>
        public static void StopTick()
        {
            if (_stopAt > 0f && Time.realtimeSinceStartup >= _stopAt) FinishStop();
            // the notice from the game runs out on the loading screen: show it again once the main menu is there
            if (_menuNotice && Plugin.Role == Role.Off && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu"
                && !UI.LoadingProgressBar.inProgress)
            {
                _menuNotice = false;
                CoopMenu.Notice(Txt.HostStoppedHosting.S, 10f);
                Plugin.Write("host stopped hosting: notice shown in the main menu");
            }
            if (!StopPending) return;
            StopPending = false;
            if (Plugin.Role != Role.Guest) return;
            Plugin.StopCoop("the host stopped hosting");
            CoopMenu.Status = Txt.HostStoppedHosting.S;
            CoopMenu.Notice(Txt.HostStoppedHosting.S, 10f);
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameWorld") return;
            _menuNotice = true;
            var mm = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
            try { mm?.QuitToMenu(); Plugin.Write("host stopped hosting: guest goes to its main menu"); }
            catch (Exception ex) { Plugin.Write("host stopped hosting: quit failed: " + (ex.InnerException ?? ex).Message); }
        }

        private static void FinishStop()
        {
            if (Plugin.Role != Role.Host) { _stopAt = -1f; return; }
            // a guest command still holds the host's selection: the restore system (needs role Host) gives it back first
            bool busy = Replay.Holding || Replay.SavedSelection != null;
            if (busy && Features.On("stophostclean") && Time.realtimeSinceStartup < _stopCap) return;
            _stopAt = -1f;
            int pending = Replay.Pending.Count;
            if (busy) StopsForced++;
            // whatever is left of the guest's input is dropped: the host's own mouse, keys and selection count again
            string dropped = busy || pending > 0 || Replay.GroundOverride != null || Replay.ShiftOverride ? Replay.ResetForWorld() : "nothing";
            Replay.GroundOverride = null;
            Replay.ShiftOverride = false;
            Plugin.Write($"host stop: guest input left over: {dropped}");
            Plugin.StopCoop("the host stopped hosting");
            Stops++;
            StoppedGen = ReplaySession.LoadGen;
            CoopMenu.Status = Txt.HostingStopped.S;
            CoopMenu.Notice(Txt.HostingStopped.S, 6f);
        }

        /// <summary>Host stopped in this game (the in-game box shows HOST AGAIN).</summary>
        public static bool StoppedHere => StoppedGen >= 0 && StoppedGen == ReplaySession.LoadGen && Plugin.Role == Role.Off;

        /// <summary>Host again after a stop: same transport as before (Steam or the test TCP).</summary>
        public static string HostAgain()
        {
            if (Plugin.Role != Role.Off) return "role " + Plugin.Role;
            StoppedGen = -1;
            Plugin.StartCoop(Role.Host, 0, _lastHostSteam);
            if (Plugin.Role != Role.Host) return "start failed";
            CoopMenu.Status = Txt.HostingAgain.S;
            CoopMenu.Notice(Txt.HostingAgain.S, 6f);
            Plugin.Write("host hosts again");
            return "ok";
        }
    }
}
