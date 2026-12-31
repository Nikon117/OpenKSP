// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Extend the stock missing-library fallback for known Simplified Chinese choices.
// Keep the dictionary text in the private build, and defer argument substitution
// (including name metadata), tag resolution and escaping to KSP.
static class ChineseFallback
{
    const string Getter = "OpenKSPGrammarAvailable";

    public static void ExposeAvailability(ModuleDefinition module)
    {
        var grammar = module.GetType("Lingoona.Grammar");
        var method = new MethodDefinition(Getter, MethodAttributes.Static | MethodAttributes.Public, module.TypeSystem.Boolean);
        grammar.Methods.Add(method);
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, grammar.Fields.Single(f => f.Name == "available" && f.IsStatic));
        il.Emit(OpCodes.Ret);
    }

    public static void Adapt(ModuleDefinition module, string original, string? bridgePath = null)
    {
        var dictionary = Path.Combine(original, "..", "..", "GameData", "Squad", "Localization", "dictionary.cfg");
        if (!File.Exists(dictionary) || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dictionary))) !=
            "93D36965EE522A0C0FEDC0E5F1CBCB869C688BB96D4EF1B770AC2AFAB53D0A91") return;
        var localizer = module.GetType("KSP.Localization.Localizer");
        var format = localizer.Methods.Single(m => m.Name == "FormatWithLingoona");
        var call = format.Body.Instructions.Single(i => i.Operand is MethodReference r && r.Name == "useGrammar");
        var grammar = (MethodReference)call.Operand;
        if (call.Previous.OpCode != OpCodes.Ldloc_0 || grammar.Parameters.Count != 2)
            throw new InvalidDataException("Unrecognized localization call site");
        var s = module.TypeSystem;
        var available = new MethodReference(Getter, s.Boolean, grammar.DeclaringType);
        var type = new TypeDefinition("OpenKSP", "ChineseBranches",
            TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Abstract, s.Object);
        module.Types.Add(type);
        var expand = new MethodDefinition("Expand", MethodAttributes.Static | MethodAttributes.Assembly, s.String);
        type.Methods.Add(expand);
        var list = grammar.Parameters[1].ParameterType;
        foreach (var arg in new[] { s.String, list, s.String, s.Boolean })
            expand.Parameters.Add(new ParameterDefinition(arg));
        var edit = format.Body.GetILProcessor();
        using var bridge = bridgePath == null ? null : ModuleDefinition.ReadModule(bridgePath);
        var choicesType = bridge?.GetType("OpenKSP.ChineseChoices");
        if (bridge != null && choicesType == null) throw new InvalidDataException("Missing zh-cn helper");
        MethodReference Helper(string name) => module.ImportReference(choicesType!.Methods.Single(m => m.Name == name));
        if (choicesType != null)
        {
            // Raw name pairs must bypass the ordinary placeholder pass. That
            // pass removes ^ metadata and may reinterpret user-supplied text.
            var load = call.Previous.Previous;
            if (load.OpCode != OpCodes.Ldarg_1) throw new InvalidDataException("Unexpected template argument");
            var skip = edit.Create(OpCodes.Pop);
            edit.InsertBefore(load, edit.Create(OpCodes.Ldarg_1));
            edit.InsertBefore(load, edit.Create(OpCodes.Ldloc_0));
            edit.InsertBefore(load, edit.Create(OpCodes.Ldarg_0));
            edit.InsertBefore(load, edit.Create(OpCodes.Ldfld, localizer.Fields.Single(f => f.Name == "_currentLanguage")));
            edit.InsertBefore(load, edit.Create(OpCodes.Call, available));
            edit.InsertBefore(load, edit.Create(OpCodes.Call, Helper("RawPair")));
            edit.InsertBefore(load, edit.Create(OpCodes.Dup));
            edit.InsertBefore(load, edit.Create(OpCodes.Brfalse, skip));
            edit.InsertBefore(load, edit.Create(OpCodes.Ret));
            edit.InsertBefore(load, skip);
        }
        edit.InsertBefore(call, edit.Create(OpCodes.Ldarg_0));
        edit.InsertBefore(call, edit.Create(OpCodes.Ldfld, localizer.Fields.Single(f => f.Name == "_currentLanguage")));
        edit.InsertBefore(call, edit.Create(OpCodes.Call, available));
        edit.InsertBefore(call, edit.Create(OpCodes.Call, expand));
        if (choicesType != null)
        {
            var special = new VariableDefinition(s.String);
            format.Body.Variables.Add(special);
            var ordinary = edit.Create(OpCodes.Ldloc, special);
            edit.InsertBefore(call, edit.Create(OpCodes.Stloc, special));
            edit.InsertBefore(call, edit.Create(OpCodes.Ldloc, special));
            edit.InsertBefore(call, edit.Create(OpCodes.Ldarg_1));
            edit.InsertBefore(call, edit.Create(OpCodes.Ldloc_0));
            edit.InsertBefore(call, edit.Create(OpCodes.Call, Helper("Words")));
            edit.InsertBefore(call, edit.Create(OpCodes.Dup));
            var defer = edit.Create(OpCodes.Pop);
            edit.InsertBefore(call, edit.Create(OpCodes.Brfalse, defer));
            edit.InsertBefore(call, edit.Create(OpCodes.Ret));
            edit.InsertBefore(call, defer);
            edit.InsertBefore(call, ordinary);
        }
        edit.InsertBefore(call, edit.Create(OpCodes.Ldloc_0));

        var refs = module.GetMemberReferences().OfType<MethodReference>().ToArray();
        MethodReference Find(string signature) => refs.First(r => r.FullName == signature);
        var eq = Find("System.Boolean System.String::op_Equality(System.String,System.String)");
        var contains = Find("System.Boolean System.String::Contains(System.String)");
        var replace = Find("System.String System.String::Replace(System.String,System.String)");
        var count = refs.First(r => r.Name == "get_Count" && r.DeclaringType.FullName == list.FullName);
        var item = refs.First(r => r.Name == "get_Item" && r.DeclaringType.FullName == list.FullName);
        var parse = new MethodReference("TryParse", s.Boolean, s.Int32);
        parse.Parameters.Add(new ParameterDefinition(s.String));
        parse.Parameters.Add(new ParameterDefinition(new ByReferenceType(s.Int32)));
        var number = new VariableDefinition(s.Int32);
        expand.Body.Variables.Add(number);
        expand.Body.InitLocals = true;
        var il = expand.Body.GetILProcessor();
        var done = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Brtrue, done);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldstr, "zh-cn");
        il.Emit(OpCodes.Call, eq);
        il.Emit(OpCodes.Brfalse, done);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse, done);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brfalse, done);
        if (choicesType != null)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, Helper("Names"));
            il.Emit(OpCodes.Starg, expand.Parameters[0]);
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldstr, "<<1^n>>");
        il.Emit(OpCodes.Ldstr, "<<1>>");
        il.Emit(OpCodes.Callvirt, replace);
        il.Emit(OpCodes.Starg, expand.Parameters[0]);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldstr, "[");
        il.Emit(OpCodes.Callvirt, contains);
        il.Emit(OpCodes.Brfalse, done);

        if (choicesType != null)
        {
            // Compile the stock vocabulary into the local game copy only.
            var entries = Regex.Matches(File.ReadAllText(dictionary), @"<<(?:n:)?([1-9])\[(\[?[^\[\]<>]+)\]>>")
                .DistinctBy(t => t.Value).ToArray();
            if (entries.Length != 42) throw new InvalidDataException("Incomplete zh-cn selector coverage");
            var resolve = Helper("Resolve");
            foreach (var token in entries)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldstr, token.Value);
                il.Emit(OpCodes.Ldc_I4, int.Parse(token.Groups[1].Value));
                il.Emit(OpCodes.Call, resolve);
                il.Emit(OpCodes.Starg, expand.Parameters[0]);
            }
            il.Append(done);
            il.Emit(OpCodes.Ret);
            return;
        }
        // Historical IL2CPP builds do not have the Mono bridge.
        var tokens = Regex.Matches(File.ReadAllText(dictionary), @"<<(?:n:)?([1-9])\[([^\[\]<>]+)\]>>");
        foreach (var token in tokens.DistinctBy(t => t.Value))
        {
            int index = int.Parse(token.Groups[1].Value);
            var choices = token.Groups[2].Value.Split('/');
            // Stock zh-cn 5700000 has an extra slash in the resource selector.
            // The Linux formatter emits its final text, including that slash,
            // for every count. There is no number placeholder in this label.
            if (index == 3 && choices is ["", var singular, var plural, ""] && singular == plural)
                choices = new[] { plural + "/", plural + "/" };
            if (choices.Length is not (2 or 3)) continue;
            // Empty alternatives in 5700000, 5700004 and 7000031 are intentional
            // omissions. Keep the generic selector restricted to this dictionary.
            bool separator = index == 2 && choices is [", ", ""];
            bool fuelOverlay = index == 1 && choices is [_, _, ""];
            bool text = choices.Length == 3 && choices[1] == "$s" && choices[2] == "$s";
            var next = il.Create(OpCodes.Nop);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, token.Value);
            il.Emit(OpCodes.Callvirt, contains);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, count);
            il.Emit(OpCodes.Ldc_I4, index);
            il.Emit(OpCodes.Blt, next);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4, index - 1);
            il.Emit(OpCodes.Callvirt, item);
            if (text)
            {
                il.Emit(OpCodes.Call, Find("System.Boolean System.String::IsNullOrEmpty(System.String)"));
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ceq);
                il.Emit(OpCodes.Stloc, number);
            }
            else
            {
                if (fuelOverlay)
                {
                    // Setup boxes isConsumer. The stock formatter treats both
                    // Boolean strings as one nonempty word, not as 1 and 0.
                    var asOne = il.Create(OpCodes.Pop);
                    var numeric = il.Create(OpCodes.Nop);
                    foreach (var literal in new[] { bool.TrueString, bool.FalseString })
                    {
                        il.Emit(OpCodes.Dup);
                        il.Emit(OpCodes.Ldstr, literal);
                        il.Emit(OpCodes.Call, eq);
                        il.Emit(OpCodes.Brtrue, asOne);
                    }
                    il.Emit(OpCodes.Br, numeric);
                    il.Append(asOne);
                    il.Emit(OpCodes.Ldstr, "1");
                    il.Append(numeric);
                }
                il.Emit(OpCodes.Ldloca, number);
                il.Emit(OpCodes.Call, parse);
                il.Emit(OpCodes.Brfalse, next);
                il.Emit(OpCodes.Ldloc, number);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Blt, next);
            }
            if (separator)
            {
                // The recovery caption already has a space on both sides of
                // this optional separator. Only collapse this exact local pair.
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldstr, " " + token.Value + " ");
                il.Emit(OpCodes.Ldstr, " " + token.Value);
                il.Emit(OpCodes.Callvirt, replace);
                il.Emit(OpCodes.Starg, expand.Parameters[0]);
            }
            // Two forms: one / other. Three forms: zero / one / other.
            for (int i = 0; i < choices.Length; i++)
            {
                var otherwise = il.Create(OpCodes.Nop);
                if (i < choices.Length - 1)
                {
                    il.Emit(OpCodes.Ldloc, number);
                    il.Emit(OpCodes.Ldc_I4, choices.Length == 2 ? 1 : i);
                    il.Emit(OpCodes.Bne_Un, otherwise);
                }
                var value = Regex.Replace(choices[i], @"%d|\$[ds]", $"<<{index}>>");
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldstr, token.Value);
                il.Emit(OpCodes.Ldstr, value);
                il.Emit(OpCodes.Callvirt, replace);
                il.Emit(OpCodes.Starg, expand.Parameters[0]);
                il.Emit(OpCodes.Br, next);
                il.Append(otherwise);
            }
            il.Append(next);
        }
        il.Append(done);
        il.Emit(OpCodes.Ret);
    }
}
