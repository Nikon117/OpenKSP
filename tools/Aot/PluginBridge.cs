// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// AOT registration for the single stock GameData assembly already included by the Unity build.
// No stand-in for Steam or any of its native APIs. Third-party plug-ins retain the original loader.
static class PluginBridge
{
    public static void Adapt(ModuleDefinition module, string stage)
    {
        const string filename = "KSPSteamCtrlr.dll";
        var path = Path.Combine(stage,filename);
        var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion ??
            throw new InvalidDataException("No stock controller version");
        using var plugin = AssemblyDefinition.ReadAssembly(path);
        var type = new TypeDefinition("OpenKSP","PluginMetadata",
            TypeAttributes.NotPublic|TypeAttributes.Abstract|TypeAttributes.Sealed,module.TypeSystem.Object);
        module.Types.Add(type);
        var refs = module.GetMemberReferences().OfType<MethodReference>().ToArray();
        MethodReference Find(string name) => refs.First(m=>m.FullName==name);
        var compare=Find("System.Boolean System.String::op_Equality(System.String,System.String)");
        var getName=Find("System.String System.IO.FileSystemInfo::get_Name()");
        var basename=Find("System.String System.IO.Path::GetFileName(System.String)");
        var resolve=Find("System.Reflection.Assembly System.Reflection.Assembly::Load(System.String)");
        var loader = module.GetType("AssemblyLoader");
        var inspect = loader.Methods.Single(m=>m.Name=="LoadPluginInfo");
        var source = inspect.Parameters.Single(p=>p.ParameterType.FullName=="System.IO.FileInfo");
        var site = inspect.Body.Instructions.Single(i=>i.Operand is MethodReference r &&
            r.FullName=="System.String System.Diagnostics.FileVersionInfo::get_FileVersion()");
        var getVersion = (MethodReference)site.Operand;
        var shim = new MethodDefinition("Version",MethodAttributes.Assembly|MethodAttributes.Static,module.TypeSystem.String);
        shim.Parameters.Add(new ParameterDefinition(getVersion.DeclaringType));
        shim.Parameters.Add(new ParameterDefinition(source.ParameterType));
        type.Methods.Add(shim);
        var il=shim.Body.GetILProcessor();
        var normal=il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt,getName);
        il.Emit(OpCodes.Ldstr,filename);
        il.Emit(OpCodes.Call,compare);
        il.Emit(OpCodes.Brfalse,normal);
        il.Emit(OpCodes.Ldstr,version);
        il.Emit(OpCodes.Ret);
        il.Append(normal);
        il.Emit(OpCodes.Callvirt,getVersion);
        il.Emit(OpCodes.Ret);
        // Keep the existing branch target when injecting the second parameter.
        site.OpCode=OpCodes.Ldarg;
        site.Operand=source;
        var edit=inspect.Body.GetILProcessor();
        edit.InsertAfter(site,edit.Create(OpCodes.Call,shim));
        var load = loader.NestedTypes.Single(t=>t.Name=="LoadedAssembly").Methods.Single(m=>m.Name=="Load" &&
            m.HasBody && m.Body.Instructions.Any(i=>i.Operand is MethodReference r && r.Name=="LoadFrom"));
        var call = load.Body.Instructions.Single(i=>i.Operand is MethodReference r && r.Name=="LoadFrom");
        var from=(MethodReference)call.Operand;
        var linked=new MethodDefinition("Load",MethodAttributes.Assembly|MethodAttributes.Static,from.ReturnType);
        linked.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        type.Methods.Add(linked);
        il=linked.Body.GetILProcessor();
        normal=il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call,basename);
        il.Emit(OpCodes.Ldstr,filename);
        il.Emit(OpCodes.Call,compare);
        il.Emit(OpCodes.Brfalse,normal);
        il.Emit(OpCodes.Ldstr,plugin.Name.Name);
        il.Emit(OpCodes.Call,resolve);
        il.Emit(OpCodes.Ret);
        il.Append(normal);
        il.Emit(OpCodes.Call,from);
        il.Emit(OpCodes.Ret);
        call.Operand=linked;
    }
}
