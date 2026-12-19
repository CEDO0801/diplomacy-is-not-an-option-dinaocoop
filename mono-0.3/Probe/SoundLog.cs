using System.Reflection; using HarmonyLib;
namespace DinaoCoop.Probe
{
    /// <summary>Counts the action sounds the game plays (Audio.AudioManager.PlayActionSound: build, destroy, flag ...).
    /// Read with the driver command "soundcount".</summary>
    [HarmonyPatch]
    internal static class SoundLog
    {
        internal static int Count, Build; internal static string Last = "";
        static MethodBase TargetMethod() => AccessTools.Method(typeof(Audio.AudioManager), "PlayActionSound");
        static void Postfix(Audio.ActionAudioEventType __0)
        {
            Count++; Last = __0.ToString();
            if (__0 == Audio.ActionAudioEventType.SmallBuild || __0 == Audio.ActionAudioEventType.MediumBuild || __0 == Audio.ActionAudioEventType.BigBuild) Build++;
        }
    }
}
