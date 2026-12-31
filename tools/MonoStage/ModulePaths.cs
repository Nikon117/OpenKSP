// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// Keep KSP's metadata checks, dependency gates, GameData paths and LoadFrom.
static class ModulePaths
{
    const string Load = "System.Reflection.Assembly System.Reflection.Assembly::LoadFrom(System.String)";
    static bool Calls(Instruction i, string name) =>
        i.OpCode == OpCodes.Call && i.Operand is MethodReference r && r.FullName == name;

    static MethodDefinition Loader(ModuleDefinition module) =>
        module.GetType("AssemblyLoader").NestedTypes.Single(t => t.Name == "LoadedAssembly")
            .Methods.Single(m => m.Name == "Load" && m.HasBody && !m.HasParameters);

    // FileMode.Open alone requests write access, even when only Read follows.
    // Files copied to Android/data by another account may be read-only to the
    // player. Limit the change to the two stock input readers. Keep all writers,
    // plug-in defined file access and reads of the assembly's bytes unchanged.
    static IEnumerable<(MethodDefinition Reader, string Open)> Inputs(ModuleDefinition module)
    {
        yield return (module.GetType("AssemblyLoader").Methods.Single(m =>
            m.FullName == "System.Boolean AssemblyLoader::LoadExternalAssembly(System.String)"),
            "System.Void System.IO.FileStream::.ctor(System.String,System.IO.FileMode)");
        yield return (module.GetType("PartReader").Methods.Single(m =>
            m.FullName == "UnityEngine.GameObject PartReader::Read(UrlDir/UrlFile)"),
            "System.IO.FileStream System.IO.File::Open(System.String,System.IO.FileMode)");
    }

    public static void ReadOnlyInputs(ModuleDefinition module)
    {
        foreach (var (reader, open) in Inputs(module))
        {
            var site = reader.Body.Instructions.Single(i => i.Operand is MethodReference r && r.FullName == open);
            var before = (MethodReference)site.Operand;
            if (site.Previous.OpCode != OpCodes.Ldc_I4_3 ||
                site.OpCode != (before.HasThis ? OpCodes.Newobj : OpCodes.Call) ||
                before.DeclaringType.Scope.Name != "mscorlib")
                throw new InvalidDataException("Unexpected input stream at " + reader.FullName);
            // Do not mutate a shared MemberRef used by other methods.
            var read = new MethodReference(before.Name, before.ReturnType, before.DeclaringType)
                { HasThis = before.HasThis };
            foreach (var argument in before.Parameters)
                read.Parameters.Add(new ParameterDefinition(argument.ParameterType));
            read.Parameters.Add(new ParameterDefinition(
                new TypeReference("System.IO", "FileAccess", module, before.DeclaringType.Scope, true)));
            reader.Body.GetILProcessor().InsertBefore(site, Instruction.Create(OpCodes.Ldc_I4_1));
            site.Operand = read;
        }
    }

    static MethodDefinition Database(ModuleDefinition module) =>
        module.GetType("UrlDir").Methods.Single(m =>
            m.FullName == "System.Void UrlDir::Create(UrlDir,System.IO.DirectoryInfo)");

    // Only the two unfiltered enumerations used to build the stock UrlDir tree.
    // Never redirect DirectoryInfo globally or substitute any paths.
    static IEnumerable<(Instruction Site, string Bridge)> Enumerations(MethodDefinition reader)
    {
        foreach (var (kind, name) in new[] { ("FileInfo", "Files"), ("DirectoryInfo", "Directories") })
        {
            var type = "System.IO." + kind + "[]";
            var source = type + " System.IO.DirectoryInfo::Get" + name + "()";
            var site = reader.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
                i.Operand is MethodReference r && r.FullName == source && r.DeclaringType.Scope.Name == "mscorlib");
            yield return (site, $"{type} OpenKSP.DesktopOrder::{name}({type})");
        }
    }

    public static void OrderDatabase(ModuleDefinition module, string bridgePath)
    {
        using var bridge = ModuleDefinition.ReadModule(bridgePath);
        var helpers = bridge.GetType("OpenKSP.DesktopOrder").Methods;
        var reader = Database(module);
        foreach (var (site, signature) in Enumerations(reader))
        {
            var helper = helpers.Single(m => m.FullName == signature && m.IsPublic && m.IsStatic);
            reader.Body.GetILProcessor().InsertAfter(site, Instruction.Create(
                OpCodes.Call, module.ImportReference(helper)));
        }
    }

    // Inspect the serialized methods independently of the transformation.
    // Compare targets by instruction number, since the read flag moves offsets.
    static IEnumerable<string> InputFlow(MethodDefinition reader, string? readOnlyOpen, bool ordered = false)
    {
        var body = reader.Body;
        var code = body.Instructions.ToList();
        if (ordered)
        {
            foreach (var (site, signature) in Enumerations(reader))
            {
                var call = site.Next;
                if (!Calls(call, signature) ||
                    ((MethodReference)call.Operand).DeclaringType.Scope.Name != "OpenKSP.Bridge" ||
                    !code.Remove(call))
                    throw new InvalidDataException("Unexpected database enumeration " + signature);
            }
        }
        Instruction? adjusted = null;
        if (readOnlyOpen != null)
        {
            string signature = readOnlyOpen[..^1] + ",System.IO.FileAccess)";
            adjusted = code.Single(i => i.Operand is MethodReference r && r.FullName == signature);
            if (adjusted.Previous.OpCode != OpCodes.Ldc_I4_1 || adjusted.Previous.Previous.OpCode != OpCodes.Ldc_I4_3)
                throw new InvalidDataException("Expected FileMode.Open and FileAccess.Read");
            code.Remove(adjusted.Previous);
        }
        int Index(Instruction? instruction)
        {
            if (instruction == null) return code.Count;
            int i = code.IndexOf(instruction);
            return i >= 0 ? i : throw new InvalidDataException("Unexpected branch into input arguments");
        }
        foreach (var local in body.Variables) yield return local.VariableType.FullName;
        foreach (var i in code)
        {
            string? operand = i == adjusted ? readOnlyOpen : i.Operand switch
            {
                Instruction target => Index(target).ToString(),
                Instruction[] targets => string.Join(",", targets.Select(Index)),
                _ => i.Operand?.ToString()
            };
            yield return i.OpCode.Name + " " + operand;
        }
        foreach (var h in body.ExceptionHandlers)
            yield return $"{h.HandlerType} {h.CatchType} {Index(h.TryStart)} {Index(h.TryEnd)} " +
                         $"{Index(h.FilterStart)} {Index(h.HandlerStart)} {Index(h.HandlerEnd)}";
    }

    // Compare the full method, including branch targets, against the source
    // assembly. Cecil may change metadata token indices when writing the file.
    public static void Verify(ModuleDefinition module, string source)
    {
        using var original = ModuleDefinition.ReadModule(source);
        if (!InputFlow(Database(module), null, true).SequenceEqual(InputFlow(Database(original), null)))
            throw new InvalidDataException("Unexpected change to KSP's database traversal");
        foreach (var (result, input) in Inputs(module).Zip(Inputs(original)))
            if (!InputFlow(result.Reader, result.Open).SequenceEqual(InputFlow(input.Reader, null)))
                throw new InvalidDataException("Unexpected input code change " + input.Reader.FullName);
        var body = Loader(module).Body;
        var expected = Loader(original).Body;
        var load = body.Instructions.Single(i => Calls(i, Load));
        if (load.Previous.OpCode != OpCodes.Pop || load.Previous.Previous.OpCode != OpCodes.Dup ||
            !Calls(load.Previous.Previous.Previous, "System.String AssemblyLoader/LoadedAssembly::get_path()") ||
            !body.Instructions.Select(i => i.ToString()).SequenceEqual(expected.Instructions.Select(i => i.ToString())) ||
            !body.Variables.Select(v => v.VariableType.FullName).SequenceEqual(expected.Variables.Select(v => v.VariableType.FullName)))
            throw new InvalidDataException("Changed KSP plug-in load path");
    }
}
