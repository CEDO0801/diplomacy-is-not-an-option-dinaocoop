using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using DinaoCoop.Json;
using UnityEngine;
using UnityEngine.UI;

namespace DinaoCoop
{
    /// <summary>
    /// Owner wish after the 0.3.7 playtest: Alt + left click on a research in the research window marks it with a blue
    /// border ("das will ich als nächstes"), and both players see the marks. A second Alt + click removes the mark.
    /// The click is swallowed, so no research starts. Both sides send their whole set with a counter; the higher
    /// counter wins, on a tie the host's set wins. The host repeats its set every 3 s (late join, lost tie).
    /// </summary>
    internal static class ResearchMark
    {
        public static readonly HashSet<int> Marked = new HashSet<int>();
        private static int _seq;
        private static float _nextApply, _resend;
        private static bool On => Features.On("rmark");
        private static float Now => Time.realtimeSinceStartup;
        private static readonly Color Blue = new Color(0.25f, 0.6f, 1f, 1f);
        private const string Frame = "coopResearchMark";

        [HarmonyPatch(typeof(UI.Research.ResearchItemBehaviour), "OnClickCallback")]
        private static class ClickPatch
        {
            private static bool Prefix(UI.Research.ResearchItemBehaviour __instance)
            {
                try
                {
                    if (!On || !PingView.Alt()) return true;
                    int id = Convert.ToInt32(__instance.researchId);
                    bool now = !Marked.Remove(id);
                    if (now) Marked.Add(id);
                    _seq++;
                    Plugin.Write($"research {id} {(now ? "marked" : "unmarked")} (Alt + click), {Marked.Count} marked");
                    Send();
                    _nextApply = 0f;
                    return false;
                }
                catch (Exception e) { Plugin.Write("research mark click: " + e.Message); return true; }
            }
        }

        private static void Send()
        {
            if (Plugin.Net == null || !Plugin.Net.Connected) return;
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "rmark", ["s"] = _seq, ["ids"] = new JArray(Marked.OrderBy(x => x)) }));
        }

        /// <summary>Main thread (Drain): the partner's set.</summary>
        public static void Received(JObject m)
        {
            if (!On) return;
            int s = (int)m["s"];
            var ids = ((JArray)m["ids"]).Select(x => (int)x).ToList();
            bool tieHostWins = s == _seq && Plugin.Role == Role.Guest;
            if (s < _seq || (s == _seq && !tieHostWins)) return;
            if (s == _seq && Marked.SetEquals(ids)) return;
            _seq = s;
            Marked.Clear();
            foreach (var i in ids) Marked.Add(i);
            Plugin.Write($"research marks from the partner: {string.Join(",", ids)}");
            _nextApply = 0f;
        }

        /// <summary>Every frame, both roles: repeat (host) and draw the frames while the window is open.</summary>
        public static void Tick()
        {
            if (!On) return;
            try
            {
                if (Plugin.Role == Role.Host && _seq > 0 && Now > _resend) { _resend = Now + 3f; Send(); }
                if (Now < _nextApply) return;
                _nextApply = Now + 0.25f;
                if (!Il2CppSystems.GameStateSystems.GameState.UIState.researchWindowOpened) return;
                foreach (var item in UnityEngine.Object.FindObjectsOfType<UI.Research.ResearchItemBehaviour>())
                    Show(item.transform, Marked.Contains(Convert.ToInt32(item.researchId)));
            }
            catch (Exception e) { if (_errors++ < 5) Plugin.Write("research mark tick: " + e.Message); }
        }

        private static int _errors;

        /// <summary>Driver/test: the ids whose frame is visible right now.</summary>
        public static List<int> Visible()
        {
            var r = new List<int>();
            foreach (var item in UnityEngine.Object.FindObjectsOfType<UI.Research.ResearchItemBehaviour>())
            {
                var f = item.transform.Find(Frame);
                if (f != null && f.gameObject.activeSelf) r.Add(Convert.ToInt32(item.researchId));
            }
            r.Sort();
            return r;
        }

        private static void Show(Transform item, bool on)
        {
            var f = item.Find(Frame);
            if (f == null)
            {
                if (!on) return;
                f = MakeFrame(item);
            }
            if (f.gameObject.activeSelf != on) f.gameObject.SetActive(on);
            if (on) f.SetAsLastSibling();
        }

        // four thin bars just outside the item's rect; no raycasts, so clicks still reach the button
        private static Transform MakeFrame(Transform item)
        {
            // 0.4.0 (IL2CPP): Il2Cpp types for the constructor; a wrapper is cast with Cast<T>(), not a C# cast
            var go = new GameObject(Frame, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>() }));
            var rt = go.transform.Cast<RectTransform>();
            rt.SetParent(item, false);
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(-5f, -5f); rt.offsetMax = new Vector2(5f, 5f);
            const float t = 7f;
            Bar(rt, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -t), Vector2.zero);   // top
            Bar(rt, new Vector2(0, 0), new Vector2(1, 0), Vector2.zero, new Vector2(0, t));    // bottom
            Bar(rt, new Vector2(0, 0), new Vector2(0, 1), Vector2.zero, new Vector2(t, 0));    // left
            Bar(rt, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-t, 0), Vector2.zero);   // right
            return go.transform;
        }

        private static void Bar(RectTransform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            var go = new GameObject("bar", new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>(), Il2CppInterop.Runtime.Il2CppType.Of<Image>() }));
            var rt = go.transform.Cast<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = aMin; rt.anchorMax = aMax; rt.offsetMin = oMin; rt.offsetMax = oMax;
            var img = go.GetComponent<Image>();
            img.color = Blue;
            img.raycastTarget = false;
        }
    }
}
