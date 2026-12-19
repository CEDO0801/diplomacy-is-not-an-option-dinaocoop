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
        public static string Status = "";
        // playtest 0.3.1: the game's warning box does not exist while the guest plays the start cutscene in its menu;
        // blocked-input hints are shown here then (top centre, a few seconds)
        private static string _notice = "";
        private static float _noticeUntil;
        public static void Notice(string text, float secs = 3f) { _notice = text; _noticeUntil = UnityEngine.Time.realtimeSinceStartup + secs; }
        private static bool _joinOpen;
        private static string _code = "";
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
        private static bool _invitesOpen;
        private static string _presence = "";

        /// <summary>Host: friends see "Join game" in the Steam friends list while a place is free.</summary>
        private static void UpdatePresence()
        {
            string want = Plugin.Role == Role.Host && !(Plugin.Net?.Connected ?? false) ? ConnectPrefix + MyCode() : "";
            if (want == _presence) return;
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
            string r = Join(code);
            if (r == "ok" && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "MainMenu")
                Status = "Zum Beitreten bitte ins Hauptmenü gehen.";
            return r;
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
                if (_onJoinRequest == null && SteamAPI.IsSteamRunning())
                {
                    _onJoinRequest = Callback<GameRichPresenceJoinRequested_t>.Create(r => JoinRequest(r.m_rgchConnect));
                    Plugin.Write("steam: listening for join requests");
                }
                UpdatePresence();
            }
            catch (Exception ex) { Guard.Report("CoopMenu.Update", ex); }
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

        private static void RefreshFriends(bool now = false)
        {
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

        private static Texture2D Tex(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }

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
                Type tmp = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()) tmp = tmp ?? asm.GetType("TMPro.TMP_FontAsset");
                var prop = tmp?.GetProperty("sourceFontFile");
                if (tmp != null)
                    foreach (var o in Resources.FindObjectsOfTypeAll(tmp))
                    {
                        var src = prop?.GetValue(o) as Font;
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
                var os = new HashSet<string>(Font.GetOSInstalledFontNames());
                foreach (var n in new[] { "EB Garamond", "Garamond", "Georgia", "Constantia", "Cambria", "Times New Roman" })
                    if (_font == null && os.Contains(n)) _font = Font.CreateDynamicFontFromOSFont(n, 24);
            }
            Plugin.Write($"co-op page font: {(_font != null ? _font.name : "default")} (loaded: {string.Join(", ", names)})");
            if (_font == null) _font = GUI.skin.font;
            return _font;
        }

        private float _scale = -1;
        private void Styles()
        {
            float s = Mathf.Clamp(Screen.height / 1080f, 0.6f, 2f);
            if (_box != null && Mathf.Approximately(s, _scale)) return;
            _scale = s;
            var font = GameFont();
            var cream = new Color(0.96f, 0.91f, 0.82f);
            _btnN = Tex(new Color(0.70f, 0.48f, 0.27f, 1f)); _btnH = Tex(new Color(0.80f, 0.56f, 0.32f, 1f)); _btnA = Tex(new Color(0.58f, 0.39f, 0.21f, 1f));
            _panelBg = Tex(new Color(0.16f, 0.13f, 0.11f, 0.96f)); _rowBg = Tex(new Color(0.24f, 0.21f, 0.19f, 0.97f));
            _fieldBg = Tex(new Color(0.07f, 0.055f, 0.045f, 1f));
            _box = new GUIStyle(GUI.skin.box) { padding = new RectOffset(12, 12, 10, 10) };
            _box.normal.background = Tex(new Color(0.08f, 0.06f, 0.05f, 0.92f));
            _button = new GUIStyle(GUI.skin.button) { fontSize = 16, fixedHeight = 34 };
            _label = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
            _title = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };
            _big = new GUIStyle(GUI.skin.button) { font = font, fontSize = (int)(30 * s), alignment = TextAnchor.MiddleCenter };
            _big.normal.background = _big.hover.background = _big.active.background = _big.focused.background = null;
            _big.normal.textColor = _big.hover.textColor = _big.active.textColor = cream;
            _small = new GUIStyle(_big) { fontSize = (int)(19 * s) };
            _text = new GUIStyle(GUI.skin.label) { font = font, fontSize = (int)(22 * s), wordWrap = true, alignment = TextAnchor.UpperCenter };
            _text.normal.textColor = cream;
            _head = new GUIStyle(_text) { fontSize = (int)(30 * s), alignment = TextAnchor.MiddleLeft, wordWrap = false };
            _name = new GUIStyle(_text) { fontSize = (int)(21 * s), alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
            _dim = new GUIStyle(_name) { fontSize = (int)(18 * s) };
            _dim.normal.textColor = new Color(0.75f, 0.70f, 0.62f);
            _tag = new GUIStyle(_name);
            _tag.normal.textColor = new Color(0.93f, 0.72f, 0.35f);
            _field = new GUIStyle(GUI.skin.textField) { font = font, fontSize = (int)(22 * s), alignment = TextAnchor.MiddleCenter };
            _field.normal.background = _field.focused.background = _field.hover.background = null;
            _field.normal.textColor = _field.focused.textColor = _field.hover.textColor = cream;
            _cream = Tex(new Color(0f, 0f, 0f, 0.80f));
            _nBg = Tex(new Color(0.1f, 0.08f, 0.06f, 0.92f));
            _nGold = Tex(new Color(0.95f, 0.8f, 0.45f, 1f));
            _nHead = new GUIStyle(GUI.skin.label) { font = font, fontSize = (int)(18 * s), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _nHead.normal.textColor = new Color(0.95f, 0.8f, 0.45f);
            _nText = new GUIStyle(GUI.skin.label) { font = font, fontSize = (int)(30 * s), alignment = TextAnchor.MiddleCenter, wordWrap = false };
            _nText.normal.textColor = cream;
            _listBg = Tex(new Color(0.10f, 0.08f, 0.07f, 0.9f));
        }

        /// <summary>A button that the test driver can also press by its label.</summary>
        private static Texture2D _btnN, _btnH, _btnA;
        private static bool Btn(Rect r, string label, GUIStyle st)
        {
            if (Event.current.type == EventType.Repaint)
            {
                Drawn.Add(label);
                bool over = r.Contains(Event.current.mousePosition);
                GUI.DrawTexture(r, over && Input.GetMouseButton(0) ? _btnA : over ? _btnH : _btnN);
            }
            bool hit = GUI.Button(r, label, st);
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
            if (Event.current.type == EventType.Repaint) Drawn.Clear();
            string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            bool menu = scene == "MainMenu" && !UI.LoadingProgressBar.inProgress;
            if (!menu && PageOpen) PageOpen = false;
            BlockGameMenu(menu && PageOpen);
            if (menu && PageOpen) DrawPage();
            else if (menu) DrawMenu();
            else if (Plugin.Role != Role.Off) DrawStatusLine();
            if (_notice != "" && UnityEngine.Time.realtimeSinceStartup < _noticeUntil) DrawNotice();
            if (Event.current.type == EventType.Repaint) { _buttons = string.Join("|", Drawn); if (_press != null && !Drawn.Exists(d => d.ToUpperInvariant() == _press)) { Plugin.Write($"co-op page: no button \"{_press}\""); _press = null; } }
        }

        // playtest 0.3.9 #3: the old one-line hint was too small. Now a box in the look of the F10 list: dark brown,
        // thin gold frame, gold "Co-op" title, the text large in the game's serif font; it fades out at the end.
        private GUIStyle _nHead, _nText;
        private Texture2D _nBg, _nGold;
        private void DrawNotice()
        {
            float s = _scale;
            var content = new GUIContent(_notice);
            float w = Mathf.Max(_nText.CalcSize(content).x + 64 * s, 440 * s), h = 100 * s, b = Mathf.Max(2f, 2 * s);
            var r = new Rect(Mathf.Round(Screen.width / 2f - w / 2f), Mathf.Round(44 * s), Mathf.Round(w), Mathf.Round(h));
            float left = _noticeUntil - UnityEngine.Time.realtimeSinceStartup;
            var old = GUI.color;
            GUI.color = new Color(1, 1, 1, Mathf.Clamp01(left / 0.4f));
            GUI.DrawTexture(new Rect(r.x + 4 * s, r.y + 5 * s, r.width, r.height), _cream); // soft shadow
            GUI.DrawTexture(r, _nBg);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, b), _nGold);
            GUI.DrawTexture(new Rect(r.x, r.yMax - b, r.width, b), _nGold);
            GUI.DrawTexture(new Rect(r.x, r.y, b, r.height), _nGold);
            GUI.DrawTexture(new Rect(r.xMax - b, r.y, b, r.height), _nGold);
            GUI.Label(new Rect(r.x, r.y + 4 * s, r.width, 26 * s), "Co-op", _nHead);
            GUI.DrawTexture(new Rect(r.center.x - 50 * s, r.y + 38 * s, 100 * s, Mathf.Max(1f, s)), _nGold);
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
            GUI.DrawTexture(new Rect(x, y, w, h), _panelBg);
            GUI.Label(new Rect(x, y + h + 4 * s, w, 24 * s), "Co-op " + Plugin.Label, new GUIStyle(_dim) { alignment = TextAnchor.MiddleRight, fontSize = (int)(15 * s) });
            Drawn.Add("version:" + Plugin.Label);
            if (Plugin.Role == Role.Off)
            {
                if (Btn(new Rect(x + 10 * s, y + 10 * s, w - 20 * s, 44 * s), "CO-OP", _small)) OpenPage();
                return;
            }
            string line = Plugin.Role == Role.Host
                ? (Plugin.Net.Connected ? "Freund verbunden. Starte oder lade ein Spiel." : "Du bist Host. Warte auf deinen Freund ...")
                : (Plugin.Net.Connected ? "Verbunden. Warte auf das Spiel des Hosts ..." : "Verbinde mit dem Host ...");
            var st = new GUIStyle(_name) { wordWrap = true, fontSize = (int)(18 * s) };
            GUI.Label(new Rect(x + 12 * s, y + 8 * s, w - 24 * s, 54 * s), line, st);
            if (Btn(new Rect(x + 10 * s, y + 66 * s, w - 20 * s, 44 * s), "CO-OP-SEITE", _small)) OpenPage();
        }

        private void DrawPage()
        {
            float s = _scale, W = Screen.width, H = Screen.height;
            GUI.DrawTexture(new Rect(0, 0, W, H), _cream);
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape) { ClosePage(); Event.current.Use(); return; }
            // name row
            float cx = W / 2f;
            GUI.Label(new Rect(cx - 400 * s, 160 * s, 250 * s, 58 * s), "Dein Name", new GUIStyle(_head) { alignment = TextAnchor.MiddleRight });
            GUI.DrawTexture(new Rect(cx - 130 * s, 160 * s, 480 * s, 58 * s), _btnN);
            GUI.Label(new Rect(cx - 130 * s, 160 * s, 480 * s, 58 * s), PartnerView.MyName(), new GUIStyle(_head) { alignment = TextAnchor.MiddleCenter });
            GUI.Label(new Rect(cx + 360 * s, 160 * s, 300 * s, 58 * s), "(dein Steam-Name)", new GUIStyle(_dim) { alignment = TextAnchor.MiddleLeft });
            // two panels
            float py = 250 * s, ph = 720 * s, gap = 60 * s, pw = Mathf.Min(855 * s, (W - 3 * gap) / 2f);
            float lx = cx - gap / 2f - pw, rx = cx + gap / 2f;
            GUI.DrawTexture(new Rect(lx, py, pw, ph), _panelBg);
            GUI.DrawTexture(new Rect(rx, py, pw, ph), _panelBg);
            DrawHostPanel(new Rect(lx, py, pw, ph), s);
            DrawJoinPanel(new Rect(rx, py, pw, ph), s);
            if (Btn(new Rect(lx, H - 80 * s, 240 * s, 66 * s), "ZURÜCK", _big)) ClosePage();
            GUI.Label(new Rect(W - 720 * s, H - 50 * s, 700 * s, 30 * s), "Co-op " + Plugin.Label, new GUIStyle(_dim) { alignment = TextAnchor.MiddleRight });
        }

        private void DrawHostPanel(Rect p, float s)
        {
            float x = p.x + 60 * s, w = p.width - 120 * s, y = p.y + 40 * s;
            GUI.Label(new Rect(x, y, w, 40 * s), "Spiel hosten", new GUIStyle(_head) { alignment = TextAnchor.MiddleCenter });
            y += 56 * s;
            if (Plugin.Role == Role.Off)
            {
                GUI.Label(new Rect(x, y, w, 110 * s), "Du spielst das Spiel, dein Freund steuert dieselbe Siedlung mit. Verbindung über Steam, kein Port-Freischalten nötig.", _text);
                y += 130 * s;
                if (Btn(new Rect(x, y, w, 82 * s), "SPIEL HOSTEN", _big)) { Status = ""; Host(); }
                return;
            }
            if (Plugin.Role == Role.Guest)
            {
                GUI.Label(new Rect(x, y, w, 80 * s), "Du trittst gerade einem Spiel bei.", _text);
                return;
            }
            bool conn = Plugin.Net.Connected;
            var st = new GUIStyle(_text); st.normal.textColor = conn ? new Color(0.5f, 0.9f, 0.45f) : new Color(0.95f, 0.8f, 0.4f);
            GUI.Label(new Rect(x, y, w, 40 * s), conn ? "Freund verbunden." : "Du bist Host. Warte auf deinen Freund ...", st);
            y += 50 * s;
            GUI.Label(new Rect(x, y, w, 70 * s), "Danach startest oder lädst du ganz normal ein Spiel. Dein Freund kommt automatisch mit.", _text);
            y += 84 * s;
            GUI.Label(new Rect(x, y, w * 0.65f, 50 * s), "Dein Code: " + MyCode(), new GUIStyle(_name) { alignment = TextAnchor.MiddleLeft });
            if (Btn(new Rect(x + w * 0.67f, y, w * 0.33f, 50 * s), "CODE KOPIEREN", _small)) { GUIUtility.systemCopyBuffer = MyCode(); Status = "Code kopiert. Schick ihn deinem Freund."; }
            y += 64 * s;
            if (!conn)
            {
                GUI.Label(new Rect(x, y, w, 34 * s), "Freund einladen (Steam):", new GUIStyle(_name));
                y += 40 * s;
                var friends = OnlineFriends();
                float listH = p.yMax - 170 * s - y;
                var inner = new Rect(0, 0, w - 24, Mathf.Max(listH - 4, friends.Count * 58 * s));
                _scrollInvite = GUI.BeginScrollView(new Rect(x, y, w, listH), _scrollInvite, inner, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
                float ry = 0;
                if (friends.Count == 0) GUI.Label(new Rect(0, 0, inner.width, 40 * s), "Kein Steam-Freund online.", _dim);
                foreach (var f in friends)
                {
                    GUI.DrawTexture(new Rect(0, ry, inner.width, 52 * s), _rowBg);
                    GUI.Label(new Rect(14 * s, ry, inner.width - 220 * s, 52 * s), f.name, _name);
                    if (Btn(new Rect(inner.width - 190 * s, ry + 6 * s, 180 * s, 40 * s), "EINLADEN", _small))
                        Status = Invite(f.id.ToString()) == "ok" ? "Einladung an " + f.name + " gesendet." : "Einladung fehlgeschlagen.";
                    ry += 58 * s;
                }
                GUI.EndScrollView();
            }
            if (Status != "") GUI.Label(new Rect(x, p.yMax - 160 * s, w, 60 * s), Status, _text);
            if (Btn(new Rect(x, p.yMax - 96 * s, w, 70 * s), "WEITER ZUM SPIEL", _big)) ClosePage();
        }

        private void DrawJoinPanel(Rect p, float s)
        {
            float x = p.x + 60 * s, w = p.width - 120 * s, y = p.y + 40 * s;
            GUI.Label(new Rect(x, y, w, 40 * s), "Beitreten", new GUIStyle(_head) { alignment = TextAnchor.MiddleCenter });
            y += 56 * s;
            if (Plugin.Role == Role.Host) { GUI.Label(new Rect(x, y, w, 80 * s), "Du bist Host. Dein Freund tritt dir bei.", _text); return; }
            if (Plugin.Role == Role.Guest)
            {
                var st = new GUIStyle(_text); st.normal.textColor = Plugin.Net.Connected ? new Color(0.5f, 0.9f, 0.45f) : new Color(0.95f, 0.8f, 0.4f);
                GUI.Label(new Rect(x, y, w, 80 * s), Plugin.Net.Connected ? "Verbunden. Warte auf das Spiel des Hosts ..." : "Verbinde mit dem Host ...", st);
                if (Status != "") GUI.Label(new Rect(x, y + 90 * s, w, 80 * s), Status, _text);
                return;
            }
            GUI.Label(new Rect(x, y, w, 70 * s), "Steam-Freunde, die gerade DINAO spielen. Wer hostet, steht oben.", _text);
            y += 80 * s;
            GUI.Label(new Rect(x, y, w * 0.6f, 44 * s), "Freunde", new GUIStyle(_head) { fontSize = (int)(26 * s) });
            if (Btn(new Rect(x + w - 200 * s, y, 200 * s, 44 * s), "AKTUALISIEREN", _small)) RefreshFriends(true);
            y += 54 * s;
            RefreshFriends();
            var list = new List<(ulong id, string name)>(_friends);
            list.Sort((a, b) => (_hosting.ContainsKey(b.id) ? 1 : 0) - (_hosting.ContainsKey(a.id) ? 1 : 0));
            float listH = 230 * s;
            GUI.DrawTexture(new Rect(x, y, w, listH), _listBg);
            var inner = new Rect(0, 0, w - 16 * s - 24, Mathf.Max(listH - 20 * s, list.Count * 62 * s));
            _scrollJoin = GUI.BeginScrollView(new Rect(x + 8 * s, y + 8 * s, w - 16 * s, listH - 16 * s), _scrollJoin, inner, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
            if (list.Count == 0) GUI.Label(new Rect(10 * s, 10 * s, inner.width - 20 * s, 80 * s), "Kein Steam-Freund spielt gerade DINAO. Er muss das Spiel starten (mit dieser Mod).", new GUIStyle(_dim) { wordWrap = true });
            float ry = 0;
            foreach (var f in list)
            {
                bool hosts = _hosting.ContainsKey(f.id);
                GUI.DrawTexture(new Rect(0, ry, inner.width, 56 * s), _rowBg);
                GUI.Label(new Rect(12 * s, ry, 110 * s, 56 * s), "FREUND", _tag);
                GUI.Label(new Rect(120 * s, ry, inner.width - 340 * s, 56 * s), f.name + (hosts ? "  -  hostet" : "  -  im Spiel/Menü"), hosts ? _name : _dim);
                if (Btn(new Rect(inner.width - 200 * s, ry + 7 * s, 190 * s, 42 * s), "BEITRETEN", _small))
                    Status = Join(f.id.ToString()) == "ok" ? "" : "Beitreten ging nicht.";
                ry += 62 * s;
            }
            GUI.EndScrollView();
            y += listH + 24 * s;
            GUI.Label(new Rect(x, y, w, 36 * s), "Oder den Code des Hosts einfügen:", new GUIStyle(_name));
            y += 44 * s;
            GUI.DrawTexture(new Rect(x, y, w * 0.5f, 52 * s), _fieldBg);
            _code = GUI.TextField(new Rect(x, y, w * 0.5f, 52 * s), _code, 20, _field);
            if (Btn(new Rect(x + w * 0.52f, y, w * 0.23f, 52 * s), "EINFÜGEN", _small)) _code = GUIUtility.systemCopyBuffer.Trim();
            if (Btn(new Rect(x + w * 0.77f, y, w * 0.23f, 52 * s), "VERBINDEN", _small)) Status = Join(_code) == "ok" ? "" : "Ungültiger Code.";
            y += 64 * s;
            if (Status != "") GUI.Label(new Rect(x, y, w, 60 * s), Status, _text);
        }

        private void DrawStatusLine()
        {
            string text = Plugin.Role == Role.Host
                ? (Plugin.Net.Connected ? "Co-op: Freund verbunden" : "Co-op: kein Freund verbunden")
                : !GuestPuppetSystem.Active && Status != "" ? "Co-op: " + Status
                : (Plugin.Net.Connected ? "Co-op: verbunden" : "Co-op: Verbindung verloren, verbinde neu ...");
            GUI.Label(new Rect(12, 8, 280, 24), text, _label); // top left: free in the game's HUD
        }
    }
}
