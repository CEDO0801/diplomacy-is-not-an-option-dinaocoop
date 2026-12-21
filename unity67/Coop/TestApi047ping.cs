// 0.4.7 (worker "ping", owner's ping wheel idea): test commands for the ping wheel. Test copies only.
//   pwheel                     state: wheel open/button/centre/pick, counters, pings with kind, sounds, language, features
//   pwheel clear               clears counters and the sound log
//   pwheel ray near <x> <z>    the "ray object" (what the game's mouse ray hits) is the building nearest to x z from now on;
//                              the game's ray follows the real mouse, the bot's mouse is virtual
//   pwheel ray none            nothing under the mouse (the parked real mouse must not decide the snap)
//   pwheel ray off             the game's ray again
//   pwheel pick <dx> <dy>      which kind a release at this offset from the wheel centre picks (geometry only)
using System;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace DinaoCoop
{
    internal static class TestApi047ping
    {
        private static string Err(string e) => TestApiExt.Err(e);
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }
        private static Ecs.Query _buildings;

        private static JObject State()
        {
            var pick = PingView.WheelPick;
            var sounds = new JArray();
            foreach (var s in PingView.SoundLog) sounds.Add(s);
            var c = PingView.WheelCentre;
            return new JObject
            {
                ["open"] = PingView.WheelOpen, ["btn"] = PingView.WheelBtn,
                ["cx"] = Math.Round(c.x, 1), ["cy"] = Math.Round(c.y, 1),
                ["pick"] = pick == null ? "" : pick.Value.ToString(),
                ["opens"] = PingView.WheelOpens, ["cancels"] = PingView.WheelCancels, ["sent"] = PingView.WheelSent,
                ["blocks"] = PingView.Blocks, ["pings"] = PingView.TestPings(), ["sounds"] = sounds,
                ["german"] = Loc.German, ["cancelText"] = Txt.PingCancel.S, ["attackText"] = PingView.Text((int)PingKind.Attack),
                ["ray"] = PingView.TestRay == null ? "" : PingView.TestRay.Value.Index + ":" + PingView.TestRay.Value.Version,
                ["fPing"] = Features.On("ping"), ["fWheel"] = Features.On("pingwheel"), ["fMid"] = Features.On("pingwheelmid"),
                ["fSound"] = Features.On("pingsound"), ["version"] = Plugin.Version, ["role"] = Plugin.Role.ToString(),
            };
        }

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0 || a[0] != "pwheel") return null;
            if (a.Length == 1) return Ok(State());
            switch (a[1])
            {
                case "clear":
                    PingView.WheelOpens = PingView.WheelCancels = PingView.WheelSent = 0;
                    PingView.SoundLog.Clear();
                    return Ok(State());
                case "pick":
                {
                    if (a.Length < 4) return Err("pwheel pick <dx> <dy>");
                    var keep = PingView.WheelCentre;
                    PingView.WheelCentre = Vector3.zero;
                    var k = PingView.PickAt(new Vector3(TestApiExt.F(a[2]), TestApiExt.F(a[3]), 0));
                    PingView.WheelCentre = keep;
                    return Ok(new JObject { ["pick"] = k == null ? "" : k.Value.ToString() });
                }
                case "ray":
                {
                    if (a.Length > 2 && a[2] == "off") { PingView.TestRay = null; return Ok(State()); }
                    if (a.Length > 2 && a[2] == "none") { PingView.TestRay = Entity.Null; return Ok(State()); }
                    if (a.Length < 5 || a[2] != "near") return Err("pwheel ray near <x> <z> | none | off");
                    var at = new float2(TestApiExt.F(a[3]), TestApiExt.F(a[4]));
                    _buildings ??= new Ecs.Query(Ecs.RO<BuildingBaseM>(), Ecs.RO<LocalTransform>());
                    Entity best = Entity.Null; float bd = float.MaxValue; float3 bp = default;
                    foreach (var e in _buildings.Entities(em))
                    {
                        var p = Ecs.Get<LocalTransform>(em, e).Position;
                        float d = math.distance(new float2(p.x, p.z), at);
                        if (d < bd) { bd = d; best = e; bp = p; }
                    }
                    if (best == Entity.Null) return Err("no building");
                    PingView.TestRay = best;
                    var o = State();
                    o["bx"] = Math.Round(bp.x, 2); o["bz"] = Math.Round(bp.z, 2); o["dist"] = Math.Round(bd, 2);
                    return Ok(o);
                }
                default: return Err("pwheel [clear | ray near <x> <z> | ray none | ray off | pick <dx> <dy>]");
            }
        }

        internal static string Menu(string[] a) => null;
    }
}
