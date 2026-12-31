// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args.Length != 1 || !Directory.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: Inspect <KSP root>");
    return 2;
}

var root = Path.GetFullPath(args[0]);
var errors = new List<string>();
var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
var managed = new List<Managed>();
var native = new List<Native>();
var assets = new List<Asset>();
long bytes = 0;
string[] required = ["KSP_Data/globalgamemanagers", "KSP_Data/Managed/Assembly-CSharp.dll",
    "KSP_Data/Managed/Assembly-CSharp-firstpass.dll", "KSP_Data/Managed/UnityEngine.CoreModule.dll",
    "KSP_Data/level0", "UnityPlayer.so", "buildID.txt"];

// No assembly loading, method-body inspection, extraction or writes in the input tree.
foreach (var path in Files(root, errors))
{
    var name = Path.GetRelativePath(root, path).Replace('\\', '/');
    try
    {
        using var stream = File.OpenRead(path);
        hashes[name] = Convert.ToHexString(SHA256.HashData(stream));
        bytes += stream.Length;
        stream.Position = 0;
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            (name.StartsWith("KSP_Data/Managed/") || name.StartsWith("GameData/")))
            managed.Add(ReadManaged(name, stream));
        else if (name.EndsWith(".so") || name.EndsWith(".x86_64"))
            native.Add(ReadElf(name, stream));
        else if (Regex.IsMatch(name, @"^KSP_Data/(globalgamemanagers|level\d+|[^/]+\.assets)$"))
            assets.Add(ReadAsset(name, stream));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException
        or InvalidDataException or ArgumentException or InvalidOperationException)
    {
        errors.Add($"{name}: {e.GetType().Name}: {e.Message}");
    }
}
foreach (var file in required.Where(f => !hashes.ContainsKey(f))) errors.Add("Missing: " + file);
if (!hashes.Keys.Any(n => n.StartsWith("GameData/"))) errors.Add("GameData is missing or empty");
var versions = assets.Select(a => a.Unity).Distinct().Order().ToArray();
if (versions.Length > 1) errors.Add("Multiple serialized Unity versions");
var platforms = assets.Select(a => a.Target).Distinct().Order().ToArray();
if (platforms.Length > 1) errors.Add("Multiple Unity build targets");
var names = managed.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
var unresolved = managed.SelectMany(a => a.References).Where(r => !names.Contains(r)).Distinct().Order();
var info = new
{
    Schema = 1, FileCount = hashes.Count, TotalBytes = bytes, UnityVersions = versions,
    BuildTargets = platforms, SerializedFiles = assets.Count,
    Scenes = assets.Count(a => a.Path.StartsWith("KSP_Data/level")),
    MissingLocalAssemblyNames = unresolved,
    Managed = managed.OrderBy(m => m.Path, StringComparer.Ordinal),
    Native = native.OrderBy(n => n.Path, StringComparer.Ordinal),
    Assets = assets.OrderBy(a => a.Path, StringComparer.Ordinal),
    Errors = errors, Sha256 = hashes
};
Console.WriteLine(JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
return errors.Count > 0 ? 1 : 0;

static IEnumerable<string> Files(string dir, List<string> errors)
{
    var dirs = new Stack<string>();
    dirs.Push(dir);
    while (dirs.TryPop(out var current))
    {
        FileSystemInfo[] children;
        try { children = new DirectoryInfo(current).GetFileSystemInfos(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            errors.Add($"{current}: {ex.Message}");
            continue;
        }
        foreach (var child in children)
        {
            if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                errors.Add("Link not followed: " + Path.GetRelativePath(dir, child.FullName));
            else if (child is DirectoryInfo) dirs.Push(child.FullName);
            else yield return child.FullName;
        }
    }
}

static Managed ReadManaged(string path, Stream stream)
{
    using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
    if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } clr)
        throw new BadImageFormatException("No CLR metadata");
    var md = pe.GetMetadataReader();
    var def = md.GetAssemblyDefinition();
    var refs = md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)).Order().ToArray();
    var imports = new SortedDictionary<string, int>(StringComparer.Ordinal);
    foreach (var handle in md.MethodDefinitions)
    {
        var method = md.GetMethodDefinition(handle);
        if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
        string module = md.GetString(md.GetModuleReference(method.GetImport().Module).Name);
        imports[module] = imports.GetValueOrDefault(module) + 1;
    }
    return new(path, md.GetString(def.Name), def.Version.ToString(), clr.Flags.ToString(), refs, imports);
}

static Native ReadElf(string name, Stream stream)
{
    Span<byte> header = stackalloc byte[20];
    stream.ReadExactly(header);
    if (!header[..4].SequenceEqual("\u007fELF"u8) || header[5] != 1 || header[4] is not (1 or 2))
        throw new InvalidDataException("Expected little-endian ELF");
    ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(header[18..]);
    string cpu = machine switch { 62 => "x86_64", 183 => "arm64", 40 => "arm", 3 => "x86", _ => $"other-{machine}" };
    return new(name, cpu, header[4] == 2 ? 64 : 32);
}

static Asset ReadAsset(string name, Stream stream)
{
    // KSP 1.12.5 uses the Unity 2019 serialized file header. Do not guess other layouts.
    Span<byte> data = stackalloc byte[64];
    stream.ReadExactly(data);
    var format = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (format != 21 || data[16] != 0 || BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != stream.Length)
        throw new InvalidDataException("Unexpected format, byte order or serialized length");
    var length = data[20..].IndexOf((byte)0);
    if (length is < 1 or > 39) throw new InvalidDataException("Invalid Unity version length");
    var version = Encoding.ASCII.GetString(data.Slice(20, length));
    if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+[abfp]\d+$")) throw new InvalidDataException("Invalid Unity version");
    return new(name, version, BinaryPrimitives.ReadInt32LittleEndian(data[(21+length)..]));
}

record Asset(string Path, string Unity, int Target);
record Native(string Path, string Cpu, int Bits);
record Managed(string Path, string Name, string Version, string CorFlags, string[] References, SortedDictionary<string, int> Imports);
