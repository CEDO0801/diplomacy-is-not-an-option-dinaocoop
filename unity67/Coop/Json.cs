// Json.cs (0.4.0 port, owner: port chat). Managed stand-in for the part of Newtonsoft.Json.Linq the mod uses.
// Why: under IL2CPP the game's Newtonsoft.Json is an interop wrapper (Il2Cpp objects, no managed foreach), and a second
// managed Newtonsoft.Json with the same assembly name cannot be loaded next to it. Parsing uses System.Text.Json (part of
// the .NET runtime BepInEx 6 brings); writing is done here, in Newtonsoft's style (compact with Formatting.None).
// Shared file: helpers do not edit it. Same names as Newtonsoft (JToken, JObject, JArray, JValue, JProperty, JTokenType,
// Formatting), so old code only changes its using line to "using DinaoCoop.Json;".
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DinaoCoop.Json
{
    public enum JTokenType { None, Object, Array, Integer, Float, String, Boolean, Null, Property }
    public enum Formatting { None, Indented }

    public abstract class JToken : IEnumerable<JToken>
    {
        public abstract JTokenType Type { get; }
        public JToken Parent { get; internal set; }

        public virtual JToken this[object key]
        {
            get => throw new InvalidOperationException($"Cannot access child value on {GetType().Name}.");
            set => throw new InvalidOperationException($"Cannot set child value on {GetType().Name}.");
        }

        public virtual IEnumerable<JToken> Children() => Enumerable.Empty<JToken>();
        IEnumerator<JToken> IEnumerable<JToken>.GetEnumerator() => Children().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => Children().GetEnumerator();

        public JToken First => Children().FirstOrDefault();
        public JToken Last => Children().LastOrDefault();
        public bool HasValues => Children().Any();

        public T Value<T>() => Conv.To<T>(this);
        public T Value<T>(object key) { var t = this[key]; return t == null ? default : t.Value<T>(); }
        public T ToObject<T>() => Conv.To<T>(this);
        public abstract JToken DeepClone();

        public string ToString(Formatting f) { var sb = new StringBuilder(); Writer.Write(this, sb, f == Formatting.Indented, 0); return sb.ToString(); }
        public override string ToString() => ToString(Formatting.Indented);

        public static bool DeepEquals(JToken a, JToken b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return a?.Type == JTokenType.Null || b?.Type == JTokenType.Null ? (a ?? b).Type == JTokenType.Null : false;
            return a.ToString(Formatting.None) == b.ToString(Formatting.None);
        }

        public static JToken Parse(string json) => Reader.Parse(json);

        public static JToken FromObject(object o)
        {
            switch (o)
            {
                case null: return JValue.CreateNull();
                case JToken t: return t;
                case string s: return new JValue(s);
                case bool b: return new JValue(b);
                case float f: return new JValue(f);
                case double d: return new JValue(d);
                case decimal m: return new JValue((double)m);
                case ulong u: return new JValue(u);
                case Enum e: return new JValue(Convert.ToInt64(e, CultureInfo.InvariantCulture));
                case sbyte or byte or short or ushort or int or uint or long: return new JValue(Convert.ToInt64(o, CultureInfo.InvariantCulture));
                case IDictionary dict:
                {
                    var jo = new JObject();
                    foreach (DictionaryEntry kv in dict) jo[Convert.ToString(kv.Key, CultureInfo.InvariantCulture)] = FromObject(kv.Value);
                    return jo;
                }
                case IEnumerable en:
                {
                    var ja = new JArray();
                    foreach (var x in en) ja.Add(FromObject(x));
                    return ja;
                }
                default: return new JValue(o.ToString());
            }
        }

        internal JToken Attach(JToken parent)
        {
            var t = Parent != null ? DeepClone() : this; // Newtonsoft copies a token that already has a parent
            t.Parent = parent;
            return t;
        }

        // conversions to the token (assignments like o["t"] = "x")
        public static implicit operator JToken(string v) => new JValue(v);
        public static implicit operator JToken(bool v) => new JValue(v);
        public static implicit operator JToken(int v) => new JValue(v);
        public static implicit operator JToken(uint v) => new JValue(v);
        public static implicit operator JToken(long v) => new JValue(v);
        public static implicit operator JToken(ulong v) => new JValue(v);
        public static implicit operator JToken(short v) => new JValue(v);
        public static implicit operator JToken(byte v) => new JValue(v);
        public static implicit operator JToken(float v) => new JValue(v);
        public static implicit operator JToken(double v) => new JValue(v);
        public static implicit operator JToken(bool? v) => v.HasValue ? new JValue(v.Value) : JValue.CreateNull();
        public static implicit operator JToken(int? v) => v.HasValue ? new JValue(v.Value) : JValue.CreateNull();
        public static implicit operator JToken(long? v) => v.HasValue ? new JValue(v.Value) : JValue.CreateNull();
        public static implicit operator JToken(ulong? v) => v.HasValue ? new JValue(v.Value) : JValue.CreateNull();
        public static implicit operator JToken(float? v) => v.HasValue ? new JValue(v.Value) : JValue.CreateNull();
        public static implicit operator JToken(double? v) => v.HasValue ? new JValue(v.Value) : JValue.CreateNull();

        // conversions from the token ((int)o["x"]); a missing token gives null for nullable/string and throws otherwise
        public static explicit operator string(JToken t) => t == null || t.Type == JTokenType.Null ? null : Conv.Str(t);
        public static explicit operator bool(JToken t) => Conv.To<bool>(Need(t));
        public static explicit operator int(JToken t) => Conv.To<int>(Need(t));
        public static explicit operator uint(JToken t) => Conv.To<uint>(Need(t));
        public static explicit operator long(JToken t) => Conv.To<long>(Need(t));
        public static explicit operator ulong(JToken t) => Conv.To<ulong>(Need(t));
        public static explicit operator short(JToken t) => Conv.To<short>(Need(t));
        public static explicit operator byte(JToken t) => Conv.To<byte>(Need(t));
        public static explicit operator float(JToken t) => Conv.To<float>(Need(t));
        public static explicit operator double(JToken t) => Conv.To<double>(Need(t));
        public static explicit operator bool?(JToken t) => t == null || t.Type == JTokenType.Null ? null : Conv.To<bool>(t);
        public static explicit operator int?(JToken t) => t == null || t.Type == JTokenType.Null ? null : Conv.To<int>(t);
        public static explicit operator long?(JToken t) => t == null || t.Type == JTokenType.Null ? null : Conv.To<long>(t);
        public static explicit operator ulong?(JToken t) => t == null || t.Type == JTokenType.Null ? null : Conv.To<ulong>(t);
        public static explicit operator float?(JToken t) => t == null || t.Type == JTokenType.Null ? null : Conv.To<float>(t);
        public static explicit operator double?(JToken t) => t == null || t.Type == JTokenType.Null ? null : Conv.To<double>(t);

        static JToken Need(JToken t) => t ?? throw new ArgumentNullException(nameof(t), "JSON value missing");
    }

    public class JValue : JToken
    {
        readonly JTokenType _type;
        public object Value { get; }
        public override JTokenType Type => _type;

        public JValue(string v) { Value = v; _type = v == null ? JTokenType.Null : JTokenType.String; }
        public JValue(bool v) { Value = v; _type = JTokenType.Boolean; }
        public JValue(long v) { Value = v; _type = JTokenType.Integer; }
        public JValue(ulong v) { Value = v <= long.MaxValue ? (object)(long)v : v; _type = JTokenType.Integer; }
        public JValue(float v) { Value = v; _type = JTokenType.Float; }
        public JValue(double v) { Value = v; _type = JTokenType.Float; }
        JValue(object v, JTokenType t) { Value = v; _type = t; }

        public static JValue CreateNull() => new JValue(null, JTokenType.Null);
        public override JToken DeepClone() => new JValue(Value, _type);
        // Newtonsoft: a JValue's ToString() is the raw value ("0", not "\"0\""); ChoiceSync/CutSkipSync compare mission ids with it
        public override string ToString() => Conv.Str(this) ?? "";
    }

    public class JProperty : JToken
    {
        public string Name { get; }
        public JToken Value { get; set; }
        public JProperty(string name, JToken value) { Name = name; Value = value; }
        public override JTokenType Type => JTokenType.Property;
        public override IEnumerable<JToken> Children() { if (Value != null) yield return Value; }
        public override JToken DeepClone() => new JProperty(Name, Value?.DeepClone());
    }

    public class JObject : JToken, IEnumerable<KeyValuePair<string, JToken>>
    {
        readonly List<string> _keys = new();
        readonly Dictionary<string, JToken> _map = new();
        public override JTokenType Type => JTokenType.Object;
        public int Count => _keys.Count;
        public IEnumerable<string> Keys => _keys;

        public JObject() { }
        public JObject(JObject other) { foreach (var k in other._keys) this[k] = other._map[k]?.DeepClone(); }

        public JToken this[string name]
        {
            get => _map.TryGetValue(name, out var t) ? t : null;
            set
            {
                var v = (value ?? JValue.CreateNull()).Attach(this);
                if (!_map.ContainsKey(name)) _keys.Add(name);
                _map[name] = v;
            }
        }
        public override JToken this[object key]
        {
            get => this[key as string ?? throw new ArgumentException("JObject key must be a string")];
            set => this[key as string ?? throw new ArgumentException("JObject key must be a string")] = value;
        }

        public void Add(string name, JToken value)
        {
            if (_map.ContainsKey(name)) throw new ArgumentException($"Property {name} already exists.");
            this[name] = value;
        }
        public bool Remove(string name)
        {
            if (!_map.Remove(name, out var t)) return false;
            _keys.Remove(name);
            if (t != null) t.Parent = null;
            return true;
        }
        public bool ContainsKey(string name) => _map.ContainsKey(name);
        public bool TryGetValue(string name, out JToken value) => _map.TryGetValue(name, out value);
        public JProperty Property(string name) => _map.TryGetValue(name, out var t) ? new JProperty(name, t) : null;
        public IEnumerable<JProperty> Properties() => _keys.Select(k => new JProperty(k, _map[k]));
        public override IEnumerable<JToken> Children() => Properties();
        public new IEnumerator<KeyValuePair<string, JToken>> GetEnumerator()
        {
            foreach (var k in _keys.ToList()) yield return new KeyValuePair<string, JToken>(k, _map[k]);
        }
        IEnumerator<KeyValuePair<string, JToken>> IEnumerable<KeyValuePair<string, JToken>>.GetEnumerator() => GetEnumerator();

        public override JToken DeepClone() => new JObject(this);
        public static new JObject Parse(string json) => Reader.Parse(json) as JObject ?? throw new FormatException("JSON is not an object");
    }

    public class JArray : JToken, IList<JToken>
    {
        readonly List<JToken> _items = new();
        public override JTokenType Type => JTokenType.Array;
        public int Count => _items.Count;
        public bool IsReadOnly => false;

        public JArray() { }
        public JArray(JArray other) { foreach (var t in other._items) Add(t.DeepClone()); }
        public JArray(params object[] content) { foreach (var c in content) Add(c); }

        public JToken this[int i] { get => _items[i]; set => _items[i] = (value ?? JValue.CreateNull()).Attach(this); }
        public override JToken this[object key]
        {
            get => this[key is int i ? i : throw new ArgumentException("JArray index must be an int")];
            set => this[key is int i ? i : throw new ArgumentException("JArray index must be an int")] = value;
        }

        public void Add(JToken item) => _items.Add((item ?? JValue.CreateNull()).Attach(this));
        /// <summary>Newtonsoft semantics: an IEnumerable that is not a string or token adds each element.</summary>
        public void Add(object content)
        {
            if (content is JToken t) { Add(t); return; }
            if (content is IEnumerable en && !(content is string) && !(content is IDictionary)) { foreach (var x in en) Add(FromObject(x)); return; }
            Add(FromObject(content));
        }
        public void Insert(int index, JToken item) => _items.Insert(index, (item ?? JValue.CreateNull()).Attach(this));
        public bool Remove(JToken item) { bool ok = _items.Remove(item); if (ok) item.Parent = null; return ok; }
        public void RemoveAt(int index) { _items[index].Parent = null; _items.RemoveAt(index); }
        public void Clear() { foreach (var t in _items) t.Parent = null; _items.Clear(); }
        public bool Contains(JToken item) => _items.Contains(item);
        public int IndexOf(JToken item) => _items.IndexOf(item);
        public void CopyTo(JToken[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);
        public override IEnumerable<JToken> Children() => _items;
        public new IEnumerator<JToken> GetEnumerator() => _items.GetEnumerator();
        IEnumerator<JToken> IEnumerable<JToken>.GetEnumerator() => _items.GetEnumerator();

        public override JToken DeepClone() => new JArray(this);
        public static new JArray Parse(string json) => Reader.Parse(json) as JArray ?? throw new FormatException("JSON is not an array");
    }

    static class Conv
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static string Str(JToken t) => t is JValue v
            ? v.Value switch { null => null, string s => s, bool b => b ? "True" : "False", float f => f.ToString("R", Inv), double d => d.ToString("R", Inv), IFormattable x => x.ToString(null, Inv), var o => o.ToString() }
            : t.ToString(Formatting.None);

        internal static T To<T>(JToken t)
        {
            var type = typeof(T);
            if (typeof(JToken).IsAssignableFrom(type)) return (T)(object)t;
            var u = Nullable.GetUnderlyingType(type);
            if (t == null || t.Type == JTokenType.Null)
            {
                if (u != null || !type.IsValueType) return default;
                throw new InvalidCastException($"Cannot convert null JSON value to {type.Name}");
            }
            var target = u ?? type;
            if (target == typeof(string)) return (T)(object)Str(t);
            if (t is not JValue jv) throw new InvalidCastException($"Cannot convert {t.Type} to {target.Name}");
            object v = jv.Value;
            if (v is string s)
            {   // Newtonsoft also accepts numbers and bools written as strings
                if (target == typeof(bool)) return (T)(object)bool.Parse(s);
                if (target.IsEnum) return (T)Enum.Parse(target, s, true);
                v = double.Parse(s, NumberStyles.Float, Inv);
            }
            if (target.IsEnum) return (T)Enum.ToObject(target, Convert.ToInt64(v, Inv));
            if (target == typeof(bool)) return (T)(object)Convert.ToBoolean(v, Inv);
            if (target == typeof(float)) return (T)(object)(v is float f ? f : Convert.ToSingle(v, Inv));
            if (target == typeof(double)) return (T)(object)(v is float f2 ? (double)f2 : Convert.ToDouble(v, Inv));
            return (T)Convert.ChangeType(v, target, Inv);
        }
    }

    static class Writer
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void Write(JToken t, StringBuilder sb, bool indent, int depth)
        {
            switch (t)
            {
                case null: sb.Append("null"); break;
                case JObject o:
                {
                    if (o.Count == 0) { sb.Append("{}"); break; }
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in o)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        if (indent) NewLine(sb, depth + 1);
                        Str(sb, kv.Key);
                        sb.Append(indent ? ": " : ":");
                        Write(kv.Value, sb, indent, depth + 1);
                    }
                    if (indent) NewLine(sb, depth);
                    sb.Append('}');
                    break;
                }
                case JArray a:
                {
                    if (a.Count == 0) { sb.Append("[]"); break; }
                    sb.Append('[');
                    for (int i = 0; i < a.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        if (indent) NewLine(sb, depth + 1);
                        Write(a[i], sb, indent, depth + 1);
                    }
                    if (indent) NewLine(sb, depth);
                    sb.Append(']');
                    break;
                }
                case JProperty p: Str(sb, p.Name); sb.Append(':'); Write(p.Value, sb, indent, depth); break;
                case JValue v:
                    switch (v.Value)
                    {
                        case null: sb.Append("null"); break;
                        case string s: Str(sb, s); break;
                        case bool b: sb.Append(b ? "true" : "false"); break;
                        case float f: Num(sb, f.ToString("R", Inv), float.IsFinite(f)); break;
                        case double d: Num(sb, d.ToString("R", Inv), double.IsFinite(d)); break;
                        case IFormattable x: sb.Append(x.ToString(null, Inv)); break;
                        default: Str(sb, v.Value.ToString()); break;
                    }
                    break;
            }
        }

        /// <summary>Floats always carry a '.' or exponent (Newtonsoft writes 1.0, so they parse back as Float).
        /// NaN and Infinity are written as strings, which keeps the output valid JSON; the float cast parses them back.</summary>
        static void Num(StringBuilder sb, string s, bool finite)
        {
            if (!finite) { Str(sb, s); return; }
            sb.Append(s);
            if (s.IndexOfAny(new[] { '.', 'E', 'e' }) < 0) sb.Append(".0");
        }

        static void NewLine(StringBuilder sb, int depth) { sb.Append("\r\n"); sb.Append(' ', depth * 2); }

        static void Str(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", Inv));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    static class Reader
    {
        static readonly System.Text.Json.JsonDocumentOptions Opt = new() { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip, MaxDepth = 256 };

        internal static JToken Parse(string json)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json, Opt);
            return From(doc.RootElement);
        }

        static JToken From(System.Text.Json.JsonElement e)
        {
            switch (e.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                {
                    var o = new JObject();
                    foreach (var p in e.EnumerateObject()) o[p.Name] = From(p.Value); // duplicate keys: last wins, like Newtonsoft
                    return o;
                }
                case System.Text.Json.JsonValueKind.Array:
                {
                    var a = new JArray();
                    foreach (var x in e.EnumerateArray()) a.Add(From(x));
                    return a;
                }
                case System.Text.Json.JsonValueKind.String: return new JValue(e.GetString());
                case System.Text.Json.JsonValueKind.True: return new JValue(true);
                case System.Text.Json.JsonValueKind.False: return new JValue(false);
                case System.Text.Json.JsonValueKind.Number:
                {
                    string raw = e.GetRawText();
                    if (raw.IndexOfAny(new[] { '.', 'e', 'E' }) < 0)
                    {
                        if (e.TryGetInt64(out long l)) return new JValue(l);
                        if (e.TryGetUInt64(out ulong u)) return new JValue(u);
                    }
                    return new JValue(e.GetDouble());
                }
                default: return JValue.CreateNull();
            }
        }
    }
}
