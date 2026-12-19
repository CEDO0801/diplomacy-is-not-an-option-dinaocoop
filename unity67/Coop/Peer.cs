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
    }
}
