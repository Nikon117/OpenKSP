// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// OnDestroy can run after the label's TMP mesh has already been disposed.
// Keep the original stop/reset sequence and both listener removals. Only
// live StopMarquee callers need to draw a new mesh after that reset.
static class MarqueeLifetime
{
    const string Reset = "OpenKSP_ResetMarquee";

    public static void Adapt(ModuleDefinition module)
    {
        var owner = module.GetType("UIMarquee");
        var stop = owner.Methods.Single(m => m.Name == "StopMarquee");
        var destroy = owner.Methods.Single(m => m.Name == "OnDestroy");
        var cleanup = destroy.Body.Instructions.Single(i => i.OpCode == OpCodes.Call && i.Operand == stop);
        var body = stop.Body;
        var instructions = body.Instructions.ToArray();
        var refresh = instructions[^4..];
        if (body.HasVariables || body.HasExceptionHandlers || stop.HasParameters || stop.IsStatic ||
            refresh[0].OpCode != OpCodes.Ldarg_0 || refresh[1].OpCode != OpCodes.Ldfld ||
            refresh[1].Operand is not FieldReference { Name: "targetLabel" } ||
            refresh[2].OpCode != OpCodes.Callvirt || refresh[2].Operand is not MethodReference method ||
            method.FullName != "System.Void TMPro.TMP_Text::ForceMeshUpdate()" ||
            refresh[3].OpCode != OpCodes.Ret)
            throw new InvalidDataException("Unexpected UIMarquee teardown");
        var reset = new MethodDefinition(Reset, MethodAttributes.Private | MethodAttributes.HideBySig,
                                         module.TypeSystem.Void);
        owner.Methods.Add(reset);
        body.Instructions.Clear();
        var il = reset.Body.GetILProcessor();
        foreach (var i in instructions[..^4]) il.Append(i);
        il.Emit(OpCodes.Ret);
        il = body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, reset);
        foreach (var i in refresh) il.Append(i);
        cleanup.Operand = reset;
        Verify(module);
    }

    public static void Verify(ModuleDefinition module)
    {
        var owner = module.GetType("UIMarquee");
        string[] Calls(string name)
        {
            var code = owner.Methods.Single(m => m.Name == name).Body.Instructions;
            foreach (var i in code)
            {
                if ((i.Operand is Instruction jump && !code.Contains(jump)) ||
                    (i.Operand is Instruction[] table && table.Any(t => !code.Contains(t))))
                    throw new InvalidDataException("Marquee jump outside " + name);
            }
            return code.Where(i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt)
                       .Select(i => ((MethodReference)i.Operand).Name).ToArray();
        }
        var normal = Calls("StopMarquee");
        var destroy = Calls("OnDestroy");
        var reset = Calls(Reset);
        if (!normal.SequenceEqual(new[] { Reset, "ForceMeshUpdate" }) ||
            !destroy.SequenceEqual(new[] { Reset, "RemoveListener", "RemoveListener" }) ||
            !reset.Contains("StopCoroutine") || !reset.Contains("set_alignment") ||
            !reset.Contains("set_localPosition") || reset.Contains("ForceMeshUpdate"))
            throw new InvalidDataException("Invalid marquee lifetime");
    }
}
