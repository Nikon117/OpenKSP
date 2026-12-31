// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length != 2) throw new ArgumentException("Pass the original Managed directory and a private build folder");
string original = Path.GetFullPath(args[0]), stage = Path.GetFullPath(args[1]);
const string file = "Assembly-CSharp.dll";
const string attr = "KSP.UI.Screens.Settings.SettingsValue";
var src = Path.Combine(original, file);
var dst = Path.Combine(stage, file);
if (Path.GetFileName(stage) != "Plugins" || !stage.EndsWith(Path.Combine("NativePlayer","Assets","Plugins"),
        StringComparison.OrdinalIgnoreCase) || !File.Exists(dst) || new FileInfo(dst).LinkTarget != null)
    throw new ArgumentException("Expected a staged copy in NativePlayer/Assets/Plugins");
byte[] bytes = File.ReadAllBytes(src);
if (Convert.ToHexString(SHA256.HashData(bytes)) != "AA081A35615A3B05DE653FBA7C29945336AD6C037F6B451665A07A4E60585AD1")
    throw new InvalidDataException("Expected stock Linux 1.12.5");
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(original);
var options = new ReaderParameters { AssemblyResolver = resolver };
using var input = AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), options);
var module = input.MainModule;
PluginBridge.Adapt(module, stage);
InventoryLifetime.Adapt(module);
EditorKeyboard.Adapt(module);
ExtendedKeys.Adapt(module);
ChineseFallback.Adapt(module, original);
var owner = module.GetType(attr);
var ctor = owner.Methods.Single(m => m.IsConstructor && !m.IsStatic);
var overloads = new Dictionary<string, MethodDefinition>();
var before = new SortedDictionary<string,string>();
foreach (var target in module.GetTypes().SelectMany(t=>t.Fields))
foreach (var ca in target.CustomAttributes.Where(x=>x.AttributeType.FullName==attr))
{
    if (ca.ConstructorArguments.Single().Value is not CustomAttributeArgument box || !box.Type.IsArray) continue;
    if (box.Type.FullName is not ("System.String[]" or "System.Int32[]") || ca.Constructor.Resolve()!=ctor ||
        target.FieldType.FullName != box.Type.FullName || ca.HasFields || ca.HasProperties)
        throw new InvalidDataException(target.FullName);
    before.Add(target.FullName, Values(box));
    if (!overloads.TryGetValue(box.Type.FullName, out var method))
    {
        // Expose an array-typed signature for IL2CPP. The original constructor still receives the same object.
        method = new MethodDefinition(".ctor", ctor.Attributes, module.TypeSystem.Void);
        method.Parameters.Add(new ParameterDefinition(box.Type));
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, ctor);
        il.Emit(OpCodes.Ret);
        owner.Methods.Add(method);
        overloads.Add(box.Type.FullName,method);
    }
    ca.Constructor = method;
    ca.ConstructorArguments[0] = box;
}
if (before.Count!=7 || overloads.Count!=2) throw new InvalidDataException("Unexpected settings attribute count");
using var buffer = new MemoryStream();
input.Write(buffer);
buffer.Position = 0;
using var roundTrip = AssemblyDefinition.ReadAssembly(buffer,options);
var after = new SortedDictionary<string,string>();
foreach (var field in roundTrip.MainModule.GetTypes().SelectMany(t=>t.Fields))
foreach (var ca in field.CustomAttributes.Where(x=>x.AttributeType.FullName==attr))
{
    var value=ca.ConstructorArguments.Single();
    if (value.Type.IsArray) after.Add(field.FullName, Values(value));
    if (value.Value is CustomAttributeArgument nested && nested.Type.IsArray)
        throw new InvalidDataException("Unconverted boxed array on "+field.FullName);
}
if (!before.SequenceEqual(after)) throw new InvalidDataException("Array values do not round trip");
File.WriteAllBytes(dst+".tmp",buffer.ToArray());
File.Move(dst+".tmp",dst,true);
AndroidPaths.Adapt(stage,options);
Console.WriteLine(JsonSerializer.Serialize(new { fields=after.Count,overloads=overloads.Count,values=after, dataPaths=30 }));
static string Values(CustomAttributeArgument v) => JsonSerializer.Serialize(((CustomAttributeArgument[])v.Value).Select(item=>item.Value));
