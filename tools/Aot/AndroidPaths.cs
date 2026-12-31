// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// A desktop player has a KSP_Data directory next to the executable. Android's
// Application.dataPath names the APK itself. Keep the original relative paths.
static class AndroidPaths
{
    const string UnityPath = "System.String UnityEngine.Application::get_dataPath()";
    const string ShimPath = "System.String OpenKSP.PlatformPaths::DataPath()";
    const string ThumbnailPath = "System.String OpenKSP.PlatformPaths::EscapeFilePath(System.String)";
    static IEnumerable<Instruction> Calls(ModuleDefinition module, string name) =>
        module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions)
            .Where(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference called && called.FullName == name);

    public static void Adapt(string directory, ReaderParameters options)
    {
        foreach (var (name, count) in new[] { ("Assembly-CSharp",27), ("Assembly-CSharp-firstpass",1), ("KSPAssets",2) })
        {
            string path = Path.Combine(directory, name+".dll");
            using var source = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(path)), options);
            var module = source.MainModule;
            var calls = Calls(module, UnityPath).ToList();
            if (calls.Count != count || source.Name.HasPublicKey)
                throw new InvalidDataException($"Unexpected {name} path call count {calls.Count} or signed input");
            var app = ((MethodReference)calls.First().Operand).DeclaringType;
            var str = module.TypeSystem.String;
            var getter = new MethodReference("get_persistentDataPath", str, app);
            var concat = new MethodReference("Concat", str, str);
            concat.Parameters.Add(new ParameterDefinition(str));
            concat.Parameters.Add(new ParameterDefinition(str));
            var shim = new TypeDefinition("OpenKSP", "PlatformPaths",
                TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Abstract, module.TypeSystem.Object);
            module.Types.Add(shim);
            var pathMethod = new MethodDefinition("DataPath", MethodAttributes.Static | MethodAttributes.Assembly, str);
            shim.Methods.Add(pathMethod);
            var il = pathMethod.Body.GetILProcessor();
            il.Emit(OpCodes.Call, getter);
            il.Emit(OpCodes.Ldstr, "/KSP/KSP_Data");
            il.Emit(OpCodes.Call, concat);
            il.Emit(OpCodes.Ret);
            foreach (var call in calls) call.Operand = pathMethod;
            if (name == "Assembly-CSharp") AdaptThumbnails(module, shim);
            if (name == "Assembly-CSharp-firstpass") ChineseFallback.ExposeAvailability(module);
            using var buffer = new MemoryStream();
            source.Write(buffer);
            buffer.Position = 0;
            using var output = AssemblyDefinition.ReadAssembly(buffer, options);
            if (Calls(output.MainModule, UnityPath).Any() || Calls(output.MainModule, ShimPath).Count() != count)
                throw new InvalidDataException("Path adaptation mismatch for " + name);
            if (name == "Assembly-CSharp" && Calls(output.MainModule, ThumbnailPath).Count() != 3)
                throw new InvalidDataException("Thumbnail path adaptation mismatch");
            File.WriteAllBytes(path+".tmp",buffer.ToArray());
            File.Move(path+".tmp",path,true);
        }
    }

    // Android UnityWebRequest expects file:///storage/... . Escape each path segment
    // while preserving separators. A literal "%2F" in a filename stays escaped as "%252F".
    static void AdaptThumbnails(ModuleDefinition module, TypeDefinition shim)
    {
        var methods = module.GetType("ShipConstruction").Methods.Where(m => m.Name == "GetThumbnail");
        var sites = methods.SelectMany(m => m.Body.Instructions).Where(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference r && r.FullName == "System.String System.Uri::EscapeDataString(System.String)").ToArray();
        if (sites.Length != 3) throw new InvalidDataException("Unexpected thumbnail URL count");

        var refs = module.GetMemberReferences().OfType<MethodReference>().ToArray();
        var escape = new MethodDefinition("EscapeFilePath", MethodAttributes.Static | MethodAttributes.Assembly,
            module.TypeSystem.String);
        escape.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        shim.Methods.Add(escape);
        var il = escape.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, refs.First(r => r.FullName == "System.String System.IO.Path::GetFullPath(System.String)"));
        il.Emit(OpCodes.Call, (MethodReference)sites[0].Operand);
        il.Emit(OpCodes.Ldstr, "%2F");
        il.Emit(OpCodes.Ldstr, "/");
        il.Emit(OpCodes.Callvirt, refs.First(r => r.FullName == "System.String System.String::Replace(System.String,System.String)"));
        il.Emit(OpCodes.Ret);
        foreach (var site in sites)
        {
            var prefix = site.Previous.Previous;
            if (prefix.OpCode != OpCodes.Ldstr || prefix.Operand as string != "file:///")
                throw new InvalidDataException("Unexpected thumbnail URL prefix");
            prefix.Operand = "file://";
            site.Operand = escape;
        }
    }
}
