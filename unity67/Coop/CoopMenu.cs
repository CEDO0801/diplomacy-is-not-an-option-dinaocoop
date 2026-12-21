using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Co-op buttons in the main menu (IMGUI overlay): host a game, or join a Steam friend who plays DINAO (or paste the
    /// host's co-op code = its SteamID). In the game a small status line shows the connection. The actions are also
    /// public static methods so the test driver can call them (bots cannot click IMGUI).
    /// </summary>
    internal class CoopMenu : MonoBehaviour
    {
        public CoopMenu(IntPtr p) : base(p) { } // IL2CPP: injected MonoBehaviour needs the IntPtr constructor
        public static string Status = "";
        /// <summary>0.4.5: the host refused this join (other mod version). The menu box and the join page show it
        /// instead of "Connected. Waiting for the host's game", until the next join or ABBRECHEN.</summary>
        internal static string Refused = "";
        // playtest 0.3.1: the game's warning box does not exist while the guest plays the start cutscene in its menu;
        // blocked-input hints are shown here then (top centre, a few seconds)
        private static string _notice = "";
        private static float _noticeUntil;
        public static void Notice(string text, float secs = 3f) { _notice = text; _noticeUntil = UnityEngine.Time.realtimeSinceStartup + secs; }
        private static bool _joinOpen;
        private static string _code = "";
        // 0.4.5 W3: the code is a Steam id (digits). A paste may carry more ("+coopjoin 7656...", a chat line):
        // the longest run of digits is the code. Typed text keeps digits only.
        private static string PasteCode(string value)
        {
            string best = "", run = "";
            foreach (char c in (value ?? "") + " ")
                if (c >= '0' && c <= '9') run += c;
                else { if (run.Length > best.Length) best = run; run = ""; }
            return best.Length > 20 ? best.Substring(0, 20) : best;
        }
        private static string CodeDigits(string value)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in value ?? "") if (c >= '0' && c <= '9' && sb.Length < 20) sb.Append(c);
            return sb.ToString();
        }
        internal const int CodeFieldId = 45;
        /// <summary>Test: the code field's text and focus.</summary>
        public static string CodeText => _code;
        public static bool CodeFocused => GuiCompat.FieldFocused(CodeFieldId);
        internal static Rect CodeRectGui;
        internal static int CodeRectFrame = -100;
        internal static string[] ParityEdit() => Plugin.TestMode
            ? GuiCompat.ParityTrial(PasteCode) : throw new InvalidOperationException();
        private static List<(ulong id, string name)> _friends = new List<(ulong, string)>();
        private static float _nextFriends;
        private GUIStyle _box, _button, _label, _title;

        // ---- actions (also used by the test driver through reflection)

        public static string Host()
        {
            if (Plugin.Role != Role.Off) return "already " + Plugin.Role;
            Plugin.StartCoop(Role.Host, 0, true);
            _joinOpen = false;
            return "ok";
        }

        public static string Join(string code)
        {
            if (Plugin.Role != Role.Off) return "already " + Plugin.Role;
            if (!ulong.TryParse(code.Trim(), out ulong id) || id < 0x0110000100000000UL) return "bad code";
            Plugin.StartCoop(Role.Guest, id, true);
            _joinOpen = false;
            return "ok";
        }

        public static string OpenJoin() { _joinOpen = true; return OpenPage(); }

        // ---- z14x S1 (REVIEW-STEAM): a Steam join that does not reach the host says so, and can be cancelled

        public static string HostUnreachable => Txt.HostUnreachable.S;

        // ---- z14z 8.3 / N2 (REVIEW-Z14X)
        public static string SteamBlockedText => Txt.SteamBlocked.S;
        /// <summary>Set when the layout self test or the loopback test failed (Plugin.BlockSteam); shown on the co-op page.</summary>
        public static string SteamBlocked = "";
        public static string OtherBuild => Txt.OtherBuild.S;
        internal static bool OtherBuildSeen => (Plugin.Net as SteamTransport)?.ProtocolMismatch == true;

        internal static void BlockSteam(string why)
        {
            SteamBlocked = SteamBlockedText;
            Notice(SteamBlockedText, 8f);
        }
        /// <summary>Shown instead of "Verbinde mit dem Host ..." while the guest has not reached the host after
        /// <see cref="ConnectTimeout"/> s in the main menu, or Steam reported the session to the host as failed.</summary>
        public static string ConnectError = "";
        /// <summary>Seconds in the main menu without a connection before <see cref="HostUnreachable"/> (tests set it lower).</summary>
        internal static float ConnectTimeout = 20f;
        private static float _joinStartedAt = -1f;
        private static int _failSeen;
        private static Transport _watchNet;
        /// <summary>z14x S4: a Steam join request that came during a mission; it starts when the main menu is reached.</summary>
        private static string _pendingJoin;
        internal static string PendingJoin => _pendingJoin;
        internal static float JoinWaited => _joinStartedAt < 0 ? -1f : Time.realtimeSinceStartup - _joinStartedAt;

        private static bool InMenu() =>
            UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu" && !UI.LoadingProgressBar.inProgress;

        /// <summary>ABBRECHEN on the join page: stop the join, back to the idle menu; a new join works right after.</summary>
        public static string Abort()
        {
            if (Plugin.Role != Role.Guest) return "not joining";
            Plugin.StopCoop("ABBRECHEN on the join page");
            Status = Txt.JoinCancelled.S;
            return "ok";
        }

        /// <summary>Plugin.StopCoop: forget the old join's texts and timer.</summary>
        internal static void ResetGuestState()
        {
            Status = "";
            Refused = "";
            ConnectError = "";
            _joinStartedAt = -1f;
            _watchNet = null;
        }

        /// <summary>Every frame: a Steam guest that has never been connected gets <see cref="HostUnreachable"/> after the
        /// timeout (counted from the first frame in the main menu, so a long game start does not count) or at once on a
        /// SessionFailed for the host. The transport keeps trying; the text goes away when the host answers.</summary>
        private static void GuestWatch()
        {
            var net = Plugin.Net;
            if (!ReferenceEquals(net, _watchNet))
            {
                _watchNet = net;
                _joinStartedAt = -1f;
                _failSeen = (net as SteamTransport)?.PeerFailures ?? 0;
                ConnectError = "";
            }
            if (Plugin.Role != Role.Guest || !Plugin.UseSteam || !(net is SteamTransport st)) return;
            if (net.Connected || net.Connection > 0)
            {
                if (ConnectError != "") { ConnectError = ""; Plugin.Write("join: the host answers now"); }
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (_joinStartedAt < 0) { if (!InMenu()) return; _joinStartedAt = now; }
            bool failed = st.PeerFailures > _failSeen;
            if (ConnectError == "" && (failed || now - _joinStartedAt >= ConnectTimeout))
            {
                ConnectError = HostUnreachable;
                Plugin.Write($"join: host {Plugin.SteamHostId} not reachable ({(failed ? "session failed " + st.LastFailure : $"no answer for {ConnectTimeout:F0} s")}); still trying, ABBRECHEN ends it");
            }
        }

        /// <summary>z14x S4: the stored join request starts once the main menu is there (not during its loading screen).</summary>
        private static void PendingJoinTick()
        {
            if (_pendingJoin == null || !InMenu()) return;
            string code = _pendingJoin;
            _pendingJoin = null;
            if (Plugin.Role != Role.Off) { Plugin.Write($"steam join request for host {code} dropped: co-op is already {Plugin.Role}"); return; }
            Status = "";
            string r = Join(code);
            Plugin.Write($"steam join request for host {code}: main menu reached, join {r}");
            if (r == "ok") OpenJoin(); // the join page shows the progress and ABBRECHEN
        }

        /// <summary>"id name;..." of Steam friends that are in this game right now.</summary>
        public static string Friends()
        {
            RefreshFriends(true);
            var parts = new List<string>();
            foreach (var f in _friends) parts.Add($"{f.id} {f.name}");
            return string.Join(";", parts);
        }

        // ---- Steam "Join game" / invites

        public const string ConnectPrefix = "+coopjoin ";
        private static Callback<GameRichPresenceJoinRequested_t> _onJoinRequest;
        private static bool _joinCallbackTried;
        private static bool _invitesOpen;
        private static string _presence = "";

        /// <summary>Host: friends see "Join game" in the Steam friends list while a place is free.</summary>
        private static void UpdatePresence()
        {
            string want = Plugin.Role == Role.Host && !(Plugin.Net?.Connected ?? false) ? ConnectPrefix + MyCode() : "";
            // z14x: a simulated host (steamsim test) never tells real Steam friends that it can be joined
            if (SteamTransport.Sim) want = "";
            if (want == _presence) return;
            // z14w (series87 fr01): no Steam API in this process (test copy, Steam not started): nothing to publish, no
            // caught "Steamworks is not initialized" error on every host state change; retried on the next call
            try { if (!CallbackDispatcher.IsInitialized) return; } catch (Exception) { return; }
            _presence = want;
            try
            {
                if (want == "") SteamFriends.SetRichPresence("connect", null);
                else SteamFriends.SetRichPresence("connect", want);
                Plugin.Write(want == "" ? "steam presence: join closed" : "steam presence: friends can join");
            }
            catch (Exception ex) { Guard.Report("CoopMenu.Presence", ex); }
        }

        /// <summary>A friend clicked "Join game" or accepted an invite (game already running), or Steam started the game
        /// with the connect string. Returns "ok" or why not.</summary>
        public static string JoinRequest(string connect)
        {
            connect = (connect ?? "").Trim();
            int at = connect.IndexOf(ConnectPrefix.Trim(), StringComparison.OrdinalIgnoreCase);
            if (at < 0) return "not a co-op join";
            string code = connect.Substring(at + ConnectPrefix.Trim().Length).Trim().Split(' ')[0];
            Plugin.Write($"steam join request for host {code}");
            if (!ulong.TryParse(code, out ulong id) || id < 0x0110000100000000UL) return "bad code";
            if (Plugin.Role != Role.Off) return "already " + Plugin.Role;
            if (!InMenu())
            {
                // z14x S4: during a mission (or a loading screen) a join would load the host's save over the running game:
                // only remember it; PendingJoinTick starts it in the main menu
                _pendingJoin = code;
                Status = Txt.GoToMenuToJoin.S;
                Notice(Txt.JoinQueued.S, 8f);
                Plugin.Write($"steam join request for host {code} stored: starts in the main menu");
                return "pending";
            }
            _pendingJoin = null;
            return Join(code);
        }

        public static string Invite(string friendId)
        {
            if (Plugin.Role != Role.Host || !ulong.TryParse(friendId, out ulong id)) return "not host / bad id";
            bool sent = SteamFriends.InviteUserToGame(new CSteamID(id), ConnectPrefix + MyCode());
            Plugin.Write($"steam invite to a friend: {(sent ? "sent" : "failed")}");
            return sent ? "ok" : "failed";
        }

        /// <summary>A friend's "connect" rich presence (test check of what the Steam friends list offers).</summary>
        public static string Presence(string friendId)
        {
            if (!ulong.TryParse(friendId, out ulong id)) return "";
            SteamFriends.RequestFriendRichPresence(new CSteamID(id));
            return SteamFriends.GetFriendRichPresence(new CSteamID(id), "connect");
        }

        private static List<(ulong id, string name)> OnlineFriends()
        {
            var list = new List<(ulong, string)>();
            int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < n; i++)
            {
                var f = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (SteamFriends.GetFriendPersonaState(f) != EPersonaState.k_EPersonaStateOffline)
                    list.Add((f.m_SteamID, SteamFriends.GetFriendPersonaName(f)));
            }
            return list;
        }

        private void Update()
        {
            try
            {
                if (!_joinCallbackTried && SteamAPI.IsSteamRunning())
                {
                    // 0.4.0: tried once only. In the interop GameRichPresenceJoinRequested_t is not blittable
                    // (m_rgchConnect), Il2CppInterop builds no delegate for it and Create threw every frame (first game
                    // start, build m1b). Without it, a join while the game already runs does not arrive; the join way of
                    // 0.4.0 is the command line +coopjoin (Plugin.ParseArgs).
                    _joinCallbackTried = true;
                    try
                    {
                        // the interop DispatchDelegate converts implicitly from System.Action<T>, not from a lambda
                        _onJoinRequest = Callback<GameRichPresenceJoinRequested_t>.Create((Action<GameRichPresenceJoinRequested_t>)(r => JoinRequest(r.m_rgchConnect)));
                        Plugin.Write("steam: listening for join requests");
                    }
                    catch (Exception ex) { Plugin.Write($"co-op menu: steam join-request callback off: {ex.Message}"); }
                }
                UpdatePresence();
                PendingJoinTick();
                GuestWatch();
            }
            catch (Exception ex) { Guard.Report("CoopMenu.Update", ex); }
            try { ModUpdate.Tick(); }
            catch (Exception ex) { Guard.Report("ModUpdate.Tick", ex); }
        }

        private void OnApplicationQuit()
        {
            try { SteamFriends.SetRichPresence("connect", null); } catch { }
        }

        public static string State() => $"role={Plugin.Role} connected={Plugin.Net?.Connected ?? false} page={PageOpen} menublock={_blocked != null} status={Status}";

        public static string MyCode()
        {
            try { return SteamUser.GetSteamID().m_SteamID.ToString(); } catch { return ""; }
        }

        /// <summary>Test only (TestApiSteam "steamsim friends"): a fixed friend list instead of Steam's.</summary>
        internal static List<(ulong id, string name, bool hosts)> TestFriends;

        private static void RefreshFriends(bool now = false)
        {
            if (Plugin.TestMode && TestFriends != null)
            {
                var tl = new List<(ulong, string)>();
                var th = new Dictionary<ulong, string>();
                foreach (var f in TestFriends) { tl.Add((f.id, f.name)); if (f.hosts) th[f.id] = ConnectPrefix + f.id; }
                _friends = tl;
                _hosting = th;
                return;
            }
            if (!now && Time.realtimeSinceStartup < _nextFriends) return;
            _nextFriends = Time.realtimeSinceStartup + 2f;
            var list = new List<(ulong, string)>();
            var hosting = new Dictionary<ulong, string>();
            try
            {
                var app = SteamUtils.GetAppID();
                int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
                for (int i = 0; i < n; i++)
                {
                    var f = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                    if (SteamFriends.GetFriendGamePlayed(f, out FriendGameInfo_t info) && info.m_gameID.AppID() == app)
                    {
                        list.Add((f.m_SteamID, SteamFriends.GetFriendPersonaName(f)));
                        SteamFriends.RequestFriendRichPresence(f);
                        string c = SteamFriends.GetFriendRichPresence(f, "connect") ?? "";
                        if (c.Contains(ConnectPrefix.Trim())) hosting[f.m_SteamID] = c;
                    }
                }
            }
            catch (Exception ex) { Guard.Report("CoopMenu.Friends", ex); }
            _friends = list;
            _hosting = hosting;
        }

        // ---- drawing: a full co-op page in the game's look (owner 2026-12-09, after another mod's lobby page)

        public static bool PageOpen;
        /// <summary>Frame in which Esc closed the co-op page (0.4.1 #19); the game's Esc must not act on the same press.</summary>
        public static int EscFrame = -10;
        private static string _press;                 // test hook: the next button with this label counts as clicked
        private static string _buttons = "";          // labels drawn in the last repaint (test check)
        private static readonly List<string> Drawn = new List<string>();
        private static UnityEngine.EventSystems.EventSystem _blocked;
        private static Font _font;
        private static Dictionary<ulong, string> _hosting = new Dictionary<ulong, string>();
        private Vector2 _scrollJoin, _scrollInvite;
        private GUIStyle _big, _small, _row, _text, _head, _panel, _field, _dim, _tag, _name;
        private Texture2D _cream, _listBg, _panelBg, _rowBg, _fieldBg;

        public static string OpenPage() { PageOpen = true; _nextFriends = 0; Plugin.Write("co-op page opened"); return "ok"; }
        public static string ClosePage() { PageOpen = false; Plugin.Write("co-op page closed"); return "ok"; }
        public static string Press(string label) { _press = label.Trim().ToUpperInvariant(); return "ok"; }
        public static string Buttons() => _buttons;
        public static string TrafficReport(string arg) => Traffic.Report(arg.Trim() == "reset");

        // 0.4.5 W3: HideAndDontSave, else a scene change unloads the textures that were not drawn yet (the code field's
        // background and focus frame were destroyed and drew nothing, 0.4.5 dll6 diagnostic run)
        private static Texture2D Tex(Color c) { var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave }; t.SetPixel(0, 0, c); t.Apply(); return t; }

        /// <summary>The game's own serif font if one is loaded (logged once), else Unity's default.</summary>
        private static Font GameFont()
        {
            if (_font != null) return _font;
            var all = new List<Font>(Resources.FindObjectsOfTypeAll<Font>());
            var names = new List<string>();
            foreach (var f in all) names.Add(f.name);
            // the game's menus use TextMeshPro; their font assets may still carry the source font file
            try
            {
                // 0.4.0: typed through the TMP interop (reflection on System.Type does not reach IL2CPP objects)
                foreach (var o in Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>())
                {
                    var src = o.sourceFontFile;
                    names.Add("tmp:" + o.name + (src != null ? "=" + src.name : ""));
                    if (src != null && !all.Contains(src)) all.Insert(0, src);
                }
            }
            catch (Exception ex) { names.Add("tmp lookup failed: " + ex.GetType().Name); }
            string[] like = { "Garamond", "Serif", "Cinzel", "Alegreya", "Cormorant", "Spectral", "Trajan", "Book" };
            foreach (var w in like)
                foreach (var f in all)
                    if (_font == null && f.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) _font = f;
            if (_font == null)
            {
                // the game's EB Garamond is a TextMeshPro asset without its source file: take a close Windows serif font
                var os = new HashSet<string>(GuiCompat.OSFontNames());
                foreach (var n in new[] { "EB Garamond", "Garamond", "Georgia", "Constantia", "Cambria", "Times New Roman" })
                    if (_font == null && os.Contains(n)) _font = GuiCompat.DynamicFontFromOS(n, 24);
            }
            Plugin.Write($"co-op page font: {(_font != null ? _font.name : "default")} (loaded: {string.Join(", ", names)})");
            if (_font == null) _font = GUI.skin.font;
            return _font;
        }

        private float _scale = -1;
        private void Styles()
        {
            float s = Mathf.Clamp(Screen.height / 1080f, 0.6f, 2f);
            // a destroyed texture (Unity-null) also rebuilds everything
            if (_box != null && Mathf.Approximately(s, _scale) && _btnN != null && _btnH != null && _btnA != null && _fieldBg != null
                && _listBg != null && _rowBg != null && _panelBg != null && _cream != null && _nBg != null && _nGold != null) return;
            _scale = s;
            var font = GameFont();
            var cream = new Color(0.96f, 0.91f, 0.82f);
            _btnN = Tex(new Color(0.70f, 0.48f, 0.27f, 1f)); _btnH = Tex(new Color(0.80f, 0.56f, 0.32f, 1f)); _btnA = Tex(new Color(0.58f, 0.39f, 0.21f, 1f));
            _panelBg = Tex(new Color(0.16f, 0.13f, 0.11f, 0.96f)); _rowBg = Tex(new Color(0.24f, 0.21f, 0.19f, 0.97f));
            _fieldBg = Tex(new Color(0.07f, 0.055f, 0.045f, 1f));
            // 0.4.0: GUIStyle setters, the copy constructor, hover/active/focused and GUIStyleState.background are not in
            // the IL2CPP interop; GuiCompat does them through icalls. All styles are built here once (also the variants
            // that 0.3.x made new in every OnGUI pass).
            _box = GuiCompat.Copy(GUI.skin.box);
            GuiCompat.SetPadding(_box, 12, 12, 10, 10);
            GuiCompat.SetBackground(_box.normal, Tex(new Color(0.08f, 0.06f, 0.05f, 0.92f)));
            _button = GuiCompat.Make(GUI.skin.button, fontSize: 16, fixedHeight: 34);
            _label = GuiCompat.Make(GUI.skin.label, fontSize: 15, wordWrap: true);
            _title = GuiCompat.Make(GUI.skin.label, fontSize: 18, fontStyle: FontStyle.Bold);
            _big = GuiCompat.Make(GUI.skin.button, fontSize: (int)(30 * s), font: font, alignment: TextAnchor.MiddleCenter);
            foreach (int slot in new[] { GuiCompat.Normal, GuiCompat.Hover, GuiCompat.Active, GuiCompat.Focused })
                GuiCompat.SetState(_big, slot, null, slot == GuiCompat.Focused ? (Color?)null : cream);
            _small = GuiCompat.Make(_big, fontSize: (int)(19 * s));
            _text = GuiCompat.Make(GUI.skin.label, fontSize: (int)(22 * s), font: font, wordWrap: true, alignment: TextAnchor.UpperCenter, textColor: cream);
            _head = GuiCompat.Make(_text, fontSize: (int)(30 * s), alignment: TextAnchor.MiddleLeft, wordWrap: false);
            _name = GuiCompat.Make(_text, fontSize: (int)(21 * s), alignment: TextAnchor.MiddleLeft, wordWrap: false, clipping: TextClipping.Clip);
            _dim = GuiCompat.Make(_name, fontSize: (int)(18 * s), textColor: new Color(0.75f, 0.70f, 0.62f));
            _tag = GuiCompat.Make(_name, textColor: new Color(0.93f, 0.72f, 0.35f));
            _field = GuiCompat.Make(GUI.skin.textField, fontSize: (int)(22 * s), font: font, alignment: TextAnchor.MiddleCenter);
            foreach (int slot in new[] { GuiCompat.Normal, GuiCompat.Focused, GuiCompat.Hover })
                GuiCompat.SetState(_field, slot, null, cream);
            // the variants 0.3.x built per frame
            _dimRightSmall = GuiCompat.Make(_dim, alignment: TextAnchor.MiddleRight, fontSize: (int)(15 * s));
            _dimCenter = GuiCompat.Make(_dim, alignment: TextAnchor.MiddleCenter);
            _nameWrap = GuiCompat.Make(_name, wordWrap: true, fontSize: (int)(18 * s));
            _headRight = GuiCompat.Make(_head, alignment: TextAnchor.MiddleRight);
            _headCenter = GuiCompat.Make(_head, alignment: TextAnchor.MiddleCenter);
            _head26 = GuiCompat.Make(_head, fontSize: (int)(26 * s));
            _dimLeft = GuiCompat.Make(_dim, alignment: TextAnchor.MiddleLeft);
            _dimRight = GuiCompat.Make(_dim, alignment: TextAnchor.MiddleRight);
            _dimWrap = GuiCompat.Make(_dim, wordWrap: true);
            _nameLeft = GuiCompat.Make(_name, alignment: TextAnchor.MiddleLeft);
            _nameCopy = GuiCompat.Make(_name);
            _textGreen = GuiCompat.Make(_text, textColor: new Color(0.5f, 0.9f, 0.45f));
            _textGold = GuiCompat.Make(_text, textColor: new Color(0.95f, 0.8f, 0.4f));
            _updGold = GuiCompat.Make(_textGold, alignment: TextAnchor.MiddleCenter, wordWrap: true);
            _updText = GuiCompat.Make(_text, alignment: TextAnchor.MiddleRight, wordWrap: true);
            _updGoldSmall = GuiCompat.Make(_textGold, fontSize: (int)(17 * s), alignment: TextAnchor.UpperRight, wordWrap: true);
            _cream = Tex(new Color(0f, 0f, 0f, 0.80f));
            _nBg = Tex(new Color(0.1f, 0.08f, 0.06f, 0.92f));
            _nGold = Tex(new Color(0.95f, 0.8f, 0.45f, 1f));
            _nHead = GuiCompat.Make(GUI.skin.label, fontSize: (int)(18 * s), font: font, fontStyle: FontStyle.Bold, alignment: TextAnchor.MiddleCenter, textColor: new Color(0.95f, 0.8f, 0.45f));
            _nText = GuiCompat.Make(GUI.skin.label, fontSize: (int)(30 * s), font: font, alignment: TextAnchor.MiddleCenter, wordWrap: false, textColor: cream);
            _listBg = Tex(new Color(0.10f, 0.08f, 0.07f, 0.9f));
        }
        private GUIStyle _updGold, _updText, _updGoldSmall;
        private GUIStyle _dimCenter, _dimRightSmall, _nameWrap, _headRight, _headCenter, _head26, _dimLeft, _dimRight, _dimWrap, _nameLeft, _nameCopy, _textGreen, _textGold;

        /// <summary>A button that the test driver can also press by its label.</summary>
        private static Texture2D _btnN, _btnH, _btnA;
        /// <summary>0.4.4: a table button shows the text in the game's language; the test driver can press it by its
        /// German or its English label.</summary>
        private static readonly List<string> DrawnOther = new List<string>();
        private static bool Btn(Rect r, L label, GUIStyle st)
        {
            string shown = label.S, other = shown == label.De ? label.En : label.De;
            if (Event.current.type == EventType.Repaint) DrawnOther.Add(other.ToUpperInvariant());
            if (_press != null && _press == other.ToUpperInvariant()) _press = shown.ToUpperInvariant();
            return Btn(r, shown, st);
        }

        private static bool Btn(Rect r, string label, GUIStyle st)
        {
            if (Event.current.type == EventType.Repaint)
            {
                Drawn.Add(label);
                bool over = r.Contains(Event.current.mousePosition);
                GuiCompat.DrawTex(r, over && Inp.GetMouseButton(0) ? _btnA : over ? _btnH : _btnN);
            }
            bool hit = GuiCompat.Button(r, label, st);
            if (_press != null && _press == label.ToUpperInvariant() && Event.current.type == EventType.Repaint)
            {
                _press = null; hit = true;
                Plugin.Write($"co-op page: test press \"{label}\"");
            }
            return hit;
        }

        private void OnGUI()
        {
            try { Draw(); }
            catch (Exception ex) { Guard.Report("CoopMenu", ex); }
        }

        private void Draw()
        {
            Styles();
            if (Event.current.type == EventType.Repaint) { Drawn.Clear(); DrawnOther.Clear(); }
            string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            bool menu = scene == "MainMenu" && !UI.LoadingProgressBar.inProgress;
            if (!menu && PageOpen) PageOpen = false;
            // the game's Esc (MainMenu.OnCancel = UI cancel through the EventSystem) must not act on the press that closed
            // the page: keep the EventSystem off for that frame and the next one (0.4.1 #19)
            // 0.4.6 ui: in the game's pause menu the host gets a small co-op box (stop hosting / host again); while the
            // mouse is over it the game's buttons under it do not take the click
            bool gameBox = !menu && GameBoxWanted(scene);
            if (!gameBox) _gameBox = Rect.zero;
            BlockGameMenu(menu && (PageOpen || UnityEngine.Time.frameCount <= EscFrame + 1) || gameBox && _gameBox.Contains(Event.current.mousePosition));
            if (menu && PageOpen) DrawPage();
            else if (menu) DrawMenu();
            else if (Plugin.Role != Role.Off) DrawStatusLine();
            if (gameBox) DrawGameBox();
            if (_notice != "" && UnityEngine.Time.realtimeSinceStartup < _noticeUntil) DrawNotice();
            if (Event.current.type == EventType.Repaint) { _buttons = string.Join("|", Drawn); if (_press != null && !Drawn.Exists(d => d.ToUpperInvariant() == _press) && !DrawnOther.Contains(_press)) { Plugin.Write($"co-op page: no button \"{_press}\""); _press = null; } }
        }

        // playtest 0.3.9 #3: the old one-line hint was too small. Now a box in the look of the F10 list: dark brown,
        // thin gold frame, gold "Co-op" title, the text large in the game's serif font; it fades out at the end.
        private GUIStyle _nHead, _nText;
        private Texture2D _nBg, _nGold;
        private void DrawNotice()
        {
            float s = _scale;
            var content = new GUIContent(_notice);
            float w = Mathf.Max(GuiCompat.CalcSize(_nText, content).x + 64 * s, 440 * s), h = 100 * s, b = Mathf.Max(2f, 2 * s);
            var r = new Rect(Mathf.Round(Screen.width / 2f - w / 2f), Mathf.Round(44 * s), Mathf.Round(w), Mathf.Round(h));
            float left = _noticeUntil - UnityEngine.Time.realtimeSinceStartup;
            var old = GUI.color;
            GUI.color = new Color(1, 1, 1, Mathf.Clamp01(left / 0.4f));
            GuiCompat.DrawTex(new Rect(r.x + 4 * s, r.y + 5 * s, r.width, r.height), _cream); // soft shadow
            GuiCompat.DrawTex(r, _nBg);
            GuiCompat.DrawTex(new Rect(r.x, r.y, r.width, b), _nGold);
            GuiCompat.DrawTex(new Rect(r.x, r.yMax - b, r.width, b), _nGold);
            GuiCompat.DrawTex(new Rect(r.x, r.y, b, r.height), _nGold);
            GuiCompat.DrawTex(new Rect(r.xMax - b, r.y, b, r.height), _nGold);
            GUI.Label(new Rect(r.x, r.y + 4 * s, r.width, 26 * s), Txt.CoopTitle.S, _nHead);
            GuiCompat.DrawTex(new Rect(r.center.x - 50 * s, r.y + 38 * s, 100 * s, Mathf.Max(1f, s)), _nGold);
            GUI.Label(new Rect(r.x + 16 * s, r.y + 44 * s, r.width - 32 * s, 50 * s), content, _nText);
            GUI.color = old;
            Drawn.Add("notice:" + _notice);
        }

        /// <summary>While the page is open the game's own menu buttons under it must not take the clicks.</summary>
        private static void BlockGameMenu(bool block)
        {
            if (block && _blocked == null && UnityEngine.EventSystems.EventSystem.current != null)
            {
                _blocked = UnityEngine.EventSystems.EventSystem.current;
                _blocked.enabled = false;
            }
            else if (!block && _blocked != null)
            {
                if (_blocked) _blocked.enabled = true;
                _blocked = null;
            }
        }

        /// <summary>Main menu, page closed: one small entry on the right (where the co-op box always was).</summary>
        private void DrawMenu()
        {
            float s = _scale, w = 340 * s, x = Screen.width - w - 24, y = Screen.height * 0.36f;
            float h = Plugin.Role == Role.Off ? 64 * s : 120 * s;
            string line = Plugin.Role == Role.Off ? "" : MenuLine();
            // 0.4.5: a long line (refusal, other build, connect error) gets more rows instead of being cut off
            float extra = Plugin.Role == Role.Off ? 0f : Mathf.Max(0f, MenuLineRows(line, w - 24 * s) - 2) * 27 * s;
            h += extra;
            GuiCompat.DrawTex(new Rect(x, y, w, h), _panelBg);
            GUI.Label(new Rect(x, y + h + 4 * s, w, 24 * s), "Co-op " + Plugin.Label, _dimRightSmall);
            Drawn.Add("version:" + Plugin.Label);
            DrawMenuUpdateLine(x, y + h + (Plugin.Role == Role.Off && SteamBlocked != "" ? 80 : 28) * s, w, s);
            if (Plugin.Role == Role.Off)
            {
                if (Btn(new Rect(x + 10 * s, y + 10 * s, w - 20 * s, 44 * s), Txt.CoopButton, _small)) OpenPage();
                if (SteamBlocked != "")
                {
                    GUI.Label(new Rect(x, y + h + 28 * s, w, 50 * s), Txt.Now(SteamBlocked), _textGold);
                    Drawn.Add("error:" + Txt.Now(SteamBlocked));
                }
                return;
            }
            bool other = Plugin.Net.Connected && OtherBuildSeen;
            bool refused = Plugin.Role == Role.Guest && Refused != "";
            if (Plugin.Role == Role.Guest && !Plugin.Net.Connected && ConnectError != "") Drawn.Add("error:" + Txt.Now(ConnectError));
            if (other) Drawn.Add("error:" + OtherBuild);
            if (refused) Drawn.Add("error:" + line);
            if (extra > 0f) Drawn.Add("menubox-rows:" + (2 + Mathf.RoundToInt(extra / (27 * s))));
            GUI.Label(new Rect(x + 12 * s, y + 8 * s, w - 24 * s, 54 * s + extra), line, _nameWrap);
            if (Btn(new Rect(x + 10 * s, y + 66 * s + extra, w - 20 * s, 44 * s), Txt.CoopPageButton, _small)) OpenPage();
        }

        /// <summary>0.4.8: one gold line under the main-menu box when the game is another version or a new mod is out.</summary>
        private void DrawMenuUpdateLine(float x, float y, float w, float s)
        {
            string line = ModUpdate.GameChanged ? Txt.UpdGameChanged.F(ModUpdate.TestedBuild, BuildText())
                : ModUpdate.St == ModUpdate.State.Available || ModUpdate.St == ModUpdate.State.Ready ? Txt.UpdAvailableMenu.F(ModUpdate.Latest) : "";
            if (line == "") return;
            GUI.Label(new Rect(x, y, w, 90 * s), line, _updGoldSmall);
            if (Event.current.type == EventType.Repaint) Drawn.Add("updmenu:" + line);
        }

        private static string BuildText() => ModUpdate.ShownBuild > 0 ? ModUpdate.ShownBuild.ToString() : Txt.UpdBuildUnknown.S;

        /// <summary>0.4.8: top of the co-op page: the standing note (game update = update the mod first), a warning when
        /// the game is not the version this mod was tested on, and the update line with its buttons.</summary>
        private void DrawUpdateBlock(float W, float cx, float s)
        {
            bool rep = Event.current.type == EventType.Repaint;
            GUI.Label(new Rect(40 * s, 14 * s, W - 80 * s, 26 * s), Txt.UpdGeneral.S, _dimCenter);
            if (rep) Drawn.Add("updgeneral:" + Txt.UpdGeneral.S);
            bool changed = ModUpdate.GameChanged;
            if (changed)
            {
                string warn = Txt.UpdGameChanged.F(ModUpdate.TestedBuild, BuildText());
                GUI.Label(new Rect(40 * s, 42 * s, W - 80 * s, 44 * s), warn, _updGold);
                if (rep) Drawn.Add("updwarn:" + warn);
            }
            var st = ModUpdate.St;
            string line;
            switch (st)
            {
                case ModUpdate.State.Checking: line = Txt.UpdChecking.S; break;
                case ModUpdate.State.Current: line = Txt.UpdCurrent.F(Plugin.Version); break;
                case ModUpdate.State.Available: line = Txt.UpdAvailable.F(ModUpdate.Latest, Plugin.Version); break;
                case ModUpdate.State.CheckFailed: line = Txt.UpdNoInfo.S; break;
                case ModUpdate.State.RateLimited: line = Txt.UpdRateLimited.S; break;
                case ModUpdate.State.Downloading: line = Txt.UpdDownloading.F(ModUpdate.Percent); break;
                case ModUpdate.State.Ready: line = Txt.UpdReady.F(ModUpdate.Latest); break;
                case ModUpdate.State.BadSha: line = Txt.UpdBadSha.S; break;
                case ModUpdate.State.Failed: line = Txt.UpdFailed.F(ModUpdate.LastError); break;
                default: line = ""; break;
            }
            bool page = changed || st == ModUpdate.State.Available || st == ModUpdate.State.BadSha || st == ModUpdate.State.Failed;
            bool upd = ModUpdate.CanDownload, quit = st == ModUpdate.State.Ready;
            float by = 92 * s, bh = 52 * s, right = cx + 760 * s;
            float bx = right;
            if (page) bx -= 380 * s;
            if (upd || quit) bx -= 230 * s;
            if (line != "")
            {
                bool gold = st == ModUpdate.State.Available || st == ModUpdate.State.Ready || st == ModUpdate.State.BadSha || st == ModUpdate.State.Failed;
                GUI.Label(new Rect(cx - 860 * s, by - 6 * s, bx - 20 * s - (cx - 860 * s), bh + 12 * s), line, gold ? _updGoldRight() : _updText);
                if (rep) Drawn.Add("upd:" + st + ":" + line);
            }
            float b = bx;
            if (upd)
            {
                if (Btn(new Rect(b, by, 210 * s, bh), Txt.UpdButton, _small))
                {
                    if (Plugin.Role != Role.Off) { Plugin.Write("co-op page: update refused, a co-op session runs"); Notice(Txt.UpdSessionBlock.S, 4f); }
                    if (Plugin.Role == Role.Off || !Features.On("updsession"))
                    {
                        string r = ModUpdate.StartDownload();
                        if (r == "session") Notice(Txt.UpdSessionBlock.S, 4f);
                    }
                }
                b += 230 * s;
            }
            else if (quit)
            {
                if (Btn(new Rect(b, by, 210 * s, bh), Txt.UpdQuitButton, _small))
                {
                    Plugin.Write("co-op page: quit for the update");
                    Application.Quit();
                }
                b += 230 * s;
            }
            if (page && Btn(new Rect(b, by, 360 * s, bh), Txt.UpdPageButton, _small)) ModUpdate.OpenPage();
        }

        private GUIStyle _updGoldR;
        private GUIStyle _updGoldRight() => _updGoldR ??= GuiCompat.Make(_textGold, alignment: TextAnchor.MiddleRight, wordWrap: true);

        private string MenuLine()
        {
            bool other = Plugin.Net.Connected && OtherBuildSeen;
            bool refused = Plugin.Role == Role.Guest && Refused != "";
            return refused ? Txt.Now(Refused) : other ? OtherBuild : Plugin.Role == Role.Host
                ? (Plugin.Net.Connected ? Named(Txt.MenuNamedConnected, Txt.MenuHostConnected) : Txt.HostWaiting.S)
                : (Plugin.Net.Connected ? Named(Txt.GuestConnectedTo, Txt.GuestConnected) : ConnectError != "" ? Txt.Now(ConnectError) : Txt.Connecting.S);
        }

        /// <summary>Rows the wrapped line needs in the menu box (2 fit by default, at most 6). IMGUI has no CalcHeight
        /// under IL2CPP here: estimate from the one-line width, else from the length.</summary>
        private int MenuLineRows(string line, float width)
        {
            if (string.IsNullOrEmpty(line) || width <= 0f) return 2;
            float one = GuiCompat.CalcSize(_nameWrap, line).x;
            int rows = one > 0f ? Mathf.CeilToInt(one / (width * 0.9f)) : Mathf.CeilToInt(line.Length / 34f);
            return Mathf.Clamp(rows, 2, 6);
        }

        private void DrawPage()
        {
            float s = _scale, W = Screen.width, H = Screen.height;
            GuiCompat.DrawTex(new Rect(0, 0, W, H), _cream);
            // 0.4.1 (#19): the game uses the Input System only, so IMGUI often sees no KeyDown for Esc: ask Inp too.
            // One press closes only this page: EscSwallowUntil keeps the game's own Esc (menu/quit dialog) off for this
            // press (see EscGuard), and IMGUI's own event is used up.
            bool esc = (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape) || Inp.GetKeyDown(KeyCode.Escape);
            if (esc) { EscFrame = UnityEngine.Time.frameCount; if (Event.current.type == EventType.KeyDown) Event.current.Use(); Plugin.Write("co-op page: Esc"); ClosePage(); return; }
            float cx = W / 2f;
            DrawUpdateBlock(W, cx, s);
            // name row
            GUI.Label(new Rect(cx - 400 * s, 160 * s, 250 * s, 58 * s), Txt.YourName.S, _headRight);
            GuiCompat.DrawTex(new Rect(cx - 130 * s, 160 * s, 480 * s, 58 * s), _btnN);
            GUI.Label(new Rect(cx - 130 * s, 160 * s, 480 * s, 58 * s), PartnerView.MyName(), _headCenter);
            GUI.Label(new Rect(cx + 360 * s, 160 * s, 300 * s, 58 * s), Txt.YourSteamName.S, _dimLeft);
            // two panels
            float py = 250 * s, ph = 720 * s, gap = 60 * s, pw = Mathf.Min(855 * s, (W - 3 * gap) / 2f);
            float lx = cx - gap / 2f - pw, rx = cx + gap / 2f;
            GuiCompat.DrawTex(new Rect(lx, py, pw, ph), _panelBg);
            GuiCompat.DrawTex(new Rect(rx, py, pw, ph), _panelBg);
            DrawHostPanel(new Rect(lx, py, pw, ph), s);
            DrawJoinPanel(new Rect(rx, py, pw, ph), s);
            if (SteamBlocked != "")
            {
                // z14z 8.3: between the name row and the panels
                GUI.Label(new Rect(lx, py - 31 * s, rx + pw - lx, 30 * s), Txt.Now(SteamBlocked), _textGold);
                if (Event.current.type == EventType.Repaint) Drawn.Add("error:" + Txt.Now(SteamBlocked));
            }
            if (Btn(new Rect(lx, H - 80 * s, 240 * s, 66 * s), Txt.Back, _big)) ClosePage();
            GUI.Label(new Rect(W - 720 * s, H - 50 * s, 700 * s, 30 * s), "Co-op " + Plugin.Label, _dimRight);
        }

        private void DrawHostPanel(Rect p, float s)
        {
            float x = p.x + 60 * s, w = p.width - 120 * s, y = p.y + 40 * s;
            GUI.Label(new Rect(x, y, w, 40 * s), Txt.HostTitle.S, _headCenter);
            y += 56 * s;
            if (Plugin.Role == Role.Off)
            {
                GUI.Label(new Rect(x, y, w, 110 * s), Txt.HostIntro.S, _text);
                y += 130 * s;
                if (Btn(new Rect(x, y, w, 82 * s), Txt.HostGame, _big)) { Status = ""; Host(); }
                return;
            }
            if (Plugin.Role == Role.Guest)
            {
                GUI.Label(new Rect(x, y, w, 80 * s), Txt.JoiningNow.S, _text);
                return;
            }
            bool conn = Plugin.Net.Connected;
            bool otherHost = conn && OtherBuildSeen;
            var st = conn && !otherHost ? _textGreen : _textGold;
            GUI.Label(new Rect(x, y, conn ? w * 0.62f : w, 40 * s), otherHost ? OtherBuild : conn ? Named(Txt.NamedConnected, Txt.FriendConnected) : Txt.HostWaiting.S, st);
            if (otherHost && Event.current.type == EventType.Repaint) Drawn.Add("error:" + OtherBuild);
            // 0.4.5 W1: remove the guest; the first click asks, the second (within 4 s) kicks
            if (conn)
            {
                bool ask = UnityEngine.Time.realtimeSinceStartup < _kickAskUntil;
                if (Btn(new Rect(x + w * 0.64f, y - 4 * s, w * 0.36f, 48 * s), ask ? Txt.KickConfirm : Txt.Kick, _small))
                {
                    if (!ask) _kickAskUntil = UnityEngine.Time.realtimeSinceStartup + 4f;
                    else { _kickAskUntil = 0f; Peer.Kick(); }
                }
                if (Event.current.type == EventType.Repaint) Drawn.Add(ask ? "kick:ask" : "kick:button");
            }
            y += 50 * s;
            GUI.Label(new Rect(x, y, w, 70 * s), Txt.HostThen.S, _text);
            y += 84 * s;
            GUI.Label(new Rect(x, y, w * 0.65f, 50 * s), Txt.YourCode.S + MyCode(), _nameLeft);
            if (Btn(new Rect(x + w * 0.67f, y, w * 0.33f, 50 * s), Txt.CopyCode, _small)) { GUIUtility.systemCopyBuffer = MyCode(); Status = Txt.CodeCopied.S; }
            y += 64 * s;
            if (!conn)
            {
                GUI.Label(new Rect(x, y, w, 34 * s), Txt.InviteTitle.S, _nameCopy);
                y += 36 * s;
                // z14x S4: a running DINAO gets the join request through the SteamJoin raw callback (unproven over real
                // Steam, TESTLISTE 2.2 case A); a friend in a mission joins once he is in the main menu
                GUI.Label(new Rect(x, y, w, 28 * s), Txt.InviteHint.S, _dimLeft);
                y += 34 * s;
                var friends = OnlineFriends();
                float listH = p.yMax - 170 * s - y;
                var inner = new Rect(0, 0, w - 24, Mathf.Max(listH - 4, friends.Count * 58 * s));
                var listRect = new Rect(x, y, w, listH);
                _scrollInvite = GuiCompat.BeginScrollView(listRect, _scrollInvite, inner, _btnN);
                var o = ListOrigin(listRect, _scrollInvite);
                float ry = 0;
                if (friends.Count == 0) GUI.Label(new Rect(o.x, o.y, inner.width, 40 * s), Txt.NoFriendOnline.S, _dim);
                foreach (var f in friends)
                {
                    float top = o.y + ry;
                    ry += 58 * s;
                    if (!RowVisible(listRect, top, 52 * s)) continue;
                    GuiCompat.DrawTex(new Rect(o.x, top, inner.width, 52 * s), _rowBg);
                    GUI.Label(new Rect(o.x + 14 * s, top, inner.width - 220 * s, 52 * s), f.name, _name);
                    if (Btn(new Rect(o.x + inner.width - 190 * s, top + 6 * s, 180 * s, 40 * s), Txt.Invite, _small))
                        Status = Invite(f.id.ToString()) == "ok" ? Txt.InviteSent.F(f.name) : Txt.InviteFailed.S;
                }
                GuiCompat.EndScrollView();
            }
            if (Status != "") GUI.Label(new Rect(x, p.yMax - 160 * s, w, 60 * s), Txt.Now(Status), _text);
            if (Btn(new Rect(x, p.yMax - 96 * s, w * 0.58f, 70 * s), Txt.ContinueToGame, _big)) ClosePage();
            StopButton(new Rect(x + w * 0.60f, p.yMax - 96 * s, w * 0.40f, 70 * s), _small); // 0.4.6 ui
        }

        // ---- 0.4.6 (worker ui): stop hosting, host again

        private static float _stopAskUntil;
        private static Rect _gameBox;

        /// <summary>Host: the first click asks, the second (within 4 s) stops hosting (as the kick button).</summary>
        private static void StopButton(Rect r, GUIStyle st)
        {
            bool ask = UnityEngine.Time.realtimeSinceStartup < _stopAskUntil;
            if (Btn(r, ask ? Txt.StopHostingConfirm : Txt.StopHosting, st))
            {
                if (!ask) _stopAskUntil = UnityEngine.Time.realtimeSinceStartup + 4f;
                else { _stopAskUntil = 0f; Plugin.Write("co-op menu: stop hosting -> " + Peer.StopHosting()); }
            }
            if (Event.current.type == EventType.Repaint) Drawn.Add(ask ? "stophost:ask" : "stophost:button");
        }

        /// <summary>The game's pause menu (Esc) is open in a running game, and this PC hosts or stopped hosting in it.</summary>
        private static bool GameBoxWanted(string scene)
        {
            if (scene != "GameWorld" || UI.LoadingProgressBar.inProgress) return false;
            if (Plugin.Role != Role.Host && !Peer.StoppedHere) return false;
            try { return Il2CppSystems.GameStateSystems.GameState.UIState.mainMenuOpened; }
            catch (Exception) { return false; }
        }

        /// <summary>In-game co-op box on the right (where the main-menu box sits): the host's state and STOP HOSTING;
        /// after the stop "Hosting stopped" and HOST AGAIN.</summary>
        private void DrawGameBox()
        {
            float s = _scale, w = 340 * s, h = 120 * s, x = Screen.width - w - 24, y = Screen.height * 0.36f;
            _gameBox = new Rect(x, y, w, h);
            GuiCompat.DrawTex(_gameBox, _panelBg);
            GUI.Label(new Rect(x, y + h + 4 * s, w, 24 * s), "Co-op " + Plugin.Label, _dimRightSmall);
            var line = new Rect(x + 12 * s, y + 8 * s, w - 24 * s, 54 * s);
            var btn = new Rect(x + 10 * s, y + 66 * s, w - 20 * s, 44 * s);
            if (Plugin.Role == Role.Host)
            {
                GUI.Label(line, MenuLine(), _nameWrap);
                StopButton(btn, _small);
            }
            else
            {
                GUI.Label(line, Txt.HostingStopped.S, _nameWrap);
                if (Btn(btn, Txt.HostAgain, _small)) Plugin.Write("co-op menu: host again -> " + Peer.HostAgain());
                if (Event.current.type == EventType.Repaint) Drawn.Add("hostagain:button");
            }
            if (Event.current.type == EventType.Repaint) Drawn.Add("gamebox");
        }

        /// <summary>Scroll fallback (GuiCompat.ScrollClipActive false, the GUIClip push is missing): rows are drawn in
        /// screen coordinates (list corner minus scroll) instead of view coordinates. With the clip: view origin (0,0).</summary>
        private static Vector2 ListOrigin(Rect list, Vector2 scroll)
            => GuiCompat.ScrollClipActive ? Vector2.zero : new Vector2(list.x - scroll.x, list.y - scroll.y);

        /// <summary>Without the clip nothing cuts the rows off: only rows fully inside the list are drawn (and clickable).</summary>
        private static bool RowVisible(Rect list, float top, float height)
            => GuiCompat.ScrollClipActive || (top >= list.y - 0.5f && top + height <= list.yMax + 0.5f);

        private void DrawJoinPanel(Rect p, float s)
        {
            float x = p.x + 60 * s, w = p.width - 120 * s, y = p.y + 40 * s;
            GUI.Label(new Rect(x, y, w, 40 * s), Txt.JoinTitle.S, _headCenter);
            y += 56 * s;
            if (Plugin.Role == Role.Host) { GUI.Label(new Rect(x, y, w, 80 * s), Txt.HostNoJoin.S, _text); return; }
            if (Plugin.Role == Role.Guest)
            {
                bool conn = Plugin.Net != null && Plugin.Net.Connected;
                bool err = !conn && ConnectError != "";
                // z14z N2: connected, but the host's keepalive carries another protocol: its parts would be dropped
                bool other = conn && OtherBuildSeen;
                bool refused = Refused != "";
                var st = conn && !other && !refused ? _textGreen : _textGold;
                if (refused && Event.current.type == EventType.Repaint) Drawn.Add("error:" + Txt.Now(Refused));
                GUI.Label(new Rect(x, y, w, 80 * s), refused ? Txt.Now(Refused) : other ? OtherBuild : conn ? Named(Txt.GuestConnectedTo, Txt.GuestConnected) : err ? Txt.Now(ConnectError) : Txt.Connecting.S, st);
                if (other && Event.current.type == EventType.Repaint) Drawn.Add("error:" + OtherBuild);
                if (err)
                {
                    if (Event.current.type == EventType.Repaint) Drawn.Add("error:" + Txt.Now(ConnectError));
                    GUI.Label(new Rect(x, y + 84 * s, w, 70 * s), Txt.StillTrying.S, _dimWrap);
                }
                if (Status != "") GUI.Label(new Rect(x, y + 160 * s, w, 80 * s), Txt.Now(Status), _text);
                // z14x S1c: stop this join (closes the Steam session, back to the friend list)
                if (Btn(new Rect(x, y + 250 * s, w * 0.5f, 56 * s), Txt.Cancel, _small)) Abort();
                return;
            }
            GUI.Label(new Rect(x, y, w, 70 * s), Txt.FriendsIntro.S, _text);
            y += 80 * s;
            GUI.Label(new Rect(x, y, w * 0.6f, 44 * s), Txt.Friends.S, _head26);
            if (Btn(new Rect(x + w - 200 * s, y, 200 * s, 44 * s), Txt.Refresh, _small)) RefreshFriends(true);
            y += 54 * s;
            RefreshFriends();
            var list = new List<(ulong id, string name)>(_friends);
            list.Sort((a, b) => (_hosting.ContainsKey(b.id) ? 1 : 0) - (_hosting.ContainsKey(a.id) ? 1 : 0));
            float listH = 230 * s;
            GuiCompat.DrawTex(new Rect(x, y, w, listH), _listBg);
            // 0.4.5 W3: the code field frame and background are drawn here, before the friend list's scroll view.
            // Drawn right after EndScrollView (dll5) they did not show up in the screenshots, the buttons did.
            var codeRect = new Rect(x, y + listH + 24 * s + 44 * s, w * 0.5f, 52 * s);
            bool codeFocus = GuiCompat.FieldFocused(CodeFieldId);
            float fb = Mathf.Max(2f, 3f * s);
            GuiCompat.DrawTex(new Rect(codeRect.x - fb, codeRect.y - fb, codeRect.width + 2 * fb, codeRect.height + 2 * fb), codeFocus ? _btnH : _btnN);
            GuiCompat.DrawTex(codeRect, _fieldBg);
            if (Event.current.type == EventType.Repaint) Drawn.Add(_fieldBg != null && (codeFocus ? _btnH : _btnN) != null ? "code:tex-ok" : "code:tex-gone");
            var inner = new Rect(0, 0, w - 16 * s - 24, Mathf.Max(listH - 20 * s, list.Count * 62 * s));
            var listRect = new Rect(x + 8 * s, y + 8 * s, w - 16 * s, listH - 16 * s);
            _scrollJoin = GuiCompat.BeginScrollView(listRect, _scrollJoin, inner, _btnN);
            var o = ListOrigin(listRect, _scrollJoin);
            if (list.Count == 0) GUI.Label(new Rect(o.x + 10 * s, o.y + 10 * s, inner.width - 20 * s, 80 * s), Txt.NoFriendPlaying.S, _dimWrap);
            float ry = 0;
            foreach (var f in list)
            {
                float top = o.y + ry;
                ry += 62 * s;
                if (!RowVisible(listRect, top, 56 * s)) continue;
                bool hosts = _hosting.ContainsKey(f.id);
                GuiCompat.DrawTex(new Rect(o.x, top, inner.width, 56 * s), _rowBg);
                GUI.Label(new Rect(o.x + 12 * s, top, 110 * s, 56 * s), Txt.FriendTag.S, _tag);
                GUI.Label(new Rect(o.x + 120 * s, top, inner.width - 340 * s, 56 * s), f.name + (hosts ? Txt.Hosting.S : Txt.InGameOrMenu.S), hosts ? _name : _dim);
                if (Event.current.type == EventType.Repaint) Drawn.Add((hosts ? "row:host:" : "row:idle:") + f.id);
                // z14x S1a: only a friend whose rich presence offers a join (he hosts and waits) can be joined; joining the
                // others only ever ended in "Verbinde mit dem Host ..."
                if (hosts)
                {
                    if (Btn(new Rect(o.x + inner.width - 200 * s, top + 7 * s, 190 * s, 42 * s), Txt.Join, _small))
                        Status = Join(f.id.ToString()) == "ok" ? "" : Txt.JoinFailed.S;
                }
                else GUI.Label(new Rect(o.x + inner.width - 220 * s, top, 210 * s, 56 * s), Txt.NotHosting.S, _dimRightSmall);
            }
            GuiCompat.EndScrollView();
            y += listH + 24 * s;
            GUI.Label(new Rect(x, y, w, 36 * s), Txt.PasteTitle.S, _nameCopy);
            y += 44 * s;
            CodeRectGui = codeRect; CodeRectFrame = UnityEngine.Time.frameCount;
            bool submit = false;
            if (Features.On("codefield")) _code = GuiCompat.CodeField(codeRect, _code, 20, _field, PasteCode, out submit, CodeFieldId);
            else _code = GuiCompat.TextField(codeRect, _code, 20, _field); // mutation runs: the 0.4.3 field
            _code = CodeDigits(_code);
            if (_code == "" && !GuiCompat.FieldFocused(CodeFieldId)) GUI.Label(codeRect, Txt.CodeHint.S, _dimCenter);
            if (Event.current.type == EventType.Repaint) Drawn.Add(GuiCompat.FieldFocused(CodeFieldId) ? "code:focused" : "code:field");
            if (Btn(new Rect(x + w * 0.52f, y, w * 0.23f, 52 * s), Txt.Paste, _small)) _code = PasteCode(GUIUtility.systemCopyBuffer);
            if (submit) Plugin.Write("co-op page: code field Enter (" + _code.Length + " digits)");
            if (Btn(new Rect(x + w * 0.77f, y, w * 0.23f, 52 * s), Txt.Connect, _small) || submit) Status = Join(_code) == "ok" ? "" : Txt.BadCode.S;
            y += 64 * s;
            if (Status != "") GUI.Label(new Rect(x, y, w, 60 * s), Txt.Now(Status), _text);
        }

        private void DrawStatusLine()
        {
            string text = Plugin.Role == Role.Host
                ? (Plugin.Net.Connected ? Named(Txt.LineNamedConnected, Txt.LineHostConnected) : Txt.LineHostAlone.S)
                : !GuestPuppetSystem.Active && Status != "" ? "Co-op: " + Txt.Now(Status)
                : (Plugin.Net.Connected ? Named(Txt.LineGuestOf, Txt.LineGuestConnected) : Txt.LineGuestLost.S);
            LineText = text;
            GUI.Label(new Rect(12, 8, 440, 24), text, _label); // top left: free in the game's HUD
        }

        // 0.4.5 W1/W2: the text with the other player's name, the old text while the name is unknown
        private static string Named(L withName, L without)
        {
            string n = Peer.Name;
            string t = n == "" ? without.S : withName.F(n);
            NamedText = t;
            return t;
        }
        /// <summary>Test API (rpeer): the last status line and the last text with the partner's name.</summary>
        internal static string LineText = "", NamedText = "";
        private static float _kickAskUntil;
    }
}
