using System;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.4: the mod's texts follow the game's language. German in the game = German texts, every other language =
    /// English. The language is read from the game's Unity Localization settings (the locale the options menu sets),
    /// at most twice a second, so a change in the game's options shows in the co-op texts right away. If the locale
    /// cannot be read, English is used.
    /// </summary>
    internal static class Loc
    {
        private static bool _german;
        private static float _next = -1f;
        private static string _code;

        public static bool German { get { Refresh(); return _german; } }

        /// <summary>Locale code of the game as last read ("" when unknown).</summary>
        public static string Code { get { Refresh(); return _code ?? ""; } }

        /// <summary>Test only: "de" or "en" overrides the game's language, "" follows the game again.</summary>
        internal static string Force = "";

        private static void Refresh()
        {
            float now;
            try { now = Time.realtimeSinceStartup; } catch (Exception) { now = 0f; }
            if (now < _next && _code != null) return;
            _next = now + 0.5f;
            string code = "";
            try
            {
                var locale = Unity.Localization.LocalizationSettings.SelectedLocale;
                if (locale != null) code = locale.Identifier.Code ?? "";
            }
            catch (Exception) { code = ""; }
            bool german = Force != "" ? Force == "de" : code.StartsWith("de", StringComparison.OrdinalIgnoreCase);
            if (code != _code || german != _german)
                Plugin.Write($"mod language: {(german ? "German" : "English")} (game locale \"{code}\"{(Force != "" ? ", forced " + Force : "")})");
            _code = code;
            _german = german;
        }

        public static string T(string de, string en) => German ? de : en;
    }

    /// <summary>One text in both languages. <see cref="S"/> is the one to show now.</summary>
    internal readonly struct L
    {
        public readonly string De, En;
        public L(string de, string en) { De = de; En = en; }
        public string S => Loc.German ? De : En;
        public string F(params object[] args) => string.Format(System.Globalization.CultureInfo.InvariantCulture, S, args);
        public bool Is(string text) => text == De || text == En;
        public override string ToString() => S;
    }

    /// <summary>All texts players can see. English buttons in capitals like the game's own.</summary>
    internal static class Txt
    {
        // main menu entry and status line
        public static readonly L CoopTitle = new L("Co-op", "Co-op");
        public static readonly L MapTitle = new L("Koop", "Co-op");
        public static readonly L CoopButton = new L("CO-OP", "CO-OP");
        public static readonly L CoopPageButton = new L("CO-OP-SEITE", "CO-OP PAGE");
        public static readonly L MenuHostConnected = new L("Freund verbunden. Starte oder lade ein Spiel.", "Friend connected. Start or load a game.");
        public static readonly L HostWaiting = new L("Du bist Host. Warte auf deinen Freund ...", "You are the host. Waiting for your friend ...");
        public static readonly L GuestConnected = new L("Verbunden. Warte auf das Spiel des Hosts ...", "Connected. Waiting for the host's game ...");
        public static readonly L Connecting = new L("Verbinde mit dem Host ...", "Connecting to the host ...");
        public static readonly L LineHostConnected = new L("Co-op: Freund verbunden", "Co-op: friend connected");
        public static readonly L LineHostAlone = new L("Co-op: kein Freund verbunden", "Co-op: no friend connected");
        public static readonly L LineGuestConnected = new L("Co-op: verbunden", "Co-op: connected");
        public static readonly L LineGuestLost = new L("Co-op: Verbindung verloren, verbinde neu ...", "Co-op: connection lost, reconnecting ...");

        // errors
        public static readonly L HostUnreachable = new L("Host nicht erreichbar (hostet er schon?)", "Host not reachable (are they hosting yet?)");
        public static readonly L SteamBlocked = new L("Steam-Co-op geht so nicht, Mod neu installieren.", "Steam co-op cannot start. Please reinstall the mod.");
        public static readonly L OtherBuild = new L("Dein Freund hat einen anderen Mod-Stand. Ihr braucht beide genau dieses Paket.", "Your friend has a different mod build. You both need this exact package.");
        public static readonly L Refused = new L("Der Host hat Co-op-Mod {0}, du {1}. Bitte gleiche Version installieren.", "The host has co-op mod {0}, you have {1}. Please install the same version.");
        public static readonly L SaveRefused = new L("Spielstand vom Host abgelehnt (anderer Mod-Stand?).", "The host's save was refused (different mod build?).");

        // co-op page
        public static readonly L YourName = new L("Dein Name", "Your name");
        public static readonly L YourSteamName = new L("(dein Steam-Name)", "(your Steam name)");
        public static readonly L Back = new L("ZURÜCK", "BACK");
        public static readonly L HostTitle = new L("Spiel hosten", "Host a game");
        public static readonly L HostIntro = new L("Du spielst das Spiel, dein Freund steuert dieselbe Siedlung mit. Verbindung über Steam, kein Port-Freischalten nötig.",
            "You run the game, your friend controls the same settlement with you. Connects over Steam, no port forwarding needed.");
        public static readonly L HostGame = new L("SPIEL HOSTEN", "HOST GAME");
        public static readonly L JoiningNow = new L("Du trittst gerade einem Spiel bei.", "You are joining a game.");
        public static readonly L FriendConnected = new L("Freund verbunden.", "Friend connected.");
        public static readonly L HostThen = new L("Danach startest oder lädst du ganz normal ein Spiel. Dein Freund kommt automatisch mit.",
            "Then start or load a game as usual. Your friend comes along automatically.");
        public static readonly L YourCode = new L("Dein Code: ", "Your code: ");
        public static readonly L CopyCode = new L("CODE KOPIEREN", "COPY CODE");
        public static readonly L CodeCopied = new L("Code kopiert. Schick ihn deinem Freund.", "Code copied. Send it to your friend.");
        public static readonly L InviteTitle = new L("Freund einladen (Steam):", "Invite a friend (Steam):");
        public static readonly L InviteHint = new L("Am sichersten schließt dein Freund DINAO vorher (sonst: Hauptmenü).", "Best if your friend closes DINAO first (or waits in the main menu).");
        public static readonly L NoFriendOnline = new L("Kein Steam-Freund online.", "No Steam friends online.");
        public static readonly L Invite = new L("EINLADEN", "INVITE");
        public static readonly L InviteSent = new L("Einladung an {0} gesendet.", "Invite sent to {0}.");
        public static readonly L InviteFailed = new L("Einladung fehlgeschlagen.", "Invite failed.");
        public static readonly L ContinueToGame = new L("WEITER ZUM SPIEL", "CONTINUE TO GAME");
        public static readonly L JoinTitle = new L("Beitreten", "Join");
        public static readonly L HostNoJoin = new L("Du bist Host. Dein Freund tritt dir bei.", "You are the host. Your friend joins you.");
        public static readonly L StillTrying = new L("Es wird weiter versucht. Mit ABBRECHEN kannst du einen anderen Freund wählen.", "Still trying. Press CANCEL to pick another friend.");
        public static readonly L Cancel = new L("ABBRECHEN", "CANCEL");
        public static readonly L JoinCancelled = new L("Beitritt abgebrochen.", "Join cancelled.");
        public static readonly L FriendsIntro = new L("Steam-Freunde, die gerade DINAO spielen. Wer hostet, steht oben.", "Steam friends playing DINAO right now. Hosts are listed first.");
        public static readonly L Friends = new L("Freunde", "Friends");
        public static readonly L Refresh = new L("AKTUALISIEREN", "REFRESH");
        public static readonly L NoFriendPlaying = new L("Kein Steam-Freund spielt gerade DINAO. Er muss das Spiel starten (mit dieser Mod).",
            "No Steam friend is playing DINAO right now. They need to start the game (with this mod).");
        public static readonly L FriendTag = new L("FREUND", "FRIEND");
        public static readonly L Hosting = new L("  -  hostet", "  -  hosting");
        public static readonly L InGameOrMenu = new L("  -  im Spiel/Menü", "  -  in game/menu");
        public static readonly L Join = new L("BEITRETEN", "JOIN");
        public static readonly L JoinFailed = new L("Beitreten ging nicht.", "Could not join.");
        public static readonly L NotHosting = new L("wartet nicht auf Mitspieler", "not hosting");
        public static readonly L PasteTitle = new L("Code des Hosts eingeben oder einfügen:", "Type or paste the host's code:");
        public static readonly L Paste = new L("EINFÜGEN", "PASTE");
        public static readonly L Connect = new L("VERBINDEN", "CONNECT");
        public static readonly L BadCode = new L("Ungültiger Code.", "Invalid code.");
        public static readonly L GoToMenuToJoin = new L("Zum Beitreten bitte ins Hauptmenü gehen.", "Go to the main menu to join.");
        public static readonly L JoinQueued = new L("Beitritt vorgemerkt: geh ins Hauptmenü, dann geht es los.", "Join saved: go to the main menu and it starts.");

        // in the game: the host decides
        public static readonly L HostPicksMission = new L("Der Host wählt und startet die Mission.", "The host picks and starts the mission.");
        public static readonly L HostPicksChallenge = new L("Der Host wählt und startet die Challenge-Mission.", "The host picks and starts the challenge mission.");
        public static readonly L HostDecidesNext = new L("Der Host entscheidet, wann es weitergeht", "The host decides when to continue");
        public static readonly L HostDecides = new L("Der Host entscheidet", "The host decides");
        public static readonly L OnlyHostSkip = new L("Nur der Host kann überspringen", "Only the host can skip");
        public static readonly L OnlyHostSpeed = new L("Nur der Host kann das Tempo ändern", "Only the host can change the speed");
        public static readonly L CutPause = new L("PAUSE", "PAUSE");
        public static readonly L CutContinue = new L("WEITER", "CONTINUE");
        public static readonly L HostCannotBuild = new L("Host: hier kann nicht gebaut werden", "Host: cannot build here");

        // 0.4.5 (owner playtest 0.4.3)
        public static readonly L OnlyHostStarts = new L("Nur der Host kann eine Mission starten", "Only the host can start a mission");
        public static readonly L HostWentToMenu = new L("Der Host ist ins Hauptmenü gegangen.", "The host went to the main menu.");
        public static readonly L Kicked = new L("Der Host hat dich aus dem Spiel entfernt.", "The host removed you from the game.");
        public static readonly L Kick = new L("ENTFERNEN", "KICK");
        public static readonly L KickedGuest = new L("{0} wurde entfernt.", "{0} was removed.");
        public static readonly L KickConfirm = new L("WIRKLICH ENTFERNEN?", "REALLY KICK?");
        public static readonly L NamedConnected = new L("{0} ist verbunden.", "{0} is connected.");
        public static readonly L MenuNamedConnected = new L("{0} ist verbunden. Starte oder lade ein Spiel.", "{0} is connected. Start or load a game.");
        public static readonly L LineNamedConnected = new L("Co-op: {0} verbunden", "Co-op: {0} connected");
        public static readonly L GuestConnectedTo = new L("Verbunden mit {0}. Warte auf das Spiel des Hosts ...", "Connected to {0}. Waiting for the host's game ...");
        public static readonly L LineGuestOf = new L("Co-op: Spiel von {0}", "Co-op: {0}'s game");
        public static readonly L CodeHint = new L("Code hier eingeben", "Type the code here");

        // 0.4.6 (worker ui): the host ends the session and plays on alone
        public static readonly L StopHosting = new L("HOSTEN BEENDEN", "STOP HOSTING");
        public static readonly L StopHostingConfirm = new L("WIRKLICH BEENDEN?", "REALLY STOP?");
        public static readonly L HostAgain = new L("WIEDER HOSTEN", "HOST AGAIN");
        public static readonly L HostStoppedHosting = new L("Der Host hat das Hosten beendet.", "The host stopped hosting.");
        public static readonly L HostingStopped = new L("Hosten beendet. Du spielst allein weiter.", "Hosting stopped. You play on alone.");
        public static readonly L HostingAgain = new L("Du hostest wieder. Dein Freund kann beitreten.", "You are hosting again. Your friend can join.");

        // 0.4.7 (save worker): the guest got its own copy of the host's save; {0} = its name in the save list
        public static readonly L SaveCopied = new L("Spielstand kopiert: {0}", "Save copied: {0}");

        // F10 connection list
        public static readonly L You = new L("du", "you");
        public static readonly L YouTag = new L("  (du)", "  (you)");
        public static readonly L Guest = new L("Gast", "Guest");
        public static readonly L Partner = new L("Partner", "Partner");
        public static readonly L WhoDidWhat = new L("Wer hat was", "Who did what");
        public static readonly L ActBuild = new L("Bauen", "Build");
        public static readonly L ActTrain = new L("Ausb.", "Train");
        public static readonly L ActSpells = new L("Zauber", "Spells");
        public static readonly L ActPings = new L("Pings", "Pings");
        public static readonly L NoAnswer = new L("keine Antwort", "no answer");
        public static readonly L MsSlow = new L("{0:0} ms langsam", "{0:0} ms slow");
        public static readonly L MinuteNone = new L("Minute: ...", "Minute: ...");
        public static readonly L Minute = new L("Minute: Schnitt {0:0} ms, höchste {1:0} ms", "Minute: avg {0:0} ms, max {1:0} ms");
        public static readonly L Spikes = new L("Spitzen über 250 ms: {0}   Abbrüche: {1}", "Spikes over 250 ms: {0}   Drops: {1}");
        public static readonly L Data = new L("Daten: hoch {0:0.0} KB/s, runter {1:0.0} KB/s", "Data: up {0:0.0} KB/s, down {1:0.0} KB/s");
        public static readonly L SyncNoData = new L("Sync: Gast ohne Host-Daten seit {0:0} s", "Sync: guest has no host data for {0:0} s");
        public static readonly L SyncBacklog = new L("Sync: Host-Stau {0:0.0} s", "Sync: host backlog {0:0.0} s");
        public static readonly L SyncBehind = new L("Sync: Gast {0:0.0} s hinter dem Host", "Sync: guest {0:0.0} s behind the host");
        public static readonly L SyncEqual = new L("Sync: gleich (Gast {0:0} ms hinter dem Host)", "Sync: in step (guest {0:0} ms behind the host)");
        // 0.4.7: ping wheel (Alt + hold left, or hold the middle button still)
        public static readonly L PingAttack = new L("Angriff!", "Attack!");
        public static readonly L PingRetreat = new L("Rückzug!", "Retreat!");
        public static readonly L PingMove = new L("Geh dahin", "Go here");
        public static readonly L PingHelp = new L("Hilfe!", "Help!");
        public static readonly L PingUpgrade = new L("Als Nächstes aufwerten", "Upgrade this next");
        public static readonly L PingCancel = new L("Abbrechen", "Cancel");

        // 0.4.8: update check and game version
        public static readonly L UpdGeneral = new L(
            "Hinweis: Bekommt das Spiel ein Update, muss zuerst die Co-op-Mod aktualisiert werden.",
            "Note: when the game gets an update, the co-op mod has to be updated first.");
        public static readonly L UpdGameChanged = new L(
            "Spiel wurde aktualisiert – Mod-Update abwarten/installieren! Diese Mod ist für Spielversion {0} (Steam-Build), gerade läuft {1}.",
            "The game was updated – wait for/install a mod update! This mod is made for game version {0} (Steam build), running now: {1}.");
        public static readonly L UpdBuildUnknown = new L("eine andere", "a different one");
        public static readonly L UpdChecking = new L("Suche nach einer neuen Mod-Version ...", "Looking for a new mod version ...");
        public static readonly L UpdCurrent = new L("Die Co-op-Mod ist aktuell ({0}).", "The co-op mod is up to date ({0}).");
        public static readonly L UpdAvailable = new L("Neue Co-op-Mod-Version {0} ist da (du hast {1}).", "New co-op mod version {0} is out (you have {1}).");
        public static readonly L UpdAvailableMenu = new L("Neue Mod-Version {0} – siehe Co-op-Seite", "New mod version {0} – see the co-op page");
        public static readonly L UpdNoInfo = new L("Keine Update-Info (kein Internet?).", "No update info (no internet?).");
        public static readonly L UpdRateLimited = new L("Keine Update-Info (GitHub-Limit), später erneut.", "No update info (GitHub limit), try again later.");
        public static readonly L UpdDownloading = new L("Update wird geladen ... {0} %", "Downloading update ... {0} %");
        public static readonly L UpdReady = new L(
            "Update {0} geladen und geprüft. Es wird installiert, sobald du das Spiel beendest – danach Spiel neu starten.",
            "Update {0} downloaded and checked. It is installed when you quit the game – then start the game again.");
        public static readonly L UpdBadSha = new L(
            "Update abgebrochen: Die Prüfsumme des Pakets stimmt nicht. Nichts installiert.",
            "Update stopped: the package checksum does not match. Nothing was installed.");
        public static readonly L UpdFailed = new L("Update fehlgeschlagen: {0}", "Update failed: {0}");
        public static readonly L UpdSessionBlock = new L("Update nur ohne laufende Co-op-Sitzung.", "Update only without a running co-op session.");
        public static readonly L UpdInstalled = new L("Co-op-Mod auf {0} aktualisiert.", "Co-op mod updated to {0}.");
        public static readonly L UpdInstallFailed = new L("Mod-Update fehlgeschlagen (Code {0}). Bitte von der Download-Seite installieren.",
            "Mod update failed (code {0}). Please install it from the download page.");
        public static readonly L UpdButton = new L("UPDATE", "UPDATE");
        public static readonly L UpdPageButton = new L("DOWNLOAD-SEITE ÖFFNEN", "OPEN DOWNLOAD PAGE");
        public static readonly L UpdQuitButton = new L("SPIEL BEENDEN", "QUIT GAME");

        private static L[] _all;

        /// <summary>A stored text (status, error) in the language shown now: a table text set in the other language is
        /// swapped, anything else (names, texts with numbers) stays as it is.</summary>
        public static string Now(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (_all == null)
            {
                var list = new System.Collections.Generic.List<L>();
                foreach (var f in typeof(Txt).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                    if (f.FieldType == typeof(L)) list.Add((L)f.GetValue(null));
                _all = list.ToArray();
            }
            foreach (var t in _all) if (t.Is(text)) return t.S;
            return text;
        }

        private static readonly System.Text.RegularExpressions.Regex OldRefuse =
            new System.Text.RegularExpressions.Regex(@"Co-op-Mod (\S+), du (\S+)\.");

        /// <summary>Guest: the host refused the join. 0.4.4 hosts send both versions ("hv", "gv"); a 0.4.3 host sends
        /// only its German sentence, which is read for the two versions.</summary>
        public static string RefuseText(DinaoCoop.Json.JObject msg)
        {
            string hv = (string)msg["hv"], gv = (string)msg["gv"], reason = (string)msg["reason"] ?? "";
            if (hv == null)
            {
                var m = OldRefuse.Match(reason);
                if (!m.Success) return reason;
                hv = m.Groups[1].Value; gv = m.Groups[2].Value;
            }
            return Refused.F(hv, gv ?? "?");
        }
    }
}
