// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// Unity's Android IME briefly takes window focus. Setting interactable=false
// here would deselect the active name field before TMP receives the input.
static class EditorKeyboard
{
    public static void Adapt(ModuleDefinition module)
    {
        var editor = module.GetType("EditorLogic");
        var driver = module.GetType("EditorDriver");
        var locks = module.GetType("InputLockManager");
        var all = locks.Methods.Single(m => m.FullName == "ControlTypes InputLockManager::SetControlLock(System.String)");
        var masked = locks.Methods.Single(m => m.FullName == "ControlTypes InputLockManager::SetControlLock(ControlTypes,System.String)");
        var bits = module.GetType("ControlTypes").Fields.Single(f => f.Name == "EDITOR_EDIT_NAME_FIELDS");
        var first = all.Body.Instructions.First();
        if (first.OpCode != OpCodes.Ldc_I8 || Convert.ToInt64(bits.Constant) != (1L << 43))
            throw new InvalidDataException("Unexpected editor control flags");
        var focus = driver.Methods.Single(m => m.Name == "OnApplicationFocus");
        var call = focus.Body.Instructions.Single(i => i.OpCode == OpCodes.Call && i.Operand == all);
        if (call.Previous.Operand as string != "EditorDriver_AppFocus")
            throw new InvalidDataException("Unexpected editor control lock");
        var refs = module.GetMemberReferences().OfType<MethodReference>().ToList();
        var alive = refs.First(r => r.FullName == "System.Boolean UnityEngine.Object::op_Implicit(UnityEngine.Object)");
        var keyboard = refs.First(r => r.FullName == "System.Boolean UnityEngine.TouchScreenKeyboard::get_isSupported()");
        var log = refs.First(r => r.FullName == "System.Void UnityEngine.Debug::Log(System.Object)");
        var helper = new MethodDefinition("LockWithAndroidKeyboard",
            MethodAttributes.Static | MethodAttributes.Private, all.ReturnType);
        helper.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        driver.Methods.Add(helper);
        var il = helper.Body.GetILProcessor();
        var normal = il.Create(OpCodes.Ldarg_0);
        var fetch = editor.Fields.Single(f => f.Name == "fetch");
        il.Emit(OpCodes.Call, keyboard);
        il.Emit(OpCodes.Brfalse, normal);
        il.Emit(OpCodes.Ldsfld, fetch);
        il.Emit(OpCodes.Call, alive);
        il.Emit(OpCodes.Brfalse, normal);
        foreach (var name in new[] { "shipNameField", "shipDescriptionField" })
        {
            il.Emit(OpCodes.Ldsfld, fetch);
            il.Emit(OpCodes.Ldfld, editor.Fields.Single(f => f.Name == name));
            il.Emit(OpCodes.Call, alive);
            il.Emit(OpCodes.Brfalse, normal);
        }
        il.Emit(OpCodes.Ldsfld, fetch);
        il.Emit(OpCodes.Callvirt, editor.Methods.Single(m => m.Name == "NameOrDescriptionFocused"));
        il.Emit(OpCodes.Brfalse, normal);
        il.Emit(OpCodes.Ldstr, "OpenKSP.Native editor text field retains input during Android focus change");
        il.Emit(OpCodes.Call, log);
        il.Emit(OpCodes.Ldc_I8, (long)first.Operand & ~Convert.ToInt64(bits.Constant));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, masked);
        il.Emit(OpCodes.Ret);
        il.Append(normal);
        il.Emit(OpCodes.Call, all);
        il.Emit(OpCodes.Ret);
        call.Operand = helper;
    }
}
