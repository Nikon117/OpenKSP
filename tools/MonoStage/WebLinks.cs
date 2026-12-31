// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// Only the stock UI's web actions use the Android browser. Keep the desktop
// call for any other value, including a non-web link from a scenario save.
static class WebLinks
{
    const string Start = "System.Diagnostics.Process System.Diagnostics.Process::Start(System.String)";
    const string Redirect = "System.Diagnostics.Process OpenKSP.WebLinks::Open(System.String)";
    const string OpenURL = "System.Void UnityEngine.Application::OpenURL(System.String)";
    const string TryCreate = "System.Boolean System.Uri::TryCreate(System.String,System.UriKind,System.Uri&)";
    static readonly (string Owner, string Name)[] Actions =
    {
        ("MainMenu", "BuyExpansionPack"), ("MainMenu", "BuyExpansionPack2"),
        ("MainMenu", "goToKSPSite"), ("MainMenu", "goToSpacePort"), ("MainMenu", "GoToMerchandisingSite"),
        ("MakingHistoryAboutDialog", "OnMoreInfoButton"), ("SerenityAboutDialog", "OnMoreInfoButton"),
        ("WhatsNewDialog", "OnMerchButton"), ("PrivacyDialog", "OnPrivacyURLReceived"),
        ("ScenarioLoadDialog", "OnBtnScnLink"), ("Versioning", "UpdateGame")
    };

    static Instruction[] Sites(ModuleDefinition module, string target)
    {
        return Actions.Select(action =>
        {
            var method = module.GetType(action.Owner).Methods.Single(m => m.Name == action.Name);
            var site = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Call &&
                i.Operand is MethodReference r && r.FullName == target);
            // The original Process result is never inspected. Keep the stack
            // shape and every branch, argument and diagnostic byte-for-byte.
            if (site.Next?.OpCode != OpCodes.Dup || site.Next.Next?.OpCode != OpCodes.Pop ||
                site.Next.Next.Next?.OpCode != OpCodes.Pop)
                throw new InvalidDataException("Unexpected web action result use " + method.FullName);
            return site;
        }).ToArray();
    }

    public static void Adapt(ModuleDefinition module)
    {
        var sites = Sites(module, Start);
        var start = (MethodReference)sites[0].Operand;
        var uri = module.GetTypeReferences().Single(t => t.FullName == "System.Uri");
        var app = module.GetTypeReferences().Single(t => t.FullName == "UnityEngine.Application");
        var text = module.TypeSystem.String;
        MethodReference Import(TypeReference type, string signature) =>
            module.ImportReference(type.Resolve().Methods.Single(m => m.FullName == signature));
        var prefix = Import(text, "System.Boolean System.String::StartsWith(System.String,System.StringComparison)");
        var shim = new TypeDefinition("OpenKSP", "WebLinks", TypeAttributes.Abstract | TypeAttributes.Sealed,
                                      module.TypeSystem.Object);
        module.Types.Add(shim);
        var open = new MethodDefinition("Open", MethodAttributes.Assembly | MethodAttributes.Static,
                                        start.ReturnType);
        shim.Methods.Add(open);
        open.Parameters.Add(new ParameterDefinition(text));
        open.Body.InitLocals = true;
        open.Body.Variables.Add(new VariableDefinition(uri));
        var il = open.Body.GetILProcessor();
        var parse = il.Create(OpCodes.Ldarg_0);
        var original = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse, original);
        foreach (var scheme in new[] { "http://", "https://" })
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, scheme);
            il.Emit(OpCodes.Ldc_I4, (int)StringComparison.OrdinalIgnoreCase);
            il.Emit(OpCodes.Callvirt, prefix);
            il.Emit(OpCodes.Brtrue, parse);
        }
        il.Emit(OpCodes.Br, original);
        il.Append(parse);
        il.Emit(OpCodes.Ldc_I4, (int)UriKind.Absolute);
        il.Emit(OpCodes.Ldloca_S, open.Body.Variables[0]);
        il.Emit(OpCodes.Call, Import(uri, TryCreate));
        il.Emit(OpCodes.Brfalse, original);
        il.Emit(OpCodes.Ldloc_0);
        il.Emit(OpCodes.Callvirt, Import(uri, "System.String System.Uri::get_Host()"));
        il.Emit(OpCodes.Callvirt, Import(text, "System.Int32 System.String::get_Length()"));
        il.Emit(OpCodes.Brfalse, original);
        // Forward the original, unnormalized URL, including its query and fragment.
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, Import(app, OpenURL));
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        il.Append(original);
        il.Emit(OpCodes.Call, start);
        il.Emit(OpCodes.Ret);
        foreach (var site in sites) site.Operand = open;
    }

    public static void Verify(ModuleDefinition module)
    {
        Sites(module, Redirect);
        var code = module.GetType("OpenKSP.WebLinks").Methods.Single().Body.Instructions;
        var calls = code.Where(i => i.OpCode == OpCodes.Call).Select(i => ((MethodReference)i.Operand).FullName);
        if (!calls.SequenceEqual(new[] { TryCreate, OpenURL, Start }) ||
            code.Any(i => i.Operand is Instruction target && !code.Contains(target)))
            throw new InvalidDataException("Invalid Android web dispatch");
    }
}
