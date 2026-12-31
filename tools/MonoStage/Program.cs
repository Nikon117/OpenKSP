// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using System.Security.Cryptography;
using System.Text.Json;

bool controls = args.Length == 4 && args[3] == "--controls";
bool touch = controls || (args.Length == 4 && args[3] == "--touch");
if (!touch && args.Length != 3) throw new ArgumentException("Expected project, game and Unity editor paths");
string root = Path.GetFullPath(args[0]), game = Path.GetFullPath(args[1]), editor = Path.GetFullPath(args[2]);
string original = Path.Combine(game, "KSP_Data", "Managed");
string output = Path.Combine(root, "out", "mono-game");
if (touch) output = Path.Combine(output, controls ? "touch-live" : "touch");
string stage = Path.Combine(output, "Managed");
const string legacy = "UnityEngine.InputLegacyModule.dll";
string touchPath = Path.Combine(stage, "OpenKSP.Touch.dll");
string engine = Path.Combine(editor, "Data", "PlaybackEngines", "AndroidPlayer", "Variations", "mono", "Managed");
string jit = Path.Combine(editor, "Data", "MonoBleedingEdge", "lib", "mono", "unityjit");
const string main = "Assembly-CSharp.dll";
const string controller = "GameData/Squad/Plugins/KSPSteamCtrlr.dll";
const string ui = "UnityEngine.UI.dll";
const string bridge = "OpenKSP.Bridge.dll";
var modified = new HashSet<string> { main, "Assembly-CSharp-firstpass.dll", "KSPAssets.dll" };
var inputs = new SortedDictionary<string, (string File, string Origin, string Hash)>(StringComparer.OrdinalIgnoreCase);

static string Hash(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream));
}

void Select(string file, string origin, string? expected = null)
{
    string hash = Hash(file);
    if (expected != null && hash != expected) throw new InvalidDataException("Unexpected source " + file);
    inputs.Add(Path.GetFileName(file), (file, origin, hash));
}

var manifest = JsonSerializer.Deserialize<Stock[]>(File.ReadAllBytes(Path.Combine(root, "native", "stock.json")))!;
var stockPlugin = manifest.Single(f => f.path == controller);
foreach (var entry in manifest.Where(f => f.path.StartsWith("KSP_Data/Managed/", StringComparison.Ordinal)))
    Select(Path.Combine(game, entry.path), "KSP", entry.sha256);
Select(Path.Combine(original, ui), "KSP", "B082BECAB7816FBB84F2618F3E2CF9B5F34A5FD84EE46FE9AC79BEBA7CDAF1C7");
foreach (var file in Directory.GetFiles(engine, "UnityEngine*.dll")) Select(file, "AndroidPlayer");
foreach (var file in Directory.GetFiles(original, "*.dll"))
{
    string name = Path.GetFileName(file);
    if (name is "UnityEngine.ClusterInputModule.dll" or "UnityEngine.ClusterRendererModule.dll" || inputs.ContainsKey(name)) continue;
    Select(Path.Combine(jit, name), "unityjit");
}
Select(Path.Combine(output, bridge), "OpenKSP");
if (touch)
{
    Select(Path.Combine(output, "OpenKSP.Touch.dll"), "OpenKSP");
    modified.UnionWith(new[] { legacy, ui });
}
var counts = inputs.Values.GroupBy(f => f.Origin).ToDictionary(g => g.Key, g => g.Count());
if (counts["KSP"] != 15 || counts["AndroidPlayer"] != 58 || counts["unityjit"] != 14 ||
    inputs.ContainsKey("KSPSteamCtrlr.dll") || Hash(Path.Combine(game, controller)) != stockPlugin.sha256)
    throw new InvalidDataException("Unexpected Linux/Android assembly selection");

Directory.CreateDirectory(stage);
if (new DirectoryInfo(stage).LinkTarget != null ||
    Directory.EnumerateFileSystemEntries(stage).Any(f => !inputs.ContainsKey(Path.GetFileName(f)) ||
        !File.Exists(f) || new FileInfo(f).LinkTarget != null))
    throw new InvalidDataException("Unexpected entries in " + stage);
// Write to new files and rename to leave every input (including any hard links) untouched.
foreach (var (name, input) in inputs)
{
    string dest = Path.Combine(stage, name);
    File.Copy(input.File, dest + ".tmp");
    if (Hash(dest + ".tmp") != input.Hash) throw new IOException("Copy failed at " + dest);
    File.Move(dest + ".tmp", dest, true);
}
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(original);
resolver.AddSearchDirectory(stage);
var options = new ReaderParameters { AssemblyResolver = resolver };
using (var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(inputs[main].File)), options))
{
    var module = assembly.MainModule;
    ModulePaths.ReadOnlyInputs(module);
    ModulePaths.OrderDatabase(module, Path.Combine(stage, bridge));
    InventoryLifetime.Adapt(module);
    MarqueeLifetime.Adapt(module);
    FxLifetime.Adapt(module);
    CraftThumbnails.Adapt(module);
    WebLinks.Adapt(module);
    DisplaySettings.Adapt(module, Path.Combine(stage, bridge));
    EditorKeyboard.Adapt(module);
    ExtendedKeys.Adapt(module);
    if (touch) TouchInputs.Adapt(module, touchPath);
    ChineseFallback.Adapt(module, original, Path.Combine(stage, bridge));
    assembly.Write(Path.Combine(stage, main));
}
AndroidPaths.Adapt(stage, options);
if (touch)
{
    foreach (var name in new[] { legacy, ui })
    {
        string path = Path.Combine(stage, name);
        using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(path)), options);
        if (name == legacy) TouchInputs.AdaptUnity(assembly.MainModule, touchPath);
        TouchPointer.Adapt(assembly.MainModule, touchPath, name == ui);
        assembly.Write(path);
    }
}

var records = new List<object>();
foreach (var (name, input) in inputs)
{
    string path = Path.Combine(stage, name);
    string hash = Hash(path);
    if ((hash != input.Hash) != modified.Contains(name) || Hash(input.File) != input.Hash)
        throw new InvalidDataException("Unexpected change at " + name);
    using var assembly = AssemblyDefinition.ReadAssembly(path, options);
    var module = assembly.MainModule;
    if (assembly.Name.Name + ".dll" != name) throw new InvalidDataException("Identity mismatch at " + name);
    var missing = module.AssemblyReferences.Where(r => !inputs.ContainsKey(r.Name + ".dll")).ToList();
    if (missing.Count != 0) throw new InvalidDataException($"{name} requires {string.Join(", ", missing)}");
    if (touch && (name == ui || name == legacy))
    {
        if (name == legacy) TouchInputs.VerifyUnity(module);
        TouchPointer.Verify(module, name == ui);
    }
    if (name == main)
    {
        if (touch) TouchInputs.Verify(module);
        MarqueeLifetime.Verify(module);
        FxLifetime.Verify(module);
        CraftThumbnails.Verify(module);
        WebLinks.Verify(module);
        ModulePaths.Verify(module, input.File);
        DisplaySettings.Verify(module);
        var attributes = module.GetType("KSP.UI.Screens.Settings.SettingsValue");
        var loader = module.GetType("AssemblyLoader").NestedTypes.Single(t => t.Name == "LoadedAssembly");
        if (module.GetType("OpenKSP.PluginMetadata") != null ||
            attributes.Methods.Count(m => m.IsConstructor && !m.IsStatic) != 1 ||
            !loader.Methods.Where(m => m.Name == "Load" && m.HasBody).SelectMany(m => m.Body.Instructions)
                .Any(i => i.Operand is MethodReference r && r.FullName == "System.Reflection.Assembly System.Reflection.Assembly::LoadFrom(System.String)"))
            throw new InvalidDataException("Expected stock settings constructor and dynamic plug-in loader");
    }
    if (name == bridge && (!module.GetType("OpenKSP.Lifecycle").Methods.Any(m => m.Name == "Begin" && m.IsStatic) ||
                           module.GetType("OpenKSP.KeyboardFrames").BaseType.FullName != "UnityEngine.MonoBehaviour"))
        throw new InvalidDataException("Missing Android lifecycle bridge");
    records.Add(new { name, origin = input.Origin, originalSha256 = input.Hash, sha256 = hash, changed = hash != input.Hash });
}
if (Hash(Path.Combine(game, controller)) != stockPlugin.sha256) throw new IOException("Controller changed");
File.WriteAllText(Path.Combine(output, "managed.json"), JsonSerializer.Serialize(
    new { counts, pluginInGameData = stockPlugin, assemblies = records },
    new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Prepared {inputs.Count} assemblies in {stage}");
Console.WriteLine($"Android {counts["AndroidPlayer"]}, KSP {counts["KSP"]}, unityjit {counts["unityjit"]}, OpenKSP {counts["OpenKSP"]}");
Console.WriteLine("Adapted copies: " + string.Join(", ", modified.Order()));

record Stock(string path, string sha256);
