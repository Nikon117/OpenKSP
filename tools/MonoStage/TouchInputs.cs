// SPDX-License-Identifier: GPL-3.0-or-later
using Mono.Cecil;
using Mono.Cecil.Cil;

// Operate on staging modules supplied by MonoStage. The untouched player DLLs
// and game assembly are also the reference assemblies used to build Touch.
static class TouchInputs
{
    const string HookType = "OpenKSP.TouchLayer.Bindings";
    const string ReadAxis = "System.Single AxisBinding::GetAxis()";
    const string Throttle = "System.Single FlightInputHandler::throttle";
    static readonly string[] Queries = { "GetKey", "GetKeyDown", "GetKeyUp" };

    public static void Adapt(ModuleDefinition module, string touchPath)
    {
        using var touch = ModuleDefinition.ReadModule(touchPath);
        Game(module, touch);
        Verify(module);
    }

    public static void AdaptUnity(ModuleDefinition module, string touchPath)
    {
        using var touch = ModuleDefinition.ReadModule(touchPath);
        Unity(module, touch);
        VerifyUnity(module);
    }

    public static void Verify(ModuleDefinition module) => Game(module, null);
    public static void VerifyUnity(ModuleDefinition module) => Unity(module, null);

    static bool Calls(Instruction i, string target) =>
        (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) &&
        i.Operand is MethodReference r && r.FullName == target;

    static MethodDefinition Method(ModuleDefinition m, string owner, string name) =>
        m.GetType(owner).Methods.Single(method => method.Name == name && method.HasBody);

    // Installation and verification use the same original anchors and exact
    // signatures. No branch gets redirected around locks, modes or input reads.
    static void After(ModuleDefinition? touch, MethodDefinition method, Instruction anchor,
                      string signature, params Instruction[] args)
    {
        if (touch != null)
        {
            if (touch.Assembly.Name.Name != "OpenKSP.Touch")
                throw new InvalidDataException("Unexpected touch assembly " + touch.Assembly.Name);
            var reference = touch.GetType(HookType).Methods.Single(m => m.IsPublic && m.IsStatic && m.FullName == signature);
            var il = method.Body.GetILProcessor();
            foreach (var arg in args)
            {
                il.InsertAfter(anchor, arg);
                anchor = arg;
            }
            il.InsertAfter(anchor, il.Create(OpCodes.Call, method.Module.ImportReference(reference)));
            return;
        }

        foreach (var arg in args)
        {
            anchor = anchor.Next;
            if (anchor == null || anchor.OpCode != arg.OpCode || !Equals(anchor.Operand, arg.Operand))
                throw new InvalidDataException("Touch argument mismatch in " + method.FullName);
        }
        if (anchor.Next == null || anchor.Next.OpCode != OpCodes.Call || !Calls(anchor.Next, signature) ||
            ((MethodReference)anchor.Next.Operand).DeclaringType.Scope.Name != "OpenKSP.Touch")
            throw new InvalidDataException("Missing touch query " + signature);
    }

    static void CheckCount(MethodDefinition method, ModuleDefinition? touch, int expected)
    {
        int count = method.Body.Instructions.Count(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference r && r.DeclaringType.FullName == HookType);
        if (count != (touch == null ? expected : 0))
            throw new InvalidDataException("Unexpected touch hook count in " + method.FullName);
    }

    static Instruction This() => Instruction.Create(OpCodes.Ldarg_0);
    static Instruction Number(int value) => Instruction.Create(OpCodes.Ldc_I4, value);

    static void Unity(ModuleDefinition module, ModuleDefinition? touch)
    {
        if (module.Assembly.Name.Name != "UnityEngine.InputLegacyModule")
            throw new InvalidDataException("Expected Android InputLegacyModule");
        var input = module.GetType("UnityEngine.Input");
        for (int phase = 0; phase < Queries.Length; ++phase)
        foreach (var (type, suffix, hook) in new[] { ("UnityEngine.KeyCode", "Int", "Raw"), ("System.String", "String", "Named") })
        {
            string query = Queries[phase];
            var method = input.Methods.Single(m => m.IsStatic && m.HasBody &&
                m.FullName == $"System.Boolean UnityEngine.Input::{query}({type})");
            CheckCount(method, touch, 1);
            var original = input.Methods.Single(m => m.IsInternalCall && !m.HasBody &&
                m.FullName == $"System.Boolean UnityEngine.Input::{query}{suffix}({type})");
            var anchor = method.Body.Instructions.Single(i => Calls(i, original.FullName));
            After(touch, method, anchor, $"System.Boolean {HookType}::{hook}(System.Boolean,{type},System.Int32)",
                  This(), Number(phase));
        }
    }

    // Stock SAS polls ExtendedInput without passing through KeyBinding. Keep
    // its active-vessel, physical-device and axis checks and all PID logic.
    static void DirectKeys(ModuleDefinition module, ModuleDefinition? touch)
    {
        foreach (var (name, first, second) in new[] {
            ("CheckRollInput", "ROLL_LEFT", "ROLL_RIGHT"),
            ("CheckPitchInput", "PITCH_UP", "PITCH_DOWN"),
            ("CheckYawInput", "YAW_LEFT", "YAW_RIGHT")
        })
        {
            var method = Method(module, "VesselAutopilot/VesselSAS", name);
            CheckCount(method, touch, 4);
            var sites = method.Body.Instructions.Where(i =>
                Calls(i, "System.Boolean ExtendedInput::GetKey(KeyCodeExtended)")).ToArray();
            if (sites.Length != 4) throw new InvalidDataException("Unexpected direct key queries in " + name);
            for (int n = 0; n < sites.Length; ++n)
            {
                var slot = sites[n].Previous;
                var source = slot.Previous;
                if (source.OpCode != OpCodes.Ldsfld || source.Operand is not FieldReference binding ||
                    binding.FullName != "KeyBinding GameSettings::" + (n < 2 ? first : second) ||
                    slot.OpCode != OpCodes.Ldfld || slot.Operand is not FieldReference field ||
                    field.FullName != "KeyCodeExtended KeyBinding::" + (n % 2 == 0 ? "primary" : "secondary"))
                    throw new InvalidDataException("Unexpected direct key slot in " + name);
                After(touch, method, sites[n], $"System.Boolean {HookType}::DirectHeld(System.Boolean,System.Object,System.Int32)",
                    Instruction.Create(OpCodes.Ldsfld, binding), Number(n % 2));
            }
            // The first positive branch now spans three additional calls.
            var firstBranch = method.Body.Instructions.SkipWhile(i => i != sites[0])
                .First(i => i.OpCode.FlowControl == FlowControl.Cond_Branch);
            if (touch != null && firstBranch.OpCode == OpCodes.Brtrue_S) firstBranch.OpCode = OpCodes.Brtrue;
            if (firstBranch.OpCode != OpCodes.Brtrue || firstBranch.Operand is not Instruction target ||
                target.OpCode != OpCodes.Ldc_I4_1)
                throw new InvalidDataException("Unexpected direct key branch in " + name);
        }
    }

    static void Game(ModuleDefinition module, ModuleDefinition? touch)
    {
        if (module.Assembly.Name.Name != "Assembly-CSharp")
            throw new InvalidDataException("Expected KSP Assembly-CSharp");
        for (int phase = 0; phase < Queries.Length; ++phase)
        {
            string query = Queries[phase];
            // ExtendedKeys redirects Insert / CapsLock to the native keyboard.
            // Only this exceptional return needs a second raw input hook.
            var special = Method(module, "ExtendedInput", "OpenKSP" + query);
            CheckCount(special, touch, 1);
            var anchor = special.Body.Instructions.Single(i => i.OpCode == OpCodes.Cgt_Un &&
                Calls(i.Previous.Previous, "System.Int32 ExtendedInput::OpenKSPReadKey(System.Int32,System.Int32,System.Int32)"));
            After(touch, special, anchor,
                $"System.Boolean {HookType}::Special(System.Boolean,UnityEngine.KeyCode,System.Int32)", This(), Number(phase));

            foreach (string methodName in phase == 0 ? new[] { query } : new[] { query, query.Replace("Key", "DoubleTap") })
            {
                var method = Method(module, "KeyBinding", methodName);
                CheckCount(method, touch, 2);
                var body = method.Body.Instructions;
                var reads = body.Where(i => Calls(i, $"System.Boolean ExtendedInput::{query}(KeyCodeExtended)")).ToArray();
                if (reads.Length != 2 || body.Count(i => Calls(i, "System.Boolean InputBinding::IsLocked()")) != 1 ||
                    body.Count(i => Calls(i, "System.Boolean InputBinding::CompareSwitchState(InputBindingModes)")) != 2)
                    throw new InvalidDataException("Unexpected binding gates in " + method.FullName);
                for (int slot = 0; slot < reads.Length; ++slot)
                {
                    if (reads[slot].Previous.Operand is not FieldReference field ||
                        field.Name != (slot == 0 ? "primary" : "secondary"))
                        throw new InvalidDataException("Unexpected key slot in " + method.FullName);
                    After(touch, method, reads[slot],
                        $"System.Boolean {HookType}::Bound(System.Boolean,System.Object,System.Int32,System.Int32)",
                        This(), Number(slot), Number(phase));
                }
            }
        }

        DirectKeys(module, touch);
        foreach (var (name, signature) in new[]
        {
            ("GetAxis", $"System.Single {HookType}::MergeAxis(System.Single,System.Object)"),
            ("IsNeutral", $"System.Boolean {HookType}::Neutral(System.Boolean,System.Object)")
        })
        {
            var method = Method(module, "AxisBinding", name);
            CheckCount(method, touch, 2);
            var exits = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray();
            if (exits.Length != 2) throw new InvalidDataException("Unexpected axis exits in " + method.FullName);
            foreach (var exit in exits)
            {
                var anchor = touch == null ? exit.Previous.Previous.Previous : exit.Previous;
                After(touch, method, anchor, signature, This());
            }
        }

        var process = Method(module, "FlightInputHandler", "ProcessAxis");
        if (!process.Body.Instructions.Any(i => Calls(i, ReadAxis)))
            throw new InvalidDataException("Expected analog ProcessAxis input");
        var update = Method(module, "FlightInputHandler", "FixedUpdate");
        CheckCount(update, touch, 1);
        var axis = update.Body.Instructions.Single(i => Calls(i, ReadAxis) &&
            i.Previous.Operand is FieldReference f && f.FullName == "AxisBinding GameSettings::AXIS_THROTTLE");
        var throttle = update.DeclaringType.Fields.Single(field => field.FullName == Throttle);
        After(touch, update, axis, $"System.Single {HookType}::SampleThrottle(System.Single,System.Single&)",
            This(), Instruction.Create(OpCodes.Ldflda, throttle));
    }
}
