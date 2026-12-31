// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// Adapt only the Unity key queries. KSP still resolves bindings, control locks,
// docking modes and the alternate named-key path in ExtendedInput.
static class ExtendedKeys
{
    public static void Adapt(ModuleDefinition module)
    {
        const int insert = 277, capsLock = 301;
        var input = module.GetType("ExtendedInput")
            ?? throw new InvalidDataException("Missing ExtendedInput");
        var frame = module.GetMemberReferences().OfType<MethodReference>()
            .First(r => r.FullName == "System.Int32 UnityEngine.Time::get_frameCount()");
        var keyboard = module.ModuleReferences.Single(r => r.Name == "keyboard");
        const MethodAttributes flags = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig;
        var read = new MethodDefinition("OpenKSPReadKey", flags | MethodAttributes.PInvokeImpl, module.TypeSystem.Int32)
        {
            ImplAttributes = MethodImplAttributes.PreserveSig,
            PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl | PInvokeAttributes.NoMangle,
                "OpenKSPReadKey", keyboard)
        };
        foreach (var arg in new[] { "keyCode", "phase", "frame" })
            read.Parameters.Add(new ParameterDefinition(arg, ParameterAttributes.None, module.TypeSystem.Int32));

        // DetectKeyDown also polls GetKeyDown and GetKey when rebinding controls.
        // Snapshot the original calls before adding the pass-through methods.
        var calls = input.Methods.Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions.Select(i => (Method: m.Name, Site: i)))
            .Where(p => p.Site.OpCode == OpCodes.Call && p.Site.Operand is MethodReference r &&
                r.DeclaringType.FullName == "UnityEngine.Input").ToArray();
        input.Methods.Add(read);
        foreach (var (name, phase) in new[] { ("GetKey", 0), ("GetKeyDown", 1), ("GetKeyUp", 2) })
        {
            var sites = calls.Where(p => ((MethodReference)p.Site.Operand).FullName ==
                $"System.Boolean UnityEngine.Input::{name}(UnityEngine.KeyCode)").ToArray();
            if (sites.Length != (phase == 2 ? 1 : 2) || sites.Count(p => p.Method == name) != 1 ||
                sites.Any(p => p.Method != name && p.Method != "DetectKeyDown"))
                throw new InvalidDataException("Unexpected ExtendedInput calls to " + name);
            var unity = (MethodReference)sites[0].Site.Operand;
            var query = new MethodDefinition("OpenKSP" + name, flags, module.TypeSystem.Boolean);
            query.Parameters.Add(new ParameterDefinition(unity.Parameters[0].ParameterType));
            input.Methods.Add(query);
            var il = query.Body.GetILProcessor();
            var special = il.Create(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, capsLock);
            il.Emit(OpCodes.Beq, special);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, insert);
            il.Emit(OpCodes.Beq, special);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, unity);
            il.Emit(OpCodes.Ret);
            il.Append(special);
            il.Emit(OpCodes.Ldc_I4, phase);
            il.Emit(OpCodes.Call, frame);
            il.Emit(OpCodes.Call, read);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Cgt_Un);
            il.Emit(OpCodes.Ret);
            foreach (var site in sites) site.Site.Operand = query;
        }
    }
}
