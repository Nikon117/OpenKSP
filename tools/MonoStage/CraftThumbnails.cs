// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// GetThumbnail returns a clone of craftThumbGeneric before starting the download.
// This is a DXT5 texture. On a DXT target LoadImage requests runtime compression,
// which is not available on all Android GPUs. Keep the exact same clone (the UI
// may already hold it) and change its format only once the PNG is ready.
static class CraftThumbnails
{
    const string Helper = "OpenKSP_LoadCraftPng";
    const string LoadImage = "System.Boolean UnityEngine.ImageConversion::LoadImage(UnityEngine.Texture2D,System.Byte[])";
    const string Resize = "System.Boolean UnityEngine.Texture2D::Resize(System.Int32,System.Int32,UnityEngine.TextureFormat,System.Boolean)";
    const string GetFormat = "UnityEngine.TextureFormat UnityEngine.Texture2D::get_format()";
    const string Coroutine = "System.Collections.IEnumerator ShipConstruction::LoadThumbnail(UnityEngine.Texture2D,System.String)";

    static bool Calls(Instruction i, string name) =>
        i.Operand is MethodReference m && (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && m.FullName == name;

    static MethodDefinition MoveNext(ModuleDefinition module)
    {
        var owner = module.GetType("ShipConstruction");
        var loaders = owner.Methods.Where(m => m.Name == "GetThumbnail").SelectMany(m => m.Body.Instructions);
        if (loaders.Count(i => Calls(i, Coroutine)) != 3)
            throw new InvalidDataException("Unexpected ship thumbnail path count");
        var iterator = owner.NestedTypes.Single(t => t.Name.StartsWith("<LoadThumbnail>d__", StringComparison.Ordinal));
        return iterator.Methods.Single(m => m.Name == "MoveNext");
    }

    public static void Adapt(ModuleDefinition module)
    {
        var move = MoveNext(module);
        var owner = move.DeclaringType;
        var site = move.Body.Instructions.Single(i => Calls(i, LoadImage));
        if (site.Previous.OpCode != OpCodes.Ldloc_2 || site.Previous.Previous.Operand is not FieldReference { Name: "tex" }
            || owner.Methods.Any(m => m.Name == Helper))
            throw new InvalidDataException("Unexpected craft thumbnail decoder");
        var url = owner.Fields.Single(f => f.Name == "url" && f.FieldType.FullName == "System.String");
        var load = (MethodReference)site.Operand;
        var refs = module.GetMemberReferences().OfType<MethodReference>().ToArray();
        MethodReference Ref(string name) => refs.First(m => m.FullName == name);
        var format = Ref(GetFormat);
        var resize = new MethodReference("Resize", module.TypeSystem.Boolean, format.DeclaringType) { HasThis = true };
        foreach (var type in new[] { module.TypeSystem.Int32, module.TypeSystem.Int32, format.ReturnType, module.TypeSystem.Boolean })
            resize.Parameters.Add(new ParameterDefinition(type));

        var decode = new MethodDefinition(Helper, MethodAttributes.Private | MethodAttributes.Static, module.TypeSystem.Boolean);
        foreach (var parameter in load.Parameters) decode.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
        decode.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        owner.Methods.Add(decode);
        var il = decode.Body.GetILProcessor();
        var live = Instruction.Create(OpCodes.Ldarg_0);
        var rgba = Instruction.Create(OpCodes.Ldarg_0);
        var read = Instruction.Create(OpCodes.Ldarg_0);
        var done = Instruction.Create(OpCodes.Ret);
        void Log(string message, string method)
        {
            il.Emit(OpCodes.Ldstr, "[OpenKSP] " + message + " ");
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call, Ref("System.String System.String::Concat(System.String,System.String)"));
            il.Emit(OpCodes.Call, Ref($"System.Void UnityEngine.Debug::{method}(System.Object)"));
        }

        // A dialog can close while its request is in flight.
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, Ref("System.Boolean UnityEngine.Object::op_Implicit(UnityEngine.Object)"));
        il.Emit(OpCodes.Brtrue, live);
        Log("Thumbnail target released before completion", "LogWarning");
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.Append(live);
        il.Emit(OpCodes.Callvirt, format);
        il.Emit(OpCodes.Ldc_I4, 12); // DXT5
        il.Emit(OpCodes.Beq, rgba);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, format);
        il.Emit(OpCodes.Ldc_I4, 10); // DXT1
        il.Emit(OpCodes.Bne_Un, read);
        il.Append(rgba);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, Ref("System.Int32 UnityEngine.Texture::get_width()"));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, Ref("System.Int32 UnityEngine.Texture::get_height()"));
        il.Emit(OpCodes.Ldc_I4_4); // RGBA32, no mipmaps on the original placeholder
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Callvirt, resize);
        il.Emit(OpCodes.Brtrue, read);
        Log("Cannot resize craft thumbnail to RGBA32, trying original decoder", "LogWarning");
        il.Append(read);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, load);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brtrue, done);
        Log("Cannot decode craft thumbnail", "LogError");
        il.Append(done);

        var body = move.Body.GetILProcessor();
        body.InsertBefore(site, Instruction.Create(OpCodes.Ldarg_0));
        body.InsertBefore(site, Instruction.Create(OpCodes.Ldfld, url));
        site.Operand = decode;
        Verify(module);
    }

    public static void Verify(ModuleDefinition module)
    {
        var move = MoveNext(module);
        var decoder = move.DeclaringType.Methods.Single(m => m.Name == Helper);
        var calls = move.Body.Instructions;
        if (calls.Count(i => Calls(i, decoder.FullName)) != 1 || calls.Any(i => Calls(i, LoadImage))
            || decoder.Body.Instructions.Count(i => Calls(i, Resize)) != 1
            || decoder.Body.Instructions.Count(i => Calls(i, LoadImage)) != 1
            || !move.Body.HasExceptionHandlers)
            throw new InvalidDataException("Ship thumbnail decoder or coroutine cleanup mismatch");
    }
}
