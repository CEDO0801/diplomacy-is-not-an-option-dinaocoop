using System;
using System.Runtime.InteropServices;
using SettingsRef = Components.SingletonComponents.CurrentSettingsSingletonManagedWrapper;
using Native = Il2CppInterop.Runtime.IL2CPP;

namespace DinaoCoop
{
    // ANALYSE-par2a "z14s Rest" #138/#140: the interop getter/setter of Nullable<SandboxOverride> is broken
    // (null box -> NRE, or a value box read as Nullable). Read the embedded bytes directly, after a layout check.
    internal static class SandboxRaw
    {
        // Nullable offsets: hasValue 0, cheats.immediateConstruction 9, freeConstructionAndTrain 11, freeSpells 13.
        internal const int HasValue = 0, Immediate = 9, FreeBuild = 11, FreeSpells = 13, Size = 176;

        internal static IntPtr SandboxPtr(SettingsRef s)
        {
            if (s == null || IntPtr.Size != 8) throw new InvalidOperationException("settings/x64");
            IntPtr Field(IntPtr k, string name)
            {
                if (k == IntPtr.Zero) throw new InvalidOperationException(name);
                var f = Native.il2cpp_class_get_field_from_name(k, name);
                if (f == IntPtr.Zero) throw new InvalidOperationException(name);
                return f;
            }
            int Off(IntPtr f) => checked((int)Native.il2cpp_field_get_offset(f));
            IntPtr TypeOfField(IntPtr f) => Native.il2cpp_class_from_type(Native.il2cpp_field_get_type(f));
            var obj = s.Pointer;
            var k = Native.il2cpp_object_get_class(obj);
            var f0 = Field(k, "sandboxOverride");
            var n = TypeOfField(f0);
            var v = Field(n, "value");
            var cheats = Field(TypeOfField(v), "cheats");
            var ck = TypeOfField(cheats);
            uint align = 0;
            if (Off(f0) != 56 || Off(Field(k, "endlessOverride")) != 232 ||
                Native.il2cpp_class_value_size(n, ref align) != 176 ||
                Off(Field(n, "hasValue")) != 16 || Off(v) != 24 || Off(cheats) != 16 ||
                Off(Field(ck, "immediateConstruction")) != 17 ||
                Off(Field(ck, "freeConstructionAndTrain")) != 19 ||
                Off(Field(ck, "freeSpells")) != 21)
                throw new InvalidOperationException("sandbox layout mismatch");
            return IntPtr.Add(obj, Off(f0));
        }

        internal static bool SpellsFree(SettingsRef s)
        {
            var p = SandboxPtr(s);
            return Marshal.ReadByte(p, HasValue) == 1 && Marshal.ReadByte(p, FreeSpells) != 0;
        }
    }
}
