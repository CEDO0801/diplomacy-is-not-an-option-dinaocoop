using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DinaoCoop.Json;
using HarmonyLib;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.7 save copy (owner: "when the guest saves he gets his own save to join if he wants or to host next time").
    /// Every save the host's game finishes while the guest plays along (host's own save, autosave, quicksave, a save the
    /// guest asked for) is sent to the guest as the two game files (payload + ".dat" header), deflated, in parts of
    /// <see cref="Part"/> characters spread over frames so the unit stream does not stall. The guest checks the whole
    /// copy (part count, size, SHA-256, the game's "DNOSAVE" format bytes) and writes it as a normal save in its own
    /// save list, named "Co-op &lt;host&gt; &lt;date time&gt;" (autosaves: the same with " Auto"). Two names per host
    /// world: later saves of the same world update the copy, an autosave never replaces the copy of a manual save. A
    /// file the mod did not write itself (in this run of the game) is never replaced: a free name is taken instead.
    /// The join save "coop_session" is not copied (the guest has it already, and rejoining keeps using it).
    /// Feature "savecopy" (host and guest side), default on.
    ///
    /// Threads: the host reads the two files on the main thread right when the game reports the save as finished (its
    /// save thread is done, the next save cannot have started), packing runs in the background. The guest unpacks and
    /// checks in the background into two temp files; the name is chosen and the files are moved in place on the main
    /// thread, where the game reads its save list (the guest's game never writes saves itself, see GuestSavePatch).
    /// </summary>
    internal static class SaveCopy
    {
        public const string Feature = "savecopy";
        public const int Part = 48 * 1024;                 // base64 characters per message
        public const int MaxBytes = 64 << 20;              // payload + header after inflating
        public const int MaxParts = 4096;
        public const string TempPrefix = "coopcopy-";
        private static readonly byte[] Magic = { 68, 78, 79, 83, 65, 86, 69, 0, 1 }; // "DNOSAVE\0", format version 1

        // test counters and state (TestApi047 "scopy")
        internal static int HostSaves, HostSent, HostSkipped, HostDropped, HostFailed, GuestDone, GuestRefused, GuestDropped;
        internal static string LastFile = "", LastRefusal = "", LastNotice = "", LastHostSave = "";
        /// <summary>Test mode only: "badsha" = the next copy is sent with a wrong checksum.</summary>
        internal static string TestFault = "";

        // ---------------------------------------------------------------- host

        private class Outgoing
        {
            public int Id, Gen, Next; public string Name; public string[] Parts; public JObject Meta;
        }

        private static readonly ConcurrentQueue<Outgoing> Ready = new ConcurrentQueue<Outgoing>();
        private static Outgoing _sending;
        private static int _nextId = 1;
        private static float _nextSendAt;

        /// <summary>A save name the host accepts from the guest ("hostsave"): a bare file name the game's own save
        /// panel would take (no folder, no dot, no space at the ends), never the join save.</summary>
        public static bool SafeSaveName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 100 || name == Join.SaveName) return false;
            if (name[0] == ' ' || name[name.Length - 1] == ' ' || name.IndexOf('.') >= 0) return false;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            foreach (char c in name) if (char.IsControl(c)) return false;
            return Encoding.UTF8.GetByteCount(name) <= 120; // the game keeps the name in a FixedString128Bytes
        }

        /// <summary>Host, main thread: the game's save thread ended without success; nothing to copy.</summary>
        public static void HostSaveFailed(string name)
        {
            HostFailed++;
            Plugin.Write($"save copy: the game could not save '{name}', nothing sent");
        }

        /// <summary>Host, main thread (SaveLoadSystem.ProcessSave prefix): the game finished writing a save.</summary>
        public static void HostSaved(string name, bool auto)
        {
            if (string.IsNullOrEmpty(name) || name == Join.SaveName) return;
            HostSaves++; LastHostSave = name;
            string why = null;
            if (!Features.On(Feature)) why = "feature off";
            else if (Plugin.Net == null || !Plugin.Net.Connected) why = "no guest connected";
            else if (!HostSnapshotSystem.GuestReady || Join.GuestLeft) why = "the guest is not in the game";
            else if (Path.GetFileName(name) != name) why = "not a plain file name";
            byte[] payload = null, header = null;
            if (why == null)
            {
                try
                {
                    string dir = Join.ProfileDir();
                    payload = ReadShared(Path.Combine(dir, name));
                    header = ReadShared(Path.Combine(dir, name + ".dat"));
                    if (!Starts(payload, 1) || !Starts(header, 2)) why = "not a save of this game";
                    else if ((long)payload.Length + header.Length + 4 > MaxBytes) why = "too large";
                }
                catch (Exception ex) { why = $"{ex.GetType().Name}: {ex.Message}"; }
            }
            if (why != null) { HostSkipped++; Plugin.Write($"save copy: '{name}' not sent ({why})"); return; }
            int id = _nextId++, gen = ReplaySession.LoadGen;
            string host = Peer.Clean(PartnerView.MyName());
            string fault = Plugin.TestMode ? TestFault : "";
            TestFault = "";
            Task.Run(() =>
            {
                try { Ready.Enqueue(Pack(id, gen, name, auto, host, payload, header, fault)); }
                catch (Exception ex) { Plugin.Write($"save copy: '{name}' not sent ({ex.GetType().Name}: {ex.Message})"); }
            });
        }

        /// <summary>Reads a file without blocking the game's own replace of it (its next save).</summary>
        private static byte[] ReadShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length > MaxBytes) throw new InvalidDataException("too large");
                var b = new byte[fs.Length];
                int got = 0, r;
                while (got < b.Length && (r = fs.Read(b, got, b.Length - got)) > 0) got += r;
                if (got != b.Length) throw new EndOfStreamException("file changed while reading");
                return b;
            }
        }

        private static Outgoing Pack(int id, int gen, string name, bool auto, string host, byte[] payload, byte[] header, string fault)
        {
            var raw = new byte[4 + payload.Length + header.Length];
            Buffer.BlockCopy(BitConverter.GetBytes(payload.Length), 0, raw, 0, 4);
            Buffer.BlockCopy(payload, 0, raw, 4, payload.Length);
            Buffer.BlockCopy(header, 0, raw, 4 + payload.Length, header.Length);
            byte[] packed;
            using (var ms = new MemoryStream())
            {
                using (var z = new DeflateStream(ms, CompressionLevel.Fastest, true)) z.Write(raw, 0, raw.Length);
                packed = ms.ToArray();
            }
            string b64 = Convert.ToBase64String(packed);
            int n = Math.Max(1, (b64.Length + Part - 1) / Part);
            if (n > MaxParts) throw new InvalidDataException("too many parts");
            var parts = new string[n];
            for (int i = 0; i < n; i++) parts[i] = b64.Substring(i * Part, Math.Min(Part, b64.Length - i * Part));
            string sha = Sha(raw);
            if (fault == "badsha") sha = Sha(new byte[] { 1, 2, 3 });
            var meta = new JObject
            {
                ["size"] = raw.Length, ["sha"] = sha, ["auto"] = auto, ["host"] = host, ["hostSave"] = Peer.Clean(name),
            };
            return new Outgoing { Id = id, Gen = gen, Name = name, Parts = parts, Meta = meta };
        }

        /// <summary>Host, every frame (HostJoinSystem): send the next part. A newer save replaces one still being sent;
        /// a copy of a world the host has left, or for a guest that left, is dropped.</summary>
        public static void HostTick()
        {
            if (Plugin.Role != Role.Host) { while (Ready.TryDequeue(out _)) { } _sending = null; return; }
            while (Ready.TryDequeue(out var o))
            {
                if (_sending != null) { HostDropped++; Plugin.Write($"save copy: '{_sending.Name}' replaced by the newer save '{o.Name}'"); }
                _sending = o;
            }
            var s = _sending;
            if (s == null) return;
            var net = Plugin.Net;
            string drop = net == null || !net.Connected ? "guest gone"
                : s.Gen != ReplaySession.LoadGen ? "the host went on to another game"
                : Join.GuestLeft || !HostSnapshotSystem.GuestReady ? "the guest left the game" : null;
            if (drop != null) { HostDropped++; Plugin.Write($"save copy: '{s.Name}' dropped ({drop})"); _sending = null; return; }
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _nextSendAt || net.QueuedBytes > 256 * 1024) return;
            _nextSendAt = now + 0.05f;
            var msg = new JObject { ["t"] = "scopy", ["id"] = s.Id, ["i"] = s.Next, ["n"] = s.Parts.Length, ["d"] = s.Parts[s.Next] };
            if (s.Next == 0) msg["meta"] = s.Meta;
            net.Send(Replay.Line(msg));
            if (++s.Next < s.Parts.Length) return;
            HostSent++;
            Plugin.Write($"save copy: '{s.Name}' sent to the guest ({s.Parts.Length} parts, {s.Parts.Sum(p => (long)p.Length) / 1024} KB)");
            _sending = null;
        }

        // ---------------------------------------------------------------- guest

        private class Staged
        {
            public bool Ok, Auto; public string Error, Tmp, Host, HostSave; public int World; public long Bytes;
        }

        private static int _rxId = -1;
        private static string[] _rx;
        private static int _rxGot;
        private static JObject _rxMeta;
        private static readonly ConcurrentQueue<Staged> Results = new ConcurrentQueue<Staged>();
        /// <summary>The copy names of the host world the guest shows now ("" = none yet): [0] manual saves, [1] autosaves.</summary>
        private static readonly string[] _slot = { "", "" };
        private static int _world;
        private static bool _noticedAuto;
        /// <summary>Copies this process wrote (full paths): only those may be updated.</summary>
        private static readonly HashSet<string> Mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Guest, main thread: it loads a (new) host world; the next copies get new names, a copy still on
        /// its way belongs to the old world and is not written.</summary>
        public static void NewWorld()
        {
            _slot[0] = _slot[1] = "";
            _world++;
            _noticedAuto = false;
            _rx = null; _rxId = -1; _rxGot = 0; _rxMeta = null;
            string dir = Join.ProfileDir();
            Task.Run(() => Sweep(dir));
        }

        /// <summary>Test: as after a restart of the game (no copy counts as written by this run).</summary>
        internal static int TestForget()
        {
            int n = Mine.Count;
            Mine.Clear(); _slot[0] = _slot[1] = "";
            return n;
        }

        /// <summary>Temp files a crash left behind (older than ten minutes; a running copy is seconds old).</summary>
        private static void Sweep(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, TempPrefix + "*.tmp*"))
                    if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes > 10) File.Delete(f);
            }
            catch (Exception) { }
        }

        /// <summary>Guest, main thread (Systems.Drain): one part of a copy.</summary>
        public static void Received(JObject msg)
        {
            if (Plugin.Role != Role.Guest) return;
            int id = (int?)msg["id"] ?? -1, i = (int?)msg["i"] ?? -1, n = (int?)msg["n"] ?? -1;
            string d = (string)msg["d"];
            if (id < 0 || n < 1 || n > MaxParts || i < 0 || i >= n || d == null || d.Length > Part) { Refuse("bad part"); return; }
            if (id != _rxId)
            {
                if (_rx != null && _rxGot < _rx.Length) Plugin.Write($"save copy: copy {_rxId} incomplete ({_rxGot}/{_rx.Length} parts), replaced by {id}");
                _rxId = id; _rx = new string[n]; _rxGot = 0; _rxMeta = null;
            }
            if (_rx == null) return; // the rest of a copy that was refused or belongs to the world before
            if (_rx.Length != n) { Refuse("part count changed"); _rx = null; return; }
            if (i == 0) _rxMeta = msg["meta"] as JObject;
            if (_rx[i] == null) _rxGot++;
            _rx[i] = d;
            if (_rxGot < n) return;
            var parts = _rx; var meta = _rxMeta;
            _rx = null;
            if (meta == null) { Refuse("no description part"); return; }
            if (!Features.On(Feature)) { GuestDropped++; Plugin.Write("save copy: received, not written (feature off)"); return; }
            string host = Peer.Clean((string)meta["host"] ?? "");
            if (host == "") host = Peer.Name;
            int world = _world;
            string dir = Join.ProfileDir();
            Task.Run(() => Results.Enqueue(Stage(dir, parts, meta, host, world)));
        }

        private static void Refuse(string why)
        {
            GuestRefused++; LastRefusal = why;
            Plugin.Write($"save copy refused: {why}; nothing written");
        }

        /// <summary>Background thread: check the copy completely, then write it into two temp files.</summary>
        private static Staged Stage(string dir, string[] parts, JObject meta, string host, int world)
        {
            var r = new Staged { Host = host, World = world, Auto = (bool?)meta["auto"] ?? false, HostSave = (string)meta["hostSave"] ?? "" };
            string tmp = null;
            try
            {
                long size = (long?)meta["size"] ?? -1;
                string sha = (string)meta["sha"] ?? "";
                if (size < 4 + 2 * (Magic.Length + 2) || size > MaxBytes) throw new InvalidDataException($"size {size} out of range");
                byte[] packed;
                try { packed = Convert.FromBase64String(string.Concat(parts)); }
                catch (FormatException) { throw new InvalidDataException("not base64"); }
                var raw = new byte[size];
                using (var z = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress))
                {
                    int got = 0, n;
                    while (got < raw.Length && (n = z.Read(raw, got, raw.Length - got)) > 0) got += n;
                    if (got != raw.Length || z.ReadByte() >= 0) throw new InvalidDataException("size does not match");
                }
                if (!string.Equals(Sha(raw), sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("checksum does not match");
                int plen = BitConverter.ToInt32(raw, 0);
                if (plen < Magic.Length + 2 || plen > raw.Length - 4 - (Magic.Length + 2)) throw new InvalidDataException("bad payload length");
                var payload = new byte[plen];
                var header = new byte[raw.Length - 4 - plen];
                Buffer.BlockCopy(raw, 4, payload, 0, plen);
                Buffer.BlockCopy(raw, 4 + plen, header, 0, header.Length);
                if (!Starts(payload, 1) || !Starts(header, 2)) throw new InvalidDataException("not a save of this game");
                Directory.CreateDirectory(dir);
                tmp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllBytes(tmp, payload);
                File.WriteAllBytes(tmp + ".dat", header);
                r.Tmp = tmp; r.Bytes = raw.Length - 4; r.Ok = true;
            }
            catch (Exception ex)
            {
                r.Ok = false;
                r.Error = ex is InvalidDataException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
                if (tmp != null) DeleteTemp(tmp);
            }
            return r;
        }

        private static void DeleteTemp(string tmp)
        {
            try { File.Delete(tmp); } catch (Exception) { }
            try { File.Delete(tmp + ".dat"); } catch (Exception) { }
        }

        /// <summary>Guest, every frame (GuestJoinRunner): copies the background check finished.</summary>
        public static void GuestTick()
        {
            while (Results.TryDequeue(out var r))
            {
                if (!r.Ok) { Refuse(r.Error); continue; }
                try { Finish(r); }
                catch (Exception ex) { Refuse($"could not write the copy ({ex.GetType().Name}: {ex.Message})"); }
                finally { DeleteTemp(r.Tmp); }
            }
        }

        /// <summary>Guest, main thread: name the checked copy and move its two files in place.</summary>
        private static void Finish(Staged r)
        {
            if (r.World != _world) { GuestDropped++; Plugin.Write("save copy: arrived after the guest went on to another game, not written"); return; }
            string dir = Path.GetDirectoryName(r.Tmp);
            int slot = r.Auto ? 1 : 0;
            string name = _slot[slot];
            string path = name != "" ? Path.Combine(dir, name) : null;
            bool update = path != null && Mine.Contains(path);
            if (!update)
            {
                name = FreeName(dir, BaseName(r.Host, DateTime.Now) + (r.Auto ? " Auto" : ""));
                path = Path.Combine(dir, name);
            }
            // header first: the save list only shows a payload file (no extension) whose ".dat" can be read
            Publish(r.Tmp + ".dat", path + ".dat");
            try { Publish(r.Tmp, path); }
            catch (Exception)
            {
                if (!update) try { File.Delete(path + ".dat"); } catch (Exception) { }
                throw;
            }
            Mine.Add(path);
            _slot[slot] = name;
            GuestDone++; LastFile = name;
            Plugin.Write($"save copy: written as '{name}'{(r.Auto ? " (autosave)" : "")}{(update ? " (updated)" : "")}, {r.Bytes / 1024} KB, host save '{r.HostSave}'");
            // a manual save always tells the guest; autosaves only the first time in a host world
            if (r.Auto && _noticedAuto) return;
            if (r.Auto) _noticedAuto = true;
            LastNotice = Txt.SaveCopied.S.Replace("{0}", name);
            CutSkipSync.Notice(LastNotice);
        }

        private static void Publish(string staged, string dest)
        {
            if (File.Exists(dest)) File.Replace(staged, dest, null);
            else File.Move(staged, dest);
        }

        /// <summary>"Co-op &lt;host&gt; yyyy-MM-dd HH-mm": no dots (the save list skips names with an extension), only
        /// characters Windows allows in a file name.</summary>
        internal static string BaseName(string host, DateTime when)
        {
            var sb = new StringBuilder();
            var bad = Path.GetInvalidFileNameChars();
            foreach (char ch in host ?? "")
            {
                if (ch == '.' || ch == '%' || Array.IndexOf(bad, ch) >= 0 || char.IsControl(ch)) sb.Append('_');
                else sb.Append(ch);
                if (sb.Length >= 24) break;
            }
            if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1])) sb.Length--; // no half emoji at the cut
            string h = sb.ToString().Trim();
            return ("Co-op " + (h != "" ? h + " " : "") + when.ToString("yyyy-MM-dd HH-mm", System.Globalization.CultureInfo.InvariantCulture)).Trim();
        }

        /// <summary>The name, or "name (2)", "name (3)" ...: never one that exists already as a save (payload, header,
        /// a save the game is still moving in place) or as a folder.</summary>
        internal static string FreeName(string dir, string name)
        {
            for (int k = 1; k < 1000; k++)
            {
                string n = k == 1 ? name : $"{name} ({k})";
                string p = Path.Combine(dir, n);
                if (!File.Exists(p) && !File.Exists(p + ".dat") && !File.Exists(p + ".pending-payload") && !File.Exists(p + ".pending-header")
                    && !Directory.Exists(p)) return n;
            }
            throw new IOException("no free save name");
        }

        // ---------------------------------------------------------------- shared

        private static bool Starts(byte[] b, byte kind)
        {
            if (b == null || b.Length < Magic.Length + 2) return false;
            for (int i = 0; i < Magic.Length; i++) if (b[i] != Magic[i]) return false;
            return b[Magic.Length] == kind;
        }

        internal static string Sha(byte[] b)
        {
            using (var s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(b)).Replace("-", "");
        }
    }

    /// <summary>Host: the game's save system reports a finished save at the start of its next ProcessSave (the request
    /// still exists, both flags set). Same conditions as the game's own code there: exactly one request, no load
    /// running; with two requests the game waits, and so does this. The guest's own GuestSavePatch on the same method
    /// only acts on the guest.</summary>
    [HarmonyPatch(typeof(Il2CppSystems.SaveLoadSystem), "ProcessSave")]
    internal static class HostSaveCopyPatch
    {
        private static Ecs.Query _q;

        private static void Prefix(Il2CppSystems.SaveLoadSystem __instance)
        {
            if (Plugin.Role != Role.Host) return;
            try
            {
                if (!__instance._saveStarted || !__instance._saveFinished || __instance._loadStarted) return;
                if (_q == null) _q = new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>());
                var em = __instance.EntityManager;
                if (_q.Count(em) != 1) return;
                var req = Ecs.Get<Components.RawComponents.SaveRequest>(em, _q.Single(em));
                string name = req.SaveName.ToString();
                // the game's success flag: a save that threw in its thread has no (complete) files
                if (!__instance._saveSuccessfull) { SaveCopy.HostSaveFailed(name); return; }
                SaveCopy.HostSaved(name, req.IsAutoSave);
            }
            catch (Exception ex) { Guard.Report("HostSaveCopyPatch", ex); }
        }
    }
}
