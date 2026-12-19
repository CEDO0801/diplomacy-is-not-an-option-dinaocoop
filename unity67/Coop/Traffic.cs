using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DinaoCoop
{
    /// <summary>
    /// Measurement only (0.3.6 step 1): bytes and messages sent, per message kind, and inside the unit stream per
    /// record part. Read with the driver ("coopui traffic [reset]") and logged every 15 s.
    /// </summary>
    internal static class Traffic
    {
        private static readonly object Lock = new object();
        private static readonly Dictionary<string, long[]> Kinds = new Dictionary<string, long[]>(); // bytes, messages
        public static readonly string[] PartNames = { "header", "ids", "new", "pos", "posfull", "rot", "rotfull", "anim", "hp", "state", "gone" };
        public static readonly long[] Parts = new long[11];
        public static readonly string[] WhyNames = { "pos:error", "pos:refresh", "rot", "anim", "hp", "state", "new", "deferred" };
        public static readonly long[] Why = new long[8];
        public static long Frames;
        private static DateTime _since = DateTime.UtcNow;

        public static void Add(byte type, byte[] payload, int length)
        {
            string k = type == Transport.Snap ? "units" : type == Transport.MirrorFrame ? "mirror"
                : type == Transport.Json ? "json:" + JsonType(payload, length) : "bin:" + (char)type;
            lock (Lock)
            {
                if (!Kinds.TryGetValue(k, out var v)) Kinds[k] = v = new long[2];
                v[0] += length; v[1]++;
            }
        }

        /// <summary>The "t" field of a JSON message (first occurrence), without parsing it.</summary>
        private static string JsonType(byte[] p, int len)
        {
            int n = Math.Min(len, 200);
            string head = Encoding.UTF8.GetString(p, 0, n);
            int i = head.IndexOf("\"t\":\"", StringComparison.Ordinal);
            if (i < 0) return "?";
            int j = head.IndexOf('"', i + 5);
            return j < 0 ? "?" : head.Substring(i + 5, j - i - 5);
        }

        public static string Report(bool reset)
        {
            lock (Lock)
            {
                double secs = Math.Max(0.001, (DateTime.UtcNow - _since).TotalSeconds);
                long total = Kinds.Values.Sum(v => v[0]);
                var sb = new StringBuilder();
                sb.Append($"secs={secs:F1} total={total / 1024.0 / secs:F1}KB/s");
                foreach (var kv in Kinds.OrderByDescending(x => x.Value[0]).Take(14))
                    sb.Append($"; {kv.Key}={kv.Value[0] / 1024.0 / secs:F2}KB/s,{kv.Value[1] / secs:F0}/s");
                sb.Append(" | unit parts");
                for (int i = 0; i < Parts.Length; i++) if (Parts[i] > 0) sb.Append($"; {PartNames[i]}={Parts[i] / 1024.0 / secs:F2}KB/s");
                sb.Append(" | records");
                for (int i = 0; i < Why.Length; i++) if (Why[i] > 0) sb.Append($"; {WhyNames[i]}={Why[i] / secs:F0}/s");
                sb.Append($" | frames={Frames / secs:F0}/s");
                if (reset)
                {
                    Kinds.Clear(); Array.Clear(Parts, 0, Parts.Length); Array.Clear(Why, 0, Why.Length); Frames = 0;
                    _since = DateTime.UtcNow;
                }
                return sb.ToString();
            }
        }
    }
}
