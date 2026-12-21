using System;
using System.Globalization;
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.1 test commands for the 0.3.10 feature table, one file per group so they can be written side by side.
    /// TestApi asks Handle (game world, main thread, after its own commands) and Menu (no game world). Each group
    /// returns null for a command it does not know. Test copies only (the probe that forwards commands is not shipped).
    /// </summary>
    internal static class TestApiExt
    {
        internal static string Handle(World w, EntityManager em, string[] a)
            => TestApiUi.Handle(w, em, a) ?? TestApiBuild.Handle(w, em, a) ?? TestApiUnits.Handle(w, em, a) ?? TestApiSession.Handle(w, em, a) ?? TestApiParity.Handle(w, em, a) ?? TestApiParity2.Handle(w, em, a) ?? TestApiSteam.Handle(w, em, a) ?? TestApi045.Handle(w, em, a) ?? TestApi046.Handle(w, em, a) ?? TestApiAudio.Handle(w, em, a) ?? TestApi046ui.Handle(w, em, a) ?? TestApiCrash.Handle(w, em, a) ?? TestApi047ping.Handle(w, em, a) ?? TestApi047.Handle(w, em, a) ?? TestApi048.Handle(w, em, a);

        internal static string Menu(string[] a)
            => TestApiUi.Menu(a) ?? TestApiBuild.Menu(a) ?? TestApiUnits.Menu(a) ?? TestApiSession.Menu(a) ?? TestApiParity.Menu(a) ?? TestApiParity2.Menu(a) ?? TestApiSteam.Menu(a) ?? TestApi045.Menu(a) ?? TestApi046.Menu(a) ?? TestApiAudio.Menu(a) ?? TestApi046ui.Menu(a) ?? TestApiCrash.Menu(a) ?? TestApi047ping.Menu(a) ?? TestApi047.Menu(a) ?? TestApi048.Menu(a);

        internal static string Err(string e) => new JObject { ["ok"] = false, ["error"] = e }.ToString(Formatting.None);
        internal static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
    }
}
