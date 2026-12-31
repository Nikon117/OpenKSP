// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// Only the Android KSP copy receives these calls. Keep both settings pages,
// the settings serializer, display confirmation and application timing intact.
static class DisplaySettings
{
    const string Target = "OpenKSP.ScreenModes";
    const string Current = "KSP.UI.Screens.Settings.Controls.SettingsGraphicsResolution";
    const string Display = "UnityEngine.Screen";
    static MethodDefinition Find(TypeDefinition type, string name) => type.Methods.Single(m => m.Name == name);

    public static void Adapt(ModuleDefinition m, string path)
    {
        using var bridge = ModuleDefinition.ReadModule(path);
        var type = bridge.GetType(Target);
        MethodReference Hook(string name) => m.ImportReference(Find(type, name));
        var settings = m.GetType("GameSettings");
        var width = settings.Fields.Single(f => f.Name == "SCREEN_RESOLUTION_WIDTH");
        var height = settings.Fields.Single(f => f.Name == "SCREEN_RESOLUTION_HEIGHT");
        foreach (var (name, hook) in new[] { ("SetDefaultValues", "Defaults"), ("ParseCfg", "Restore") })
        {
            var method = Find(settings, name);
            var il = method.Body.GetILProcessor();
            // Preserve branch targets at all exits, including missing/corrupt cfg.
            foreach (var ret in method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
            {
                ret.OpCode = OpCodes.Ldsflda;
                ret.Operand = width;
                var arg = Instruction.Create(OpCodes.Ldsflda, height);
                var call = Instruction.Create(OpCodes.Call, Hook(hook));
                il.InsertAfter(ret, arg);
                il.InsertAfter(arg, call);
                il.InsertAfter(call, Instruction.Create(OpCodes.Ret));
            }
            foreach (var i in method.Body.Instructions)
            {
                if (i.OpCode.OperandType != OperandType.ShortInlineBrTarget) continue;
                var op = (OpCode)typeof(OpCodes).GetField(i.OpCode.Code.ToString()[..^2])!.GetValue(null)!;
                if (op.OperandType != OperandType.InlineBrTarget) throw new InvalidDataException(i.ToString());
                i.OpCode = op;
            }
        }
        var delayed = settings.NestedTypes.Single(t => t.Name.StartsWith("<WaitAndSetResolution>"));
        var legacy = m.GetType("VideoSettings");
        foreach (var method in new[] { Find(settings, "ApplySettings"), Find(delayed, "MoveNext"), Find(legacy, "ApplySettings") })
        {
            var call = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference r &&
                r.FullName == "System.Void UnityEngine.Screen::SetResolution(System.Int32,System.Int32,System.Boolean)");
            call.Operand = Hook("Apply");
        }
        foreach (var t in new[] { legacy, m.GetType(Current) })
        {
            var code = Find(t, "GetAvailableResolutions").Body.Instructions;
            foreach (var i in code)
            {
                if (i.OpCode == OpCodes.Call && i.Operand is MethodReference r &&
                    r.DeclaringType.FullName == Display && r.Name == "get_resolutions") i.Operand = Hook("Options");
                // Options already applies KSP's minimum to all scaled choices.
                // Always keep the native fallback on smaller displays.
                if (i.OpCode == OpCodes.Ldc_I4 && (i.Operand is 960 or 720) &&
                    i.Next.OpCode.Code is Code.Blt or Code.Blt_S) i.Operand = 1;
            }
        }
    }

    public static void Verify(ModuleDefinition m)
    {
        var settings = m.GetType("GameSettings");
        var types = new[] { settings, m.GetType(Current), m.GetType("VideoSettings"),
            settings.NestedTypes.Single(t => t.Name.StartsWith("<WaitAndSetResolution>")) };
        var calls = types.SelectMany(t => t.Methods).Where(x => x.HasBody)
            .SelectMany(x => x.Body.Instructions).Where(i => i.OpCode == OpCodes.Call)
            .Select(i => i.Operand).OfType<MethodReference>().ToArray();
        int Count(string n) => calls.Count(r => r.DeclaringType.FullName == Target && r.Name == n);
        if (Count("Options") != 3 || Count("Apply") != 3 || Count("Defaults") != 1 || Count("Restore") != 4 ||
            calls.Any(r => r.DeclaringType.FullName == Display && (r.Name == "SetResolution" || r.Name == "get_resolutions")))
            throw new InvalidDataException("Incomplete Android screen mode hooks");
    }
}
