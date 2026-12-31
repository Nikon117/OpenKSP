// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// CoroutineHost can outlive a detached engine. A destroyed AudioSource still
// has a managed wrapper, so use Unity's lifetime check on every resumption.
static class FxLifetime
{
    const string Alive = "System.Boolean UnityEngine.Object::op_Implicit(UnityEngine.Object)";

    static MethodDefinition Fade(ModuleDefinition module) =>
        module.GetType("FXGroup").NestedTypes.Single(t => t.Name == "<VolumeFade>d__31")
              .Methods.Single(m => m.Name == "MoveNext" && m.ReturnType.MetadataType == MetadataType.Boolean);

    public static void Adapt(ModuleDefinition module)
    {
        var move = Fade(module);
        var body = move.Body;
        var source = move.DeclaringType.Fields.Single(f =>
            f.Name == "audioSource" && f.FieldType.FullName == "UnityEngine.AudioSource");
        var state = move.DeclaringType.Fields.Single(f =>
            f.Name == "<>1__state" && f.FieldType.MetadataType == MetadataType.Int32);
        var alive = module.GetMemberReferences().OfType<MethodReference>().Single(m => m.FullName == Alive);
        var start = body.Instructions[0];
        if (body.HasExceptionHandlers || start.OpCode != OpCodes.Ldarg_0 ||
            start.Next.OpCode != OpCodes.Ldfld || start.Next.Operand != state)
            throw new InvalidDataException("Unexpected FXGroup.VolumeFade state machine");

        var il = body.GetILProcessor();
        il.InsertBefore(start, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(start, il.Create(OpCodes.Ldfld, source));
        il.InsertBefore(start, il.Create(OpCodes.Call, alive));
        il.InsertBefore(start, il.Create(OpCodes.Brtrue_S, start));
        // Match the iterator's completed state and let RunAndDispose finish normally.
        il.InsertBefore(start, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(start, il.Create(OpCodes.Ldc_I4_M1));
        il.InsertBefore(start, il.Create(OpCodes.Stfld, state));
        il.InsertBefore(start, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(start, il.Create(OpCodes.Ret));
        Verify(module);
    }

    public static void Verify(ModuleDefinition module)
    {
        var body = Fade(module).Body;
        var code = body.Instructions;
        var prefix = new[] { Code.Ldarg_0, Code.Ldfld, Code.Call, Code.Brtrue_S, Code.Ldarg_0,
                             Code.Ldc_I4_M1, Code.Stfld, Code.Ldc_I4_0, Code.Ret, Code.Ldarg_0, Code.Ldfld };
        var calls = code.Where(i => i.OpCode == OpCodes.Callvirt)
                        .Select(i => (MethodReference)i.Operand).ToArray();
        if (body.HasExceptionHandlers ||
            !code.Take(prefix.Length).Select(i => i.OpCode.Code).SequenceEqual(prefix) ||
            code[1].Operand is not FieldReference { Name: "audioSource" } ||
            code[2].Operand is not MethodReference { FullName: Alive } ||
            code[3].Operand != code[9] || code[6].Operand != code[10].Operand ||
            code[6].Operand is not FieldReference { Name: "<>1__state" } ||
            calls.Any(m => m.DeclaringType.FullName != "UnityEngine.AudioSource") ||
            !calls.Select(m => m.Name).SequenceEqual(new[] {
                "get_volume", "set_volume", "get_isPlaying", "set_volume", "Stop" }))
            throw new InvalidDataException("Invalid FXGroup.VolumeFade lifetime check");
    }
}
