// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// The scene flags can switch while the previous scene's Update is still running.
// A panel which has not yet been instantiated cannot be under the pointer.
static class InventoryLifetime
{
    public static void Adapt(ModuleDefinition module)
    {
        var refs = module.GetMemberReferences().OfType<MethodReference>().ToArray();
        MethodReference Find(string name) => refs.First(r => r.FullName == name);
        var alive = Find("System.Boolean UnityEngine.Object::op_Implicit(UnityEngine.Object)");
        var warning = Find("System.Void UnityEngine.Debug::LogWarning(System.Object)");
        var frame = Find("System.Int32 UnityEngine.Time::get_frameCount()");
        var owner = module.GetType("UIPartActionControllerInventory");
        var method = owner.Methods.Single(m => m.Name == "UpdateCursorOverPAWs");
        var concat = new MethodReference("Concat", module.TypeSystem.String, module.TypeSystem.String);
        concat.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        concat.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        foreach (var name in new[] { "EVAConstructionModeController", "InventoryPanelController" })
        {
            var site = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
                i.Operand is MethodReference r && r.FullName == "System.Boolean "+name+"::get_Hover()");
            if (site.Previous.OpCode != OpCodes.Ldsfld || site.Previous.Operand is not FieldReference field ||
                field.Name != "Instance" || field.FieldType.FullName != name)
                throw new InvalidDataException("Unexpected hover access in "+name);
            var getter = (MethodReference)site.Operand;
            var guard = new MethodDefinition("HoverIfReady"+name,
                MethodAttributes.Private | MethodAttributes.Static, module.TypeSystem.Boolean);
            guard.Parameters.Add(new ParameterDefinition(getter.DeclaringType));
            owner.Methods.Add(guard);
            var il = guard.Body.GetILProcessor();
            var ready = il.Create(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, alive);
            il.Emit(OpCodes.Brtrue, ready);
            il.Emit(OpCodes.Ldstr, "OpenKSP.Native pending UI "+name+" frame=");
            il.Emit(OpCodes.Call, frame);
            il.Emit(OpCodes.Box, module.TypeSystem.Int32);
            il.Emit(OpCodes.Call, concat);
            il.Emit(OpCodes.Call, warning);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            il.Append(ready);
            il.Emit(OpCodes.Callvirt, getter);
            il.Emit(OpCodes.Ret);
            site.OpCode = OpCodes.Call;
            site.Operand = guard;
        }
    }
}
