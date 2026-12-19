using System.Reflection; using HarmonyLib;
namespace DinaoCoop.Probe
{
    /// <summary>Counts the UI warnings the player sees: price warnings ("not enough resources") and text warnings.
    /// Read with the driver command "warncount".</summary>
    [HarmonyPatch]
    internal static class WarnLog
    {
        internal static int Price, Message; internal static string Last = "";
        static MethodBase TargetMethod() => AccessTools.Method(typeof(UI.New.UIViewManager), "ShowPriceWarnings", new[] { typeof(Components.Structs.PriceBaseData) });
        static void Postfix(bool __result) { Price++; Last = "price " + __result; }
    }

    [HarmonyPatch]
    internal static class WarnMessageLog
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(UI.New.UIViewManager), "ShowWarningMessage");
        static void Postfix(string __0) { WarnLog.Message++; WarnLog.Last = "msg " + __0; }
    }
}
