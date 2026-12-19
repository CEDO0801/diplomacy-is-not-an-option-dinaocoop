using System;
using System.Collections.Generic;
using System.Linq;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.5 test commands (test copies only, DINAO_COOP_TESTMODE=1). The 0.4.3 owner playtest showed that bot tests
    /// which called patched methods directly passed while the real keys and clicks did nothing. These commands go
    /// through the real input path: Input System state events on the keyboard and mouse that the game itself reads
    /// (DNO.Input.PlayerDevices), and UI buttons found on screen.
    ///   rkey state                      devices, focus, background behaviour, what the game's input sees (Esc, Space)
    ///   rkey setup                      test copy only: input also while the window is not focused (IgnoreFocus)
    ///   rkey down|up|tap &lt;Key&gt;          Input System key (Escape, Space, Digit5, Enter, LeftCtrl, V ...)
    ///   rkey hold &lt;Key&gt; &lt;frames&gt;       key down now, up after that many frames
    ///   rtype &lt;digits&gt;                  one key tap per digit, a few frames apart
    ///   rmouse &lt;x&gt; &lt;y&gt;                 mouse position (screen pixels, origin bottom left)
    ///   rclick &lt;x&gt; &lt;y&gt;                 move there, left button down, up a few frames later
    ///   rbuttons [needle]               active UI buttons: name, text, centre on screen, interactable
    ///   rcode                           the join code field: text, focus, rect on screen, keys and clicks it took
    ///   rpeer                           partner name: length, short hash, shown in the status line / page text (never the name)
    ///   rkick ask|ok                    host page: press ENTFERNEN, then WIRKLICH ENTFERNEN? (press hook, real button code)
    ///   rhelpers                        construction helpers (scaffold, pillar, dust) whose building is retired or gone
    /// </summary>
    internal static unsafe class TestApi045
    {
        private static string Err(string e) => TestApiExt.Err(e);
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        private static readonly List<(int frame, string what, Action act)> Queue = new List<(int, string, Action)>();
        private static int _done;

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length > 0 && a[0] == "rhelpers") return Helpers(em);
            return Menu(a);
        }

        internal static string Menu(string[] a)
        {
            if (a.Length == 0) return null;
            switch (a[0])
            {
                case "rkey": return Key(a);
                case "rtype":
                {
                    if (a.Length < 2) return Err("rtype <digits>");
                    int f = Time.frameCount + 1, n = 0;
                    foreach (char c in a[1])
                    {
                        if (c < '0' || c > '9') continue;
                        var k = (UnityEngine.InputSystem.Key)Enum.Parse(typeof(UnityEngine.InputSystem.Key), "Digit" + c);
                        At(f, "down " + k, () => KeyState(k, true));
                        At(f + 3, "up " + k, () => KeyState(k, false));
                        f += 6; n++;
                    }
                    Plugin.Write($"test api: rtype {n} digits queued");
                    return Ok(new JObject { ["n"] = n, ["frames"] = f - Time.frameCount });
                }
                case "rmouse":
                {
                    float x = TestApiExt.F(a[1]), y = TestApiExt.F(a[2]);
                    MouseState(x, y, null);
                    return Ok(new JObject { ["x"] = x, ["y"] = y });
                }
                case "rclick":
                {
                    float x = TestApiExt.F(a[1]), y = TestApiExt.F(a[2]);
                    int f = Time.frameCount;
                    MouseState(x, y, null);
                    At(f + 2, "mouse down", () => MouseState(x, y, true));
                    At(f + 5, "mouse up", () => MouseState(x, y, false));
                    Plugin.Write($"test api: rclick {x:F0} {y:F0} queued");
                    return Ok(new JObject { ["x"] = x, ["y"] = y });
                }
                case "rbuttons": return Buttons(a.Length > 1 ? string.Join(" ", a.Skip(1)) : "");
                case "rcode":
                {
                    var r = CoopMenu.CodeRectGui;
                    return Ok(new JObject { ["text"] = CoopMenu.CodeText, ["focused"] = CoopMenu.CodeFocused, ["keys"] = GuiCompat.CodeKeys,
                        ["clicks"] = GuiCompat.CodeClicks, ["x"] = r.center.x, ["y"] = Screen.height - r.center.y, ["w"] = r.width, ["h"] = r.height,
                        ["shown"] = CoopMenu.CodeRectFrame >= Time.frameCount - 5 });
                }
                case "rpeer":
                {
                    // the name itself is never returned (it is a real Steam name): length, a short hash, where it shows
                    string n = Peer.Name, me = PartnerView.MyName();
                    return Ok(new JObject { ["nameLen"] = n.Length, ["name"] = Hash(n), ["me"] = Hash(Peer.Clean(me)),
                        ["inLine"] = n != "" && (CoopMenu.LineText ?? "").Contains(n), ["inNamed"] = n != "" && (CoopMenu.NamedText ?? "").Contains(n),
                        ["role"] = Plugin.Role.ToString(), ["connected"] = Plugin.Net?.Connected ?? false });
                }
                case "rkick":
                {
                    // W1: the host page's kick button through the page's press hook (IMGUI buttons take OS mouse
                    // events, not Input System events); the press runs the button's own code
                    if (Plugin.Role != Role.Host) return Err("rkick only on the host");
                    if (!CoopMenu.PageOpen) return Err("co-op page not open");
                    string op = a.Length > 1 ? a[1] : "ask";
                    CoopMenu.Press(op == "ok" ? Txt.KickConfirm.De : Txt.Kick.De);
                    return Ok(new JObject { ["press"] = op });
                }
                case "rhelpers": return Err("rhelpers needs the game world");
                default: return null;
            }
        }

        /// <summary>Per frame (Plugin.Update, test mode only): due key and mouse events.</summary>
        internal static void Tick()
        {
            if (Queue.Count == 0) return;
            int f = Time.frameCount;
            for (int i = 0; i < Queue.Count; i++)
            {
                if (Queue[i].frame > f) continue;
                var q = Queue[i]; Queue.RemoveAt(i--);
                try { q.act(); _done++; }
                catch (Exception ex) { Plugin.Write("test api: input event failed (" + q.what + "): " + (ex.InnerException ?? ex).Message); }
            }
        }

        private static string Hash(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            using (var h = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s)), 0, 4).Replace("-", "").ToLowerInvariant();
        }

        private static void At(int frame, string what, Action act) => Queue.Add((frame, what, act));

        private static string Key(string[] a)
        {
            string op = a.Length > 1 ? a[1] : "state";
            if (op == "state") return State();
            if (op == "setup")
            {
                var before = State();
                var st = InputSystem.settings;
                if (st != null) st.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                if (Keyboard.current != null && !Keyboard.current.enabled) InputSystem.EnableDevice(Keyboard.current);
                if (Mouse.current != null && !Mouse.current.enabled) InputSystem.EnableDevice(Mouse.current);
                Plugin.Write("test api: input also without window focus (test copy only)");
                return Ok(new JObject { ["before"] = before, ["after"] = State() });
            }
            if (a.Length < 3) return Err("rkey down|up|tap|hold <Key> [frames]");
            if (!Enum.TryParse(a[2], true, out UnityEngine.InputSystem.Key k) || k == UnityEngine.InputSystem.Key.None) return Err("no key " + a[2]);
            int f = Time.frameCount;
            switch (op)
            {
                case "down": KeyState(k, true); break;
                case "up": KeyState(k, false); break;
                case "tap": KeyState(k, true); At(f + 3, "up " + k, () => KeyState(k, false)); break;
                case "hold":
                {
                    int frames = a.Length > 3 ? int.Parse(a[3]) : 60;
                    KeyState(k, true); At(f + frames, "up " + k, () => KeyState(k, false));
                    break;
                }
                default: return Err("rkey down|up|tap|hold <Key> [frames]");
            }
            Plugin.Write($"test api: rkey {op} {k}");
            return Ok(new JObject { ["key"] = k.ToString(), ["op"] = op, ["frame"] = f });
        }

        private static string State()
        {
            var o = new JObject();
            var kb = Keyboard.current; var m = Mouse.current;
            o["keyboard"] = kb == null ? "none" : kb.enabled ? "enabled" : "disabled";
            o["mouse"] = m == null ? "none" : m.enabled ? "enabled" : "disabled";
            o["focused"] = Application.isFocused;
            o["runInBackground"] = Application.runInBackground;
            try { o["background"] = InputSystem.settings?.backgroundBehavior.ToString() ?? "?"; } catch (Exception ex) { o["background"] = "err " + ex.Message; }
            try { o["gameKeyboardSame"] = DNO.Input.PlayerDevices._keyboard != null && kb != null && DNO.Input.PlayerDevices._keyboard.Pointer == kb.Pointer; } catch (Exception) { o["gameKeyboardSame"] = "?"; }
            try { o["gameEsc"] = DNO.Input.PlayerDevices.GetKey(KeyCode.Escape); o["gameSpace"] = DNO.Input.PlayerDevices.GetKey(KeyCode.Space); } catch (Exception) { }
            try { if (kb != null) { o["esc"] = kb.escapeKey.isPressed; o["space"] = kb.spaceKey.isPressed; } } catch (Exception) { }
            try { if (m != null) { var p = m.position.ReadValue(); o["mx"] = p.x; o["my"] = p.y; o["left"] = m.leftButton.isPressed; } } catch (Exception) { }
            o["queued"] = Queue.Count; o["done"] = _done;
            return o.ToString(Formatting.None);
        }

        private static void KeyState(UnityEngine.InputSystem.Key k, bool down)
        {
            var kb = Keyboard.current ?? throw new InvalidOperationException("no keyboard");
            Write(kb, new (InputControl<float>, float)[] { (kb[k], down ? 1f : 0f) });
        }

        private static void MouseState(float x, float y, bool? left)
        {
            var m = Mouse.current ?? throw new InvalidOperationException("no mouse");
            var list = new List<(InputControl<float>, float)> { (m.position.x, x), (m.position.y, y) };
            if (left.HasValue) list.Add((m.leftButton, left.Value ? 1f : 0f));
            Write(m, list.ToArray());
        }

        /// <summary>A state event with the device's current state, the given controls changed, queued like a real device.</summary>
        private static void Write(InputDevice dev, (InputControl<float> c, float v)[] vals)
        {
            var buf = StateEvent.From(dev, out InputEventPtr ev, Allocator.Temp);
            try
            {
                foreach (var (c, v) in vals)
                {
                    void* p = c.GetStatePtrFromStateEvent(ev);
                    if (p == null) throw new InvalidOperationException("no state for " + c.name);
                    c.WriteValueIntoState(v, p);
                }
                InputSystem.QueueEvent(ev);
            }
            finally { try { buf.Dispose(); } catch (Exception) { } }
        }

        private static string Buttons(string needle)
        {
            var list = new JArray();
            foreach (var b in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Button>())
            {
                if (b == null || !b.isActiveAndEnabled) continue;
                string text = "";
                try { var t = b.GetComponentInChildren<TMPro.TMP_Text>(); if (t != null) text = t.text ?? ""; } catch (Exception) { }
                string path = b.gameObject.name;
                try { var p = b.transform.parent; for (int i = 0; i < 3 && p != null; i++, p = p.parent) path = p.gameObject.name + "/" + path; } catch (Exception) { }
                if (needle != "" && path.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var rt = b.transform.TryCast<RectTransform>();
                if (rt == null) continue;
                var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                rt.GetWorldCorners(corners);
                var canvas = b.GetComponentInParent<Canvas>();
                Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? (canvas.worldCamera ?? Camera.main) : null;
                Vector2 c0 = RectTransformUtility.WorldToScreenPoint(cam, corners[0]), c2 = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
                list.Add(new JObject { ["path"] = path, ["text"] = text.Length > 40 ? text.Substring(0, 40) : text, ["x"] = (c0.x + c2.x) / 2f, ["y"] = (c0.y + c2.y) / 2f,
                    ["w"] = Mathf.Abs(c2.x - c0.x), ["h"] = Mathf.Abs(c2.y - c0.y), ["interactable"] = b.IsInteractable() });
                if (list.Count >= 60) break;
            }
            return Ok(new JObject { ["n"] = list.Count, ["buttons"] = list, ["screenW"] = Screen.width, ["screenH"] = Screen.height });
        }

        /// <summary>B4: helpers whose building is retired (Disabled) or gone and that the game has not marked for removal.</summary>
        private static string Helpers(EntityManager em)
        {
            int total = 0, stale = 0, dying = 0, staleWork = 0;
            var q = new Ecs.Query(Ecs.RO<Components.ConstructionHelper>());
            foreach (var e in q.Entities(em))
            {
                total++;
                if (Ecs.Has<Components.RawComponents.DelayedDestroy>(em, e)) { dying++; continue; }
                var parent = Ecs.Get<Components.ConstructionHelper>(em, e).parentBuilding;
                bool gone = !Ecs.Exists(em, parent);
                bool retired = !gone && Ecs.Has<Disabled>(em, parent);
                if (gone || retired)
                {
                    stale++;
                    if (!gone && Ecs.Has<Components.RawComponents.ConstructionWorkCollector>(em, parent)) staleWork++;
                }
            }
            return Ok(new JObject { ["total"] = total, ["stale"] = stale, ["staleWork"] = staleWork, ["dying"] = dying, ["helperclean"] = Features.On("helperclean") });
        }
    }
}
