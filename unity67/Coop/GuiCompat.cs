using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.0 (Unity 6.7 IL2CPP): IMGUI replacements for members the interop does not offer (read-only GUIStyle
    /// properties, no copy constructor, no hover/active/focused, no GUIStyleState.background, no CalcSize,
    /// no GUI.BeginScrollView/EndScrollView/TextField, no OS font helpers).
    ///
    /// Every native call is resolved once by name through il2cpp_resolve_icall. If the name is missing the
    /// function logs once and returns false/null/default; nothing here throws.
    ///
    /// Sources of the names: all icall strings were found in UnityPlayer.dll (string search, read only);
    /// managed members were checked in BepInEx\interop with AsmResolver. Argument layouts follow the Unity 6
    /// "_Injected" convention (self = native m_Ptr first, struct results as out parameter, UnityEngine.Object
    /// arguments as native m_CachedPtr). The layouts are DERIVED, not checked in the game.
    ///
    /// Use: build styles ONCE (e.g. in a static cache), not every OnGUI frame; Copy() allocates a native style.
    /// </summary>
    public static class GuiCompat
    {
        // ---------- texture fill (z15c3) ----------
        // The full release build (27481567) strips GUI.DrawTexture/GUI.Box and Graphics.DrawTexture, and a GUIStyle
        // background set by icall is not drawn (z15b/c tests). DrawTex draws the quad itself with GL immediate mode on
        // Repaint: material "UI/Default" with the texture (fallback "Hidden/Internal-Colored" with the pixel colour),
        // vertex colour = GUI.color, clipped and offset by our own scroll views (GUIToScreenPoint is stripped too).
        private struct ClipFrame { public Vector2 Origin; public Rect Clip; }
        private static readonly Stack<ClipFrame> _clipStack = new Stack<ClipFrame>();
        private static readonly Dictionary<IntPtr, Material> _texMats = new Dictionary<IntPtr, Material>();
        private static readonly Dictionary<IntPtr, Color> _texCols = new Dictionary<IntPtr, Color>();
        private static Shader _uiShader, _colShader; private static bool _shadersTried; private static int _drawn;
        private static ClipFrame CurClip => _clipStack.Count > 0 ? _clipStack.Peek() : new ClipFrame { Origin = Vector2.zero, Clip = new Rect(0, 0, Screen.width, Screen.height) };
        private static void PushClip(Rect position, Vector2 off)
        {
            var p = CurClip;
            var sr = new Rect(position.x + p.Origin.x, position.y + p.Origin.y, position.width, position.height);
            float x1 = Mathf.Max(sr.xMin, p.Clip.xMin), y1 = Mathf.Max(sr.yMin, p.Clip.yMin);
            float x2 = Mathf.Min(sr.xMax, p.Clip.xMax), y2 = Mathf.Min(sr.yMax, p.Clip.yMax);
            _clipStack.Push(new ClipFrame { Origin = sr.position + off, Clip = Rect.MinMaxRect(x1, y1, Mathf.Max(x1, x2), Mathf.Max(y1, y2)) });
        }
        public static void DrawTex(Rect r, Texture2D tex)
        {
            if (tex == null) return;
            var e = Event.current; if (e == null || e.type != EventType.Repaint) return;
            try
            {
                if (!_shadersTried)
                {
                    _shadersTried = true;
                    try { _uiShader = Shader.Find("UI/Default"); } catch (Exception x) { Fail("Shader UI/Default", x); }
                    try { _colShader = Shader.Find("Hidden/Internal-Colored"); } catch (Exception x) { Fail("Shader Internal-Colored", x); }
                    Log($"DrawTex GL: UI/Default {(_uiShader != null)}, Internal-Colored {(_colShader != null)}");
                }
                IntPtr key = tex.Pointer;
                if (_texMats.TryGetValue(key, out Material m) && m != null && _uiShader != null && m.mainTexture != tex) m.mainTexture = tex; // pointer reused
                if (m == null)
                {
                    Color pc = Color.white;
                    if (_uiShader != null) { m = new Material(_uiShader) { hideFlags = HideFlags.HideAndDontSave }; m.mainTexture = tex; }
                    else if (_colShader != null)
                    {
                        m = new Material(_colShader) { hideFlags = HideFlags.HideAndDontSave };
                        try { pc = tex.GetPixel(tex.width / 2, tex.height / 2); } catch { }
                    }
                    if (m == null) { Log("DrawTex GL: no shader, nothing drawn"); return; }
                    _texMats[key] = m; _texCols[key] = pc;
                }
                Color col = GUI.color * _texCols[key];
                var c = CurClip;
                var sr = new Rect(r.x + c.Origin.x, r.y + c.Origin.y, r.width, r.height);
                if (sr.width <= 0f || sr.height <= 0f) return;
                float x1 = Mathf.Max(sr.xMin, c.Clip.xMin), y1 = Mathf.Max(sr.yMin, c.Clip.yMin);
                float x2 = Mathf.Min(sr.xMax, c.Clip.xMax), y2 = Mathf.Min(sr.yMax, c.Clip.yMax);
                if (x2 <= x1 || y2 <= y1) return;
                float u1 = (x1 - sr.xMin) / sr.width, u2 = (x2 - sr.xMin) / sr.width;
                float v1 = 1f - (y1 - sr.yMin) / sr.height, v2 = 1f - (y2 - sr.yMin) / sr.height; // GUI y down, texture v up
                float h = Screen.height;
                GL.PushMatrix();
                GL.LoadPixelMatrix(0f, Screen.width, 0f, h);
                m.SetPass(0);
                GL.Begin(7); // QUADS (constant stripped)
                GL.Color(col);
                GL.TexCoord2(u1, v1); GL.Vertex3(x1, h - y1, 0f);
                GL.TexCoord2(u2, v1); GL.Vertex3(x2, h - y1, 0f);
                GL.TexCoord2(u2, v2); GL.Vertex3(x2, h - y2, 0f);
                GL.TexCoord2(u1, v2); GL.Vertex3(x1, h - y2, 0f);
                GL.End();
                GL.PopMatrix();
                if (_drawn++ == 0) Log($"DrawTex GL: first quad drawn ({(_uiShader != null ? "UI/Default" : "Internal-Colored")})");
            }
            catch (Exception x) { Fail("DrawTex GL", x); }
        }

        // ---------- icall plumbing ----------

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetInt(IntPtr self, int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetInt(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetByte(IntPtr self, byte value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte GetByte(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetFloat(IntPtr self, float value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate float GetFloat(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetPtr(IntPtr self, IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetPtr(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetVec2(IntPtr self, ref Vector2 value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GetVec2(IntPtr self, out Vector2 value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GetColor(IntPtr self, out Color value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CalcSizeFn(IntPtr self, IntPtr content, out Vector2 result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ClipPushFn(ref Rect screenRect, ref Vector2 scrollOffset, ref Vector2 renderOffset, byte resetOffset);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void VoidFn();

        private static readonly Dictionary<string, Delegate> Resolved = new Dictionary<string, Delegate>();
        private static readonly HashSet<string> Logged = new HashSet<string>();

        private static T Icall<T>(string name) where T : Delegate
        {
            if (Resolved.TryGetValue(name, out var known)) return known as T;
            T fn = null;
            try
            {
                var p = IL2CPP.il2cpp_resolve_icall(name);
                if (p != IntPtr.Zero) fn = Marshal.GetDelegateForFunctionPointer<T>(p);
                else Log("icall missing: " + name);
            }
            catch (Exception e) { Log("icall " + name + " failed: " + e.Message); }
            Resolved[name] = fn;
            return fn;
        }

        private static void Log(string line)
        {
            if (!Logged.Add(line)) return;
            try { Plugin.Write("[GuiCompat] " + line); } catch { }
        }

        private static bool Fail(string what, Exception e) { Log(what + " failed: " + e.Message); return false; }

        private static IntPtr Ptr(GUIStyle s) { try { return s == null ? IntPtr.Zero : s.m_Ptr; } catch { return IntPtr.Zero; } }
        private static IntPtr Ptr(GUIStyleState s) { try { return s == null ? IntPtr.Zero : s.m_Ptr; } catch { return IntPtr.Zero; } }
        private static IntPtr Native(UnityEngine.Object o) { try { return o == null ? IntPtr.Zero : o.m_CachedPtr; } catch { return IntPtr.Zero; } }

        private const string S = "UnityEngine.GUIStyle::";
        private const string SS = "UnityEngine.GUIStyleState::";

        private static bool CallInt(GUIStyle s, string icall, int v)
        {
            var p = Ptr(s); if (p == IntPtr.Zero) return false;
            var fn = Icall<SetInt>(S + icall); if (fn == null) return false;
            try { fn(p, v); return true; } catch (Exception e) { return Fail(icall, e); }
        }
        private static bool CallBool(GUIStyle s, string icall, bool v)
        {
            var p = Ptr(s); if (p == IntPtr.Zero) return false;
            var fn = Icall<SetByte>(S + icall); if (fn == null) return false;
            try { fn(p, (byte)(v ? 1 : 0)); return true; } catch (Exception e) { return Fail(icall, e); }
        }
        private static bool CallFloat(GUIStyle s, string icall, float v)
        {
            var p = Ptr(s); if (p == IntPtr.Zero) return false;
            var fn = Icall<SetFloat>(S + icall); if (fn == null) return false;
            try { fn(p, v); return true; } catch (Exception e) { return Fail(icall, e); }
        }

        // ---------- GUIStyle setters (interop has getters only) ----------

        public static bool SetAlignment(GUIStyle s, TextAnchor a) => CallInt(s, "set_alignment_Injected", (int)a);
        public static bool SetWordWrap(GUIStyle s, bool on) => CallBool(s, "set_wordWrap_Injected", on);
        public static bool SetFontStyle(GUIStyle s, FontStyle f) => CallInt(s, "set_fontStyle_Injected", (int)f);
        public static bool SetClipping(GUIStyle s, TextClipping c) => CallInt(s, "set_clipping_Injected", (int)c);
        public static bool SetImagePosition(GUIStyle s, ImagePosition p) => CallInt(s, "set_imagePosition_Injected", (int)p);
        public static bool SetRichText(GUIStyle s, bool on) => CallBool(s, "set_richText_Injected", on);
        public static bool SetStretchWidth(GUIStyle s, bool on) => CallBool(s, "set_stretchWidth_Injected", on);
        public static bool SetFixedHeight(GUIStyle s, float h) => CallFloat(s, "set_fixedHeight_Injected", h);
        public static bool SetFixedWidth(GUIStyle s, float w) => CallFloat(s, "set_fixedWidth_Injected", w);

        /// <summary>fontSize has a normal setter in the interop; this wrapper only keeps call sites uniform.</summary>
        public static bool SetFontSize(GUIStyle s, int size)
        {
            if (s == null) return false;
            try { s.fontSize = size; return true; } catch (Exception e) { return Fail("fontSize", e); }
        }

        /// <summary>null clears the font (style falls back to the skin font).</summary>
        public static bool SetFont(GUIStyle s, Font f)
        {
            var p = Ptr(s); if (p == IntPtr.Zero) return false;
            var fn = Icall<SetPtr>(S + "set_font_Injected"); if (fn == null) return false;
            try { fn(p, Native(f)); return true; } catch (Exception e) { return Fail("set_font", e); }
        }

        public static bool SetContentOffset(GUIStyle s, Vector2 o)
        {
            var p = Ptr(s); if (p == IntPtr.Zero) return false;
            var fn = Icall<SetVec2>(S + "set_contentOffset_Injected"); if (fn == null) return false;
            try { fn(p, ref o); return true; } catch (Exception e) { return Fail("set_contentOffset", e); }
        }

        /// <summary>padding getter exists; RectOffset left/right/top/bottom have managed setters. No icall.</summary>
        public static bool SetPadding(GUIStyle s, int left, int right, int top, int bottom) => SetOffset(s?.padding, left, right, top, bottom);
        public static bool SetMargin(GUIStyle s, int left, int right, int top, int bottom) => SetOffset(s?.margin, left, right, top, bottom);

        private static bool SetOffset(RectOffset r, int left, int right, int top, int bottom)
        {
            if (r == null) return false;
            try { r.left = left; r.right = right; r.top = top; r.bottom = bottom; return true; }
            catch (Exception e) { return Fail("RectOffset", e); }
        }

        // ---------- states ----------

        /// <summary>Unity order of the native state slots: normal 0, hover 1, active 2, focused 3, onNormal 4,
        /// onHover 5, onActive 6, onFocused 7 (from the Unity reference source; checked at runtime for 0 only).</summary>
        public const int Normal = 0, Hover = 1, Active = 2, Focused = 3, OnNormal = 4, OnHover = 5, OnActive = 6, OnFocused = 7;

        private static int _slotCheck; // 0 not yet, 1 ok, -1 mismatch

        /// <summary>State object for a slot. The wrapper keeps the style as source, so the native state is not freed
        /// when the wrapper is collected. Returns null when the slot cannot be reached.</summary>
        public static GUIStyleState State(GUIStyle s, int slot)
        {
            if (s == null || slot < 0 || slot > 7) return null;
            try
            {
                if (slot == Normal) return s.normal;
                if (_slotCheck == 0)
                {
                    var a = s.GetStyleStatePtr(0);
                    var b = Ptr(s.normal);
                    _slotCheck = (a != IntPtr.Zero && a == b) ? 1 : -1;
                    if (_slotCheck < 0) Log("state slot check failed: GetStyleStatePtr(0) != normal.m_Ptr, hover/active/focused disabled");
                }
                if (_slotCheck < 0) return null;
                var ptr = s.GetStyleStatePtr(slot);
                return ptr == IntPtr.Zero ? null : GUIStyleState.GetGUIStyleState(s, ptr);
            }
            catch (Exception e) { Fail("State(" + slot + ")", e); return null; }
        }

        public static GUIStyleState HoverOf(GUIStyle s) => State(s, Hover);
        public static GUIStyleState ActiveOf(GUIStyle s) => State(s, Active);
        public static GUIStyleState FocusedOf(GUIStyle s) => State(s, Focused);

        /// <summary>null removes the background texture.</summary>
        public static bool SetBackground(GUIStyleState st, Texture2D tex)
        {
            var p = Ptr(st); if (p == IntPtr.Zero) return false;
            var fn = Icall<SetPtr>(SS + "set_background_Injected"); if (fn == null) return false;
            try { fn(p, Native(tex)); return true; } catch (Exception e) { return Fail("set_background", e); }
        }

        public static bool SetTextColor(GUIStyleState st, Color c)
        {
            if (st == null) return false;
            try { st.textColor = c; return true; } catch (Exception e) { return Fail("textColor", e); }
        }

        /// <summary>Background and text colour of one slot in one call; either part may be skipped.</summary>
        public static bool SetState(GUIStyle s, int slot, Texture2D background, Color? textColor, bool setBackground = true)
        {
            var st = State(s, slot); if (st == null) return false;
            bool ok = true;
            if (setBackground) ok &= SetBackground(st, background);
            if (textColor.HasValue) ok &= SetTextColor(st, textColor.Value);
            return ok;
        }

        // ---------- copy constructor replacement ----------

        /// <summary>Replacement for new GUIStyle(other): a fresh style (interop ctor) with all known properties
        /// and all 8 states copied through getters/icalls. Not a native Internal_Copy (its argument layout is
        /// unknown, a wrong guess could crash). Missing parts are logged and skipped. Never returns null.</summary>
        public static GUIStyle Copy(GUIStyle other)
        {
            GUIStyle g;
            try { g = new GUIStyle(); }
            catch (Exception e) { Fail("new GUIStyle()", e); return null; }
            if (other == null) return g;
            var src = Ptr(other); var dst = Ptr(g);
            if (src == IntPtr.Zero || dst == IntPtr.Zero) return g;

            try { g.fontSize = other.fontSize; } catch (Exception e) { Fail("copy fontSize", e); }
            try { g.stretchHeight = other.stretchHeight; } catch (Exception e) { Fail("copy stretchHeight", e); }
            CopyPtr(src, dst, "font");
            CopyInt(src, dst, "alignment");
            CopyInt(src, dst, "fontStyle");
            CopyInt(src, dst, "clipping");
            CopyInt(src, dst, "imagePosition");
            CopyByte(src, dst, "wordWrap");
            CopyByte(src, dst, "richText");
            CopyByte(src, dst, "stretchWidth");
            CopyFloat(src, dst, "fixedWidth");
            CopyFloat(src, dst, "fixedHeight");
            CopyVec2(src, dst, "contentOffset");
            try { CopyOffset(other.padding, g.padding); } catch (Exception e) { Fail("copy padding", e); }
            try { CopyOffset(other.margin, g.margin); } catch (Exception e) { Fail("copy margin", e); }
            for (int i = 0; i < 8; i++) CopyState(other, g, i);
            return g;
        }

        private static void CopyInt(IntPtr src, IntPtr dst, string prop)
        {
            var get = Icall<GetInt>(S + "get_" + prop + "_Injected"); var set = Icall<SetInt>(S + "set_" + prop + "_Injected");
            if (get == null || set == null) return;
            try { set(dst, get(src)); } catch (Exception e) { Fail("copy " + prop, e); }
        }
        private static void CopyByte(IntPtr src, IntPtr dst, string prop)
        {
            var get = Icall<GetByte>(S + "get_" + prop + "_Injected"); var set = Icall<SetByte>(S + "set_" + prop + "_Injected");
            if (get == null || set == null) return;
            try { set(dst, get(src)); } catch (Exception e) { Fail("copy " + prop, e); }
        }
        private static void CopyFloat(IntPtr src, IntPtr dst, string prop)
        {
            var get = Icall<GetFloat>(S + "get_" + prop + "_Injected"); var set = Icall<SetFloat>(S + "set_" + prop + "_Injected");
            if (get == null || set == null) return;
            try { set(dst, get(src)); } catch (Exception e) { Fail("copy " + prop, e); }
        }
        private static void CopyPtr(IntPtr src, IntPtr dst, string prop)
        {
            var get = Icall<GetPtr>(S + "get_" + prop + "_Injected"); var set = Icall<SetPtr>(S + "set_" + prop + "_Injected");
            if (get == null || set == null) return;
            try { set(dst, get(src)); } catch (Exception e) { Fail("copy " + prop, e); }
        }
        private static void CopyVec2(IntPtr src, IntPtr dst, string prop)
        {
            var get = Icall<GetVec2>(S + "get_" + prop + "_Injected"); var set = Icall<SetVec2>(S + "set_" + prop + "_Injected");
            if (get == null || set == null) return;
            try { get(src, out var v); set(dst, ref v); } catch (Exception e) { Fail("copy " + prop, e); }
        }
        private static void CopyOffset(RectOffset from, RectOffset to)
        {
            if (from == null || to == null) return;
            to.left = from.left; to.right = from.right; to.top = from.top; to.bottom = from.bottom;
        }
        private static void CopyState(GUIStyle from, GUIStyle to, int slot)
        {
            var a = State(from, slot); var b = State(to, slot);
            var pa = Ptr(a); var pb = Ptr(b);
            if (pa == IntPtr.Zero || pb == IntPtr.Zero) return;
            var getBg = Icall<GetPtr>(SS + "get_background_Injected"); var setBg = Icall<SetPtr>(SS + "set_background_Injected");
            if (getBg != null && setBg != null)
                try { setBg(pb, getBg(pa)); } catch (Exception e) { Fail("copy background " + slot, e); }
            var getCol = Icall<GetColor>(SS + "get_textColor_Injected");
            if (getCol != null)
                try { getCol(pa, out var c); b.textColor = c; } catch (Exception e) { Fail("copy textColor " + slot, e); }
        }

        /// <summary>Replacement for new GUIStyle(from) { … }: Copy() plus the given settings. Build once and cache.</summary>
        public static GUIStyle Make(GUIStyle from, int? fontSize = null, Font font = null, TextAnchor? alignment = null,
            bool? wordWrap = null, FontStyle? fontStyle = null, TextClipping? clipping = null, float? fixedHeight = null,
            Color? textColor = null)
        {
            var g = Copy(from);
            if (g == null) return null;
            if (fontSize.HasValue) SetFontSize(g, fontSize.Value);
            if (font != null) SetFont(g, font);
            if (alignment.HasValue) SetAlignment(g, alignment.Value);
            if (wordWrap.HasValue) SetWordWrap(g, wordWrap.Value);
            if (fontStyle.HasValue) SetFontStyle(g, fontStyle.Value);
            if (clipping.HasValue) SetClipping(g, clipping.Value);
            if (fixedHeight.HasValue) SetFixedHeight(g, fixedHeight.Value);
            if (textColor.HasValue) SetTextColor(g.normal, textColor.Value);
            return g;
        }

        // ---------- measuring and drawing ----------

        /// <summary>Replacement for style.CalcSize(content). Returns Vector2.zero when not available.</summary>
        public static Vector2 CalcSize(GUIStyle s, GUIContent content)
        {
            var p = Ptr(s); if (p == IntPtr.Zero || content == null) return Vector2.zero;
            var fn = Icall<CalcSizeFn>(S + "Internal_CalcSize_Injected"); if (fn == null) return Vector2.zero;
            try { fn(p, IL2CPP.Il2CppObjectBaseToPtr(content), out var v); return v; }
            catch (Exception e) { Fail("CalcSize", e); return Vector2.zero; }
        }

        public static Vector2 CalcSize(GUIStyle s, string text) => CalcSize(s, new GUIContent(text ?? ""));

        /// <summary>Replacement for GUI.Button(Rect, string, GUIStyle) via the GUIContent overload.</summary>
        public static bool Button(Rect r, string text, GUIStyle s)
        {
            try { return GUI.Button(r, new GUIContent(text ?? ""), s); }
            catch (Exception e) { return Fail("Button", e); }
        }

        // ---------- scroll view (GUI.BeginScrollView/EndScrollView are stripped) ----------

        private static readonly Stack<bool> ScrollPushed = new Stack<bool>();

        /// <summary>Simple scroll view: mouse wheel scrolls, content is clipped to <paramref name="position"/>,
        /// no scrollbars are drawn. Draw content in view coordinates afterwards and always call EndScrollView().
        /// Uses the native GUIClip push. If that icall is missing, nothing is pushed, the clamped scroll is still
        /// returned and ScrollClipActive is false: the caller must then offset and cull its rows itself.</summary>
        private static Rect _dragBar;
        private static bool _dragging;

        /// <param name="thumb">If set and the content is taller than the view, a vertical bar of
        /// <paramref name="barWidth"/> px is drawn at the right edge; its thumb can be dragged.</param>
        public static Vector2 BeginScrollView(Rect position, Vector2 scroll, Rect view, Texture2D thumb = null, float barWidth = 12f, float wheelStep = 40f)
        {
            float maxX = Mathf.Max(0f, view.width - position.width);
            float maxY = Mathf.Max(0f, view.height - position.height);
            var bar = new Rect(position.xMax - barWidth, position.y, barWidth, position.height);
            float thumbH = view.height > 0f ? Mathf.Clamp(position.height * position.height / view.height, 20f, position.height) : position.height;
            bool withBar = thumb != null && maxY > 0f;
            try
            {
                var e = Event.current;
                if (e != null && e.type == EventType.ScrollWheel && position.Contains(e.mousePosition))
                {
                    scroll.y += e.delta.y * wheelStep / 3f;
                    e.Use();
                }
                else if (e != null && withBar)
                {
                    if (e.type == EventType.MouseDown && e.button == 0 && bar.Contains(e.mousePosition)) { _dragging = true; _dragBar = bar; }
                    if (_dragging && _dragBar == bar)
                    {
                        if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag)
                        {
                            float free = Mathf.Max(1f, position.height - thumbH);
                            scroll.y = (e.mousePosition.y - position.y - thumbH / 2f) / free * maxY;
                            e.Use();
                        }
                        else if (e.type == EventType.MouseUp) { _dragging = false; e.Use(); }
                    }
                }
            }
            catch (Exception ex) { Fail("scroll input", ex); }
            scroll.x = Mathf.Clamp(scroll.x, 0f, maxX);
            scroll.y = Mathf.Clamp(scroll.y, 0f, maxY);
            if (withBar)
            {
                try
                {
                    if (Event.current != null && Event.current.type == EventType.Repaint)
                    {
                        float ty = position.y + (position.height - thumbH) * (maxY > 0f ? scroll.y / maxY : 0f);
                        GuiCompat.DrawTex(new Rect(bar.x + 2f, ty, Mathf.Max(1f, barWidth - 4f), thumbH), thumb);
                    }
                }
                catch (Exception ex) { Fail("scroll bar", ex); }
            }

            bool pushed = false;
            var push = Icall<ClipPushFn>("UnityEngine.GUIClip::Internal_Push_Injected");
            if (push != null)
            {
                try
                {
                    var r = position;
                    var off = new Vector2(-scroll.x - view.x, -scroll.y - view.y);
                    var render = Vector2.zero;
                    push(ref r, ref off, ref render, 0);
                    pushed = true;
                    PushClip(position, off);
                }
                catch (Exception ex) { Fail("GUIClip push", ex); }
            }
            ScrollPushed.Push(pushed);
            return scroll;
        }

        /// <summary>True while inside a BeginScrollView whose clip push worked.</summary>
        public static bool ScrollClipActive => ScrollPushed.Count > 0 && ScrollPushed.Peek();

        public static void EndScrollView()
        {
            if (ScrollPushed.Count == 0) { Log("EndScrollView without BeginScrollView"); return; }
            if (!ScrollPushed.Pop()) return;
            if (_clipStack.Count > 0) _clipStack.Pop();
            try { GUIClip.Internal_Pop(); } catch (Exception e) { Fail("GUIClip pop", e); }
        }

        // ---------- text field (GUI.TextField is stripped) ----------

        private static int _focusedField = -1;
        private static int _caret, _anchor; // caret and selection start (anchor == caret: no selection)
        private static Texture2D _selTex;

        /// <summary>Left edge of the drawn text (honours left/center/right alignment; the code field is centred).</summary>
        private static float Origin(GUIStyle s, Rect r, string text)
        {
            float pl = s?.padding?.left ?? 0, pr = s?.padding?.right ?? 0;
            float tw = Mathf.Max(0f, CalcSize(s, text).x - pl - pr);
            int col = 0;
            try { col = (int)s.alignment % 3; } catch { }
            return col == 1 ? r.x + pl + (r.width - pl - pr - tw) / 2f : col == 2 ? r.x + r.width - pr - tw : r.x + pl;
        }

        private static int CaretAt(GUIStyle s, Rect r, string text, float mx)
        {
            float x0 = Origin(s, r, text);
            for (int i = 1; i <= text.Length; i++)
            {
                float w = CalcSize(s, text.Substring(0, i)).x - ((s?.padding?.left ?? 0) + (s?.padding?.right ?? 0));
                float wp = i > 1 ? CalcSize(s, text.Substring(0, i - 1)).x - ((s?.padding?.left ?? 0) + (s?.padding?.right ?? 0)) : 0f;
                if (mx < x0 + (w + wp) / 2f) return i - 1;
            }
            return text.Length;
        }

        private static float TextX(GUIStyle s, Rect r, string text, int n)
        {
            float x0 = Origin(s, r, text);
            return n <= 0 ? x0 : x0 + Mathf.Max(0f, CalcSize(s, text.Substring(0, n)).x - ((s?.padding?.left ?? 0) + (s?.padding?.right ?? 0)));
        }

        // Key handling of TextField, moved unchanged (e.shift -> shift, e.Use() -> use(), clipboard read -> readClipboard()) so the
        // test-mode ParityTrial (#135) runs the same code without IMGUI events or the OS clipboard.
        private static string ApplyKey(string text, int maxLength, KeyCode k, char ch,
            bool ctrl, bool shift, Action use, Func<string> readClipboard, ref bool focused)
        {
            int lo = Mathf.Min(_caret, _anchor), hi = Mathf.Max(_caret, _anchor);
            string Cut() { string t = text.Remove(lo, hi - lo); _caret = _anchor = lo; return t; }
            string Insert(string add)
            {
                add = (add ?? "").Replace("\r", "").Replace("\n", "").Replace("\t", "");
                string t = hi > lo ? Cut() : text;
                if (maxLength > 0 && t.Length + add.Length > maxLength) add = add.Substring(0, Math.Max(0, maxLength - t.Length));
                t = t.Insert(_caret, add); _caret += add.Length; _anchor = _caret; return t;
            }
            if (k == KeyCode.Backspace)
            {
                if (hi > lo) text = Cut();
                else if (_caret > 0) { text = text.Remove(_caret - 1, 1); _caret--; _anchor = _caret; }
                use();
            }
            else if (k == KeyCode.Delete)
            {
                if (hi > lo) text = Cut();
                else if (_caret < text.Length) text = text.Remove(_caret, 1);
                use();
            }
            else if (k == KeyCode.LeftArrow || k == KeyCode.RightArrow || k == KeyCode.Home || k == KeyCode.End)
            {
                if (!shift && hi > lo && (k == KeyCode.LeftArrow || k == KeyCode.RightArrow)) _caret = k == KeyCode.LeftArrow ? lo : hi;
                else if (k == KeyCode.LeftArrow) _caret = Math.Max(0, _caret - 1);
                else if (k == KeyCode.RightArrow) _caret = Math.Min(text.Length, _caret + 1);
                else _caret = k == KeyCode.Home ? 0 : text.Length;
                if (!shift) _anchor = _caret;
                use();
            }
            else if (ctrl && k == KeyCode.A) { _anchor = 0; _caret = text.Length; use(); }
            else if (ctrl && (k == KeyCode.C || k == KeyCode.X))
            {
                if (hi > lo) { GUIUtility.systemCopyBuffer = text.Substring(lo, hi - lo); if (k == KeyCode.X) text = Cut(); }
                use();
            }
            else if (ctrl && k == KeyCode.V) { text = Insert(readClipboard()); use(); }
            else if (k == KeyCode.Return || k == KeyCode.KeypadEnter || k == KeyCode.Escape) { _focusedField = -1; focused = false; use(); }
            else if (!ctrl && ch != '\0' && !char.IsControl(ch)) { text = Insert(ch.ToString()); use(); }
            else if (ctrl || ch != '\0') use(); // keep Ctrl+key and stray characters out of the game while typing
            return text;
        }

        internal static string[] ParityTrial(Func<string, string> paste)
        {
            if (!Plugin.TestMode) throw new InvalidOperationException();
            int caret = _caret, anchor = _anchor, field = _focusedField;
            try
            {
                _caret = _anchor = 0;
                string t = "";
                void Key(KeyCode k, char ch = '\0', bool ctrl = false)
                {
                    bool focused = true, used = false;
                    t = ApplyKey(t, 20, k, ch, ctrl, false, () => used = true, () => "56", ref focused);
                    if (!used || !focused) throw new InvalidOperationException("field input");
                }
                foreach (char ch in "124") Key(KeyCode.None, ch);
                var a = t;
                Key(KeyCode.LeftArrow); Key(KeyCode.None, '3');
                var b = t;
                Key(KeyCode.A, ctrl: true); Key(KeyCode.V, ctrl: true);
                var c = t;
                Key(KeyCode.Backspace);
                return new[] { a, b, c, t, paste(" 78 ") };
            }
            finally { _caret = caret; _anchor = anchor; _focusedField = field; }
        }

        /// <summary>Single-line text field (GUI.TextField is stripped). 0.4.1: editing like the 0.3.10 Unity field:
        /// click places the caret, double click selects all, Left/Right/Home/End (Shift selects), Backspace/Delete,
        /// Ctrl+A/C/X/V; Return/Escape/click outside unfocus. Give every field on screen its own <paramref name="id"/>.</summary>
        public static string TextField(Rect r, string text, int maxLength, GUIStyle s, int id = 0)
        {
            text = text ?? "";
            try
            {
                var e = Event.current;
                bool focused = _focusedField == id;
                if (focused) { _caret = Mathf.Clamp(_caret, 0, text.Length); _anchor = Mathf.Clamp(_anchor, 0, text.Length); }
                if (e != null)
                {
                    if (e.type == EventType.MouseDown)
                    {
                        if (r.Contains(e.mousePosition))
                        {
                            int at = CaretAt(s, r, text, e.mousePosition.x);
                            if (!focused) { _focusedField = id; focused = true; _caret = _anchor = at; }
                            else if (e.clickCount >= 2) { _anchor = 0; _caret = text.Length; }
                            else { _caret = at; if (!e.shift) _anchor = at; }
                            e.Use();
                        }
                        else if (focused) { _focusedField = -1; focused = false; }
                    }
                    else if (focused && e.type == EventType.MouseDrag)
                    {
                        _caret = CaretAt(s, r, text, e.mousePosition.x); e.Use();
                    }
                    else if (focused && e.type == EventType.KeyDown)
                    {
                        text = ApplyKey(text, maxLength, e.keyCode, e.character, e.control || e.command,
                                        e.shift, e.Use, () => GUIUtility.systemCopyBuffer, ref focused);
                    }
                }
                if (focused && e != null && e.type == EventType.Repaint)
                {
                    int lo = Mathf.Min(_caret, _anchor), hi = Mathf.Max(_caret, _anchor);
                    float pt = s?.padding?.top ?? 0, ph = Mathf.Max(4f, r.height - pt - (s?.padding?.bottom ?? 0));
                    if (hi > lo)
                    {
                        if (_selTex == null) { _selTex = new Texture2D(1, 1); _selTex.SetPixel(0, 0, new Color(0.3f, 0.5f, 0.9f, 0.45f)); _selTex.Apply(); _selTex.hideFlags = HideFlags.HideAndDontSave; }
                        float x1 = TextX(s, r, text, lo), x2 = TextX(s, r, text, hi);
                        GuiCompat.DrawTex(new Rect(x1, r.y + pt, x2 - x1, ph), _selTex);
                    }
                }
                GUI.Label(r, new GUIContent(text), s);
                if (focused && e != null && e.type == EventType.Repaint && ((int)(Time.realtimeSinceStartup * 2f) % 2 == 0))
                {
                    float cx = TextX(s, r, text, _caret), pt = s?.padding?.top ?? 0;
                    GuiCompat.DrawTex(new Rect(cx, r.y + pt, Mathf.Max(1f, r.height / 26f), Mathf.Max(4f, r.height - pt - (s?.padding?.bottom ?? 0))), Texture2D.whiteTexture);
                }
            }
            catch (Exception ex) { Fail("TextField", ex); }
            return text;
        }

        /// <summary>True when one of the TextField replacements has keyboard focus.</summary>
        public static bool TextFieldFocused => _focusedField >= 0;
        public static bool FieldFocused(int id) => _focusedField == id;

        // 0.4.5 W3 (owner playtest 0.4.3): the owner could not type into the join code field. IMGUI gets its key events
        // from the OS, but this build reads input through the Input System only (0.4.1 #19: Esc often never reached
        // IMGUI), and nothing ever proved typing worked. The code field now also takes focus and keys from the Input
        // System (Inp: the keyboard and mouse the game reads), once per frame; with a keyboard there, IMGUI key events of
        // the focused field are used up so nothing is typed twice. Enter submits.
        private static int _codeFrame = -1;
        private static bool _codeMouseWas;
        /// <summary>Test: keys the code field took from the Input System, and clicks that focused it.</summary>
        public static int CodeKeys, CodeClicks;
        private static readonly KeyCode[] CodeEdit =
            { KeyCode.Backspace, KeyCode.Delete, KeyCode.LeftArrow, KeyCode.RightArrow, KeyCode.Home, KeyCode.End };

        public static string CodeField(Rect r, string text, int maxLength, GUIStyle s, Func<string, string> filter, out bool submit, int id)
        {
            submit = false;
            text = text ?? "";
            var e = Event.current;
            bool kbd = false;
            try { kbd = UnityEngine.InputSystem.Keyboard.current != null || Inp.Virtual; } catch (Exception) { }
            if (e != null && Time.frameCount != _codeFrame)
            {
                _codeFrame = Time.frameCount;
                try { text = CodeInput(r, text, maxLength, filter, ref submit, id); }
                catch (Exception ex) { Fail("CodeField", ex); }
            }
            if (kbd && _focusedField == id && e != null && e.type == EventType.KeyDown) e.Use();
            text = TextField(r, text, maxLength, s, id);
            return filter(text);
        }

        private static string CodeInput(Rect r, string text, int maxLength, Func<string, string> filter, ref bool submit, int id)
        {
            bool mouse = Inp.GetMouseButton(0);
            if (mouse && !_codeMouseWas)
            {
                var p = Inp.mousePosition;
                if (r.Contains(new Vector2(p.x, Screen.height - p.y)))
                {
                    if (_focusedField != id) { _focusedField = id; _caret = _anchor = text.Length; CodeClicks++; }
                }
                else if (_focusedField == id) _focusedField = -1;
            }
            _codeMouseWas = mouse;
            if (_focusedField != id) return text;
            _caret = Mathf.Clamp(_caret, 0, text.Length); _anchor = Mathf.Clamp(_anchor, 0, text.Length);
            bool ctrl = Inp.GetKey(KeyCode.LeftControl) || Inp.GetKey(KeyCode.RightControl);
            bool shift = Inp.GetKey(KeyCode.LeftShift) || Inp.GetKey(KeyCode.RightShift);
            bool focused = true;
            void Key(KeyCode k, char ch)
            {
                text = ApplyKey(text, maxLength, k, ch, ctrl, shift, () => { }, () => filter(GUIUtility.systemCopyBuffer), ref focused);
                CodeKeys++;
            }
            if (!ctrl)
                for (int d = 0; d <= 9; d++)
                    if (Inp.GetKeyDown(KeyCode.Alpha0 + d) || Inp.GetKeyDown(KeyCode.Keypad0 + d)) Key(KeyCode.None, (char)('0' + d));
            foreach (var k in CodeEdit) if (Inp.GetKeyDown(k)) Key(k, '\0');
            if (ctrl) foreach (var k in new[] { KeyCode.A, KeyCode.C, KeyCode.X, KeyCode.V }) if (Inp.GetKeyDown(k)) Key(k, '\0');
            if (Inp.GetKeyDown(KeyCode.Return) || Inp.GetKeyDown(KeyCode.KeypadEnter)) { submit = true; _focusedField = -1; CodeKeys++; }
            return text;
        }

        // ---------- fonts (Font.GetOSInstalledFontNames / CreateDynamicFontFromOSFont are stripped) ----------

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetArrayFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DynFontFn(IntPtr self, IntPtr names, int size);

        /// <summary>Replacement for Font.GetOSInstalledFontNames(). Empty array when not available.</summary>
        public static string[] OSFontNames()
        {
            var fn = Icall<GetArrayFn>("UnityEngine.Font::GetOSInstalledFontNames");
            if (fn == null) return new string[0];
            try
            {
                var p = fn();
                if (p == IntPtr.Zero) return new string[0];
                var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(p);
                var res = new string[arr.Length];
                for (int i = 0; i < res.Length; i++) res[i] = arr[i];
                return res;
            }
            catch (Exception e) { Fail("OSFontNames", e); return new string[0]; }
        }

        /// <summary>Replacement for Font.CreateDynamicFontFromOSFont(name, size): new managed Font object without
        /// native part, then Font::Internal_CreateDynamicFont(self, string[] { name }, size) as Unity's private
        /// Font(string[], int) constructor does. Null when not available.</summary>
        public static Font DynamicFontFromOS(string name, int size)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var fn = Icall<DynFontFn>("UnityEngine.Font::Internal_CreateDynamicFont");
            if (fn == null) return null;
            try
            {
                var obj = IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<Font>.NativeClassPtr);
                var f = new Font(obj);
                var names = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(new[] { name });
                fn(obj, names.Pointer, size);
                if (Native(f) != IntPtr.Zero) return f;
                Log("dynamic font gave no native object: " + name);
            }
            catch (Exception e) { Fail("DynamicFontFromOS", e); }
            return null;
        }

        /// <summary>Loads the first OS font file whose file name (without folder, case-insensitive) matches one of
        /// the given names, e.g. "segoeui.ttf". Uses Font.GetPathsToOSFonts + Font.Internal_CreateFont(font, path)
        /// from the interop. Returns null when nothing matches or loading fails.</summary>
        public static Font FontFromOS(params string[] fileNames)
        {
            try
            {
                var paths = Font.GetPathsToOSFonts();
                if (paths == null) return null;
                foreach (var want in fileNames)
                {
                    for (int i = 0; i < paths.Length; i++)
                    {
                        string p = paths[i];
                        if (p == null) continue;
                        if (!string.Equals(System.IO.Path.GetFileName(p), want, StringComparison.OrdinalIgnoreCase)) continue;
                        var obj = IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<Font>.NativeClassPtr);
                        var f = new Font(obj);
                        Font.Internal_CreateFont(f, p);
                        if (Native(f) != IntPtr.Zero) return f;
                        Log("font load gave no native object: " + p);
                    }
                }
            }
            catch (Exception e) { Fail("FontFromOS", e); }
            return null;
        }
    }
}
