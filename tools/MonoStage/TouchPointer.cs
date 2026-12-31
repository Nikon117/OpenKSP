// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// Preserve the public API, including calls made from unmodified plug-ins.
// Unity 2019's Mono player registers these icalls by type and short name.
// A private ABI-equivalent overload keeps the original native sample available.
static class TouchPointer
{
    const string Target = "OpenKSP.TouchLayer.Pointer";
    static readonly (string from, string to)[] InputMethods = {
        ("get_mousePosition", "Position"), ("get_mouseScrollDelta", "Wheel"),
        ("GetMouseButton", "Button"), ("GetMouseButtonDown", "Button"), ("GetMouseButtonUp", "Button"),
        ("GetAxis", "Axis"), ("GetAxisRaw", "Axis")
    };
    static readonly (string from, string to)[] UiMethods = {
        ("get_touchCount", "UiCount"), ("get_touchSupported", "UiTouch"), ("get_mousePresent", "UiMouse")
    };

    static TypeDefinition Type(ModuleDefinition m, bool ui) =>
        m.GetType(ui ? "UnityEngine.EventSystems.BaseInput" : "UnityEngine.Input");

    public static void Adapt(ModuleDefinition m, string touchPath, bool ui)
    {
        using var lib = ModuleDefinition.ReadModule(touchPath);
        var type = Type(m, ui);
        foreach (var (from, to) in ui ? UiMethods : InputMethods)
        {
            var method = type.Methods.Single(x => x.Name == from && x.IsPublic);
            var filter = m.ImportReference(lib.GetType(Target).Methods.Single(x => x.Name == to && x.IsStatic));
            if (method.ReturnType.FullName != filter.ReturnType.FullName)
                throw new InvalidDataException(method.FullName);
            if (method.HasBody)
            {
                if (method.Parameters.Count != 0 || filter.Parameters.Count != 1)
                    throw new InvalidDataException(method.FullName);
                var il = method.Body.GetILProcessor();
                var ret = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
                ret.OpCode = OpCodes.Call;
                ret.Operand = filter;
                il.Append(Instruction.Create(OpCodes.Ret));
                continue;
            }
            bool button = to == "Button";
            if (!method.IsStatic || !method.IsInternalCall || method.Parameters.Single().ParameterType.MetadataType !=
                (button ? MetadataType.Int32 : MetadataType.String) || filter.Parameters.Count != (button ? 3 : 2))
                throw new InvalidDataException(method.FullName);
            var native = new MethodDefinition(from, MethodAttributes.Private | MethodAttributes.Static |
                MethodAttributes.HideBySig, method.ReturnType) { ImplAttributes = method.ImplAttributes };
            native.Parameters.Add(new ParameterDefinition(button ? m.TypeSystem.UInt32 : m.TypeSystem.Object));
            type.Methods.Add(native);
            method.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;
            method.Body = new MethodBody(method);
            var code = method.Body.GetILProcessor();
            code.Emit(OpCodes.Ldarg_0);
            code.Emit(OpCodes.Ldarg_0);
            code.Emit(OpCodes.Call, native);
            if (button) code.Emit(OpCodes.Ldc_I4, from.EndsWith("Down") ? 1 : from.EndsWith("Up") ? 2 : 0);
            code.Emit(OpCodes.Call, filter);
            code.Emit(OpCodes.Ret);
        }
    }

    public static void Verify(ModuleDefinition m, bool ui)
    {
        var type = Type(m, ui);
        foreach (var (from, to) in ui ? UiMethods : InputMethods)
        {
            var method = type.Methods.Single(x => x.Name == from && x.IsPublic);
            if (!method.HasBody || method.Body.Instructions.Count(i => i.OpCode == OpCodes.Call &&
                i.Operand is MethodReference r && r.DeclaringType.FullName == Target && r.Name == to) != 1)
                throw new InvalidDataException("Missing pointer filter " + from);
            if ((to == "Button" || to == "Axis") && !method.Body.Instructions.Any(i =>
                i.Operand is MethodDefinition n && n.IsPrivate && n.IsInternalCall && n.Name == from))
                throw new InvalidDataException("Missing physical path " + from);
        }
    }
}
