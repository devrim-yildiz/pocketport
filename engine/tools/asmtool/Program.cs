// Managed-assembly tooling for moving a Mono game onto IL2CPP/iOS.
//
//   asmtool scan <Managed dir>
//       List native libraries reached through P/Invoke and assemblies that use
//       System.Reflection.Emit (which IL2CPP cannot run).
//
//   asmtool internalize --out <dir> --stub <stub.c> [--overrides <file.c>]...
//                       --module <name> [--module <name>]... <assembly.dll>...
//       Rewrite P/Invokes into the named native libraries to "__Internal" so
//       IL2CPP links them statically, and generate a C stub defining every
//       entry point that is not defined in an overrides file. Generated stubs
//       return 0; overrides hold hand-written bodies for functions where 0
//       means the wrong thing (e.g. "init succeeded").
//
//   asmtool guard --method <Namespace.Type::Method> [--method ...] [--search <dir>] <assembly.dll>
//       Rewrite void methods in place so an exception they throw is printed and
//       swallowed: for optional systems that cannot work on iOS (they would
//       otherwise abort the game's start-up).
//
//   asmtool returns --method <Namespace.Type::Method> --value <value> [--method ... --value ...]
//                   [--search <dir>] <assembly.dll>
//       Replace each method's body with "return <value>" (string, bool or int
//       return types): for platform checks that know no iOS answer.
//       --search adds a folder for resolving references (the game's Managed).
//
//   asmtool check --search <dir> [--search <dir>]... <assembly.dll>...
//       For mods compiled in at port time: print one JSON object per assembly
//       ({path, name, version, sha256, references, unresolved}). "unresolved"
//       lists the types and members it uses that the search folders (searched
//       in order: the AOT class library first, then the game) do not define;
//       IL2CPP's linker would stop the whole build on them.
//
//   asmtool harmony --targets <dir> [--search <dir>]... <mod.dll>...
//       Weave mods' Harmony prefixes and postfixes into the game at port time (Harmony.cs).
//
//   asmtool responders --type <Namespace.Type> [--type ...] [--search <dir>] <assembly.dll>
//       Make Steamworks.NET's matchmaking responders buildable under IL2CPP: their native
//       vtable gets static [MonoPInvokeCallback] trampolines instead of instance delegates
//       (Responders.cs).
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

return args.Length > 0 && args[0] == "scan" ? Scan(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "internalize" ? Internalize(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "guard" ? Guard(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "returns" ? Returns(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "nocall" ? NoCall(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "redirect" ? Redirect(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "gate" ? Gate(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "check" ? Check(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "harmony" ? HarmonyWeaver.Run(args.Skip(1).ToArray())
     : args.Length > 0 && args[0] == "responders" ? ResponderWeaver.Run(args.Skip(1).ToArray())
     : Usage();

static int Usage()
{
    Console.Error.WriteLine("usage: asmtool scan <dir> | asmtool internalize --out <dir> --stub <c> [--overrides <c>] --module <lib> <dll>... | asmtool guard --method <T::M> <dll> | asmtool returns --method <T::M> --value <v> <dll>");
    return 2;
}

static int Scan(string[] args)
{
    if (args.Length != 1) return Usage();
    var pinvokes = new SortedDictionary<string, SortedSet<string>>();
    var emitUsers = new SortedSet<string>();
    foreach (var path in Directory.GetFiles(args[0], "*.dll").OrderBy(p => p))
    {
        var asm = Path.GetFileName(path);
        ModuleDefinition module;
        try { module = ModuleDefinition.ReadModule(path); }
        catch (BadImageFormatException) { continue; }
        using (module)
        {
            foreach (var type in AllTypes(module))
                foreach (var m in type.Methods.Where(m => m.IsPInvokeImpl && m.PInvokeInfo != null))
                {
                    var lib = m.PInvokeInfo.Module.Name;
                    if (!pinvokes.TryGetValue(lib, out var set)) pinvokes[lib] = set = new();
                    set.Add(asm);
                }
            if (module.GetTypeReferences().Any(t => t.Namespace == "System.Reflection.Emit"))
                emitUsers.Add(asm);
        }
    }
    Console.WriteLine("== P/Invoke target libraries");
    foreach (var (lib, set) in pinvokes) Console.WriteLine($"{lib}: {string.Join(", ", set)}");
    Console.WriteLine("== Assemblies referencing System.Reflection.Emit");
    foreach (var a in emitUsers) Console.WriteLine(a);
    return 0;
}

static int Internalize(string[] args)
{
    string outDir = null, stubPath = null;
    var overrides = new List<string>();
    var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var inputs = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--out": outDir = args[++i]; break;
            case "--stub": stubPath = args[++i]; break;
            case "--overrides": overrides.Add(args[++i]); break;
            case "--module": modules.Add(args[++i]); break;
            default: inputs.Add(args[i]); break;
        }
    }
    if (outDir == null || stubPath == null || modules.Count == 0 || inputs.Count == 0) return Usage();
    Directory.CreateDirectory(outDir);

    // Entry points defined by hand: every "name(" in an overrides file. Only names
    // that are also P/Invoke entry points matter, so over-matching is harmless.
    var defined = new HashSet<string>();
    var overrideText = new StringBuilder();
    foreach (var o in overrides)
    {
        var text = File.ReadAllText(o);
        overrideText.AppendLine($"// ---- from {Path.GetFileName(o)}").AppendLine(text);
        foreach (Match match in Regex.Matches(text, @"\b([A-Za-z_]\w*)\s*\("))
            defined.Add(match.Groups[1].Value);
    }

    var entryPoints = new SortedSet<string>(StringComparer.Ordinal);
    foreach (var input in inputs)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input)));
        var module = ModuleDefinition.ReadModule(input, new ReaderParameters { AssemblyResolver = resolver });
        int changed = 0;
        ModuleReference internalRef = module.ModuleReferences.FirstOrDefault(r => r.Name == "__Internal");
        foreach (var type in AllTypes(module))
            foreach (var m in type.Methods.Where(m => m.IsPInvokeImpl && m.PInvokeInfo != null))
            {
                if (!modules.Contains(m.PInvokeInfo.Module.Name)) continue;
                if (internalRef == null) { internalRef = new ModuleReference("__Internal"); module.ModuleReferences.Add(internalRef); }
                entryPoints.Add(string.IsNullOrEmpty(m.PInvokeInfo.EntryPoint) ? m.Name : m.PInvokeInfo.EntryPoint);
                m.PInvokeInfo.Module = internalRef;
                changed++;
            }
        var dest = Path.Combine(outDir, Path.GetFileName(input));
        module.Write(dest);
        module.Dispose();
        Console.WriteLine($"{Path.GetFileName(input)}: {changed} P/Invokes -> __Internal");
    }

    var sb = new StringBuilder();
    sb.AppendLine("// Generated by asmtool internalize. Native stand-in for: " + string.Join(", ", modules.OrderBy(m => m)));
    sb.AppendLine("// Every entry point returns 0 unless an overrides file defines it.");
    sb.AppendLine("#include <stdint.h>");
    sb.AppendLine("#include <stddef.h>");
    sb.AppendLine("#include <string.h>");
    sb.Append(overrideText);
    sb.AppendLine("// ---- generated");
    int generated = 0;
    foreach (var ep in entryPoints.Where(e => !defined.Contains(e)))
    {
        sb.AppendLine($"__attribute__((used)) intptr_t {ep}(void) {{ return 0; }}");
        generated++;
    }
    File.WriteAllText(stubPath, sb.ToString());
    Console.WriteLine($"stub: {entryPoints.Count} entry points, {generated} generated, {entryPoints.Count - generated} from overrides -> {stubPath}");
    return 0;
}

static int Guard(string[] args)
{
    var targets = new List<string>();
    var search = new List<string>();
    string input = null;
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--method") targets.Add(args[++i]);
        else if (args[i] == "--search") search.Add(args[++i]);
        else input = args[i];
    }
    if (input == null || targets.Count == 0) return Usage();

    var resolver = new DefaultAssemblyResolver();
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input)));
    search.ForEach(resolver.AddSearchDirectory);
    var bytes = File.ReadAllBytes(input);  // read fully so the file can be rewritten in place
    using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver });
    var core = module.TypeSystem.CoreLibrary;
    var console = new TypeReference("System", "Console", module, core);
    var writeObject = new MethodReference("WriteLine", module.TypeSystem.Void, console) { Parameters = { new ParameterDefinition(module.TypeSystem.Object) } };
    var writeString = new MethodReference("WriteLine", module.TypeSystem.Void, console) { Parameters = { new ParameterDefinition(module.TypeSystem.String) } };
    var exception = new TypeReference("System", "Exception", module, core);

    int failed = 0;
    foreach (var target in targets)
    {
        var parts = target.Split("::");
        var type = AllTypes(module).FirstOrDefault(t => t.FullName == parts[0]);
        var methods = type?.Methods.Where(m => m.Name == parts[1] && m.HasBody).ToList() ?? new();
        if (methods.Count == 0) { Console.Error.WriteLine($"guard: {target} not found"); failed++; continue; }
        foreach (var method in methods)
        {
            if (method.ReturnType.MetadataType != MetadataType.Void) { Console.Error.WriteLine($"guard: {target} does not return void"); failed++; continue; }
            var body = method.Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            var end = il.Create(OpCodes.Ret);
            foreach (var ins in body.Instructions.Where(x => x.OpCode == OpCodes.Ret).ToList())
            {
                ins.OpCode = OpCodes.Leave;
                ins.Operand = end;
            }
            var tryStart = body.Instructions[0];
            var handler = il.Create(OpCodes.Call, writeObject);
            il.Append(handler);
            il.Append(il.Create(OpCodes.Ldstr, $"[recomp] {target} failed and was skipped (not supported on iOS)"));
            il.Append(il.Create(OpCodes.Call, writeString));
            il.Append(il.Create(OpCodes.Leave, end));
            il.Append(end);
            body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                TryStart = tryStart, TryEnd = handler, HandlerStart = handler, HandlerEnd = end, CatchType = exception,
            });
            body.OptimizeMacros();
            Console.WriteLine($"guarded {method.FullName}");
        }
    }
    if (failed > 0) return 1;
    module.Write(input);
    return 0;
}

static int Returns(string[] args)
{
    var targets = new List<(string Method, string Value)>();
    var search = new List<string>();
    string input = null;
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--method") targets.Add((args[++i], null));
        else if (args[i] == "--value" && targets.Count > 0) targets[^1] = (targets[^1].Method, args[++i]);
        else if (args[i] == "--search") search.Add(args[++i]);
        else input = args[i];
    }
    if (input == null || targets.Count == 0 || targets.Any(t => t.Value == null)) return Usage();

    var resolver = new DefaultAssemblyResolver();
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input)));
    search.ForEach(resolver.AddSearchDirectory);
    var bytes = File.ReadAllBytes(input);  // read fully so the file can be rewritten in place
    using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver });

    int failed = 0;
    foreach (var (target, value) in targets)
    {
        var parts = target.Split("::");
        var type = AllTypes(module).FirstOrDefault(t => t.FullName == parts[0]);
        var methods = type?.Methods.Where(m => m.Name == parts[1] && m.HasBody).ToList() ?? new();
        if (methods.Count == 0) { Console.Error.WriteLine($"returns: {target} not found"); failed++; continue; }
        foreach (var method in methods)
        {
            Instruction load = method.ReturnType.MetadataType switch
            {
                MetadataType.String => Instruction.Create(OpCodes.Ldstr, value),
                MetadataType.Boolean when bool.TryParse(value, out var b) => Instruction.Create(b ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0),
                MetadataType.Int32 when int.TryParse(value, out var n) => Instruction.Create(OpCodes.Ldc_I4, n),
                _ => null,
            };
            if (load == null) { Console.Error.WriteLine($"returns: {target} returns {method.ReturnType}, not a string, bool or int matching '{value}'"); failed++; continue; }
            var body = method.Body;
            body.Instructions.Clear();
            body.ExceptionHandlers.Clear();
            body.Variables.Clear();
            body.Instructions.Add(load);
            body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            Console.WriteLine($"{method.FullName} now returns {value}");
        }
    }
    if (failed > 0) return 1;
    module.Write(input);
    return 0;
}

// nocall --method <T::M> --call <DeclaringType::Name> <dll>: in T::M, every call to a static void
// method named Name of DeclaringType (any overload) is replaced by pops of its arguments, so the
// call does nothing and the stack stays balanced. E.g. a game's own Screen.SetResolution on iOS.
static int NoCall(string[] args)
{
    var targets = new List<(string Method, string Call)>();
    var search = new List<string>();
    string input = null;
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--method") targets.Add((args[++i], null));
        else if (args[i] == "--call" && targets.Count > 0) targets[^1] = (targets[^1].Method, args[++i]);
        else if (args[i] == "--search") search.Add(args[++i]);
        else input = args[i];
    }
    if (input == null || targets.Count == 0 || targets.Any(t => t.Call == null)) return Usage();
    var resolver = new DefaultAssemblyResolver();
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input)));
    search.ForEach(resolver.AddSearchDirectory);
    var bytes = File.ReadAllBytes(input);
    using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver });
    int failed = 0;
    foreach (var (target, call) in targets)
    {
        var parts = target.Split("::");
        var cparts = call.Split("::");
        var type = AllTypes(module).FirstOrDefault(t => t.FullName == parts[0]);
        var methods = type?.Methods.Where(m => m.Name == parts[1] && m.HasBody).ToList() ?? new();
        if (methods.Count == 0) { Console.Error.WriteLine($"nocall: {target} not found"); failed++; continue; }
        int removed = 0;
        foreach (var method in methods)
        {
            var il = method.Body.GetILProcessor();
            foreach (var ins in method.Body.Instructions.ToList())
            {
                if (ins.OpCode != OpCodes.Call || ins.Operand is not MethodReference mr) continue;
                if (mr.Name != cparts[1] || mr.DeclaringType.FullName != cparts[0]) continue;
                if (mr.HasThis || mr.ReturnType.MetadataType != MetadataType.Void)
                { Console.Error.WriteLine($"nocall: {mr.FullName} is not static void"); failed++; continue; }
                int n = mr.Parameters.Count;
                if (n == 0) { ins.OpCode = OpCodes.Nop; ins.Operand = null; }
                else
                {
                    ins.OpCode = OpCodes.Pop; ins.Operand = null;   // keep the instruction: branches may target it
                    var after = ins;
                    for (int k = 1; k < n; k++) { var pop = il.Create(OpCodes.Pop); il.InsertAfter(after, pop); after = pop; }
                }
                removed++;
            }
        }
        if (removed == 0) { Console.Error.WriteLine($"nocall: no call to {call} in {target}"); failed++; continue; }
        Console.WriteLine($"{target}: {removed} call(s) to {call} removed");
    }
    if (failed > 0) return 1;
    module.Write(input);
    return 0;
}

// redirect --type <T> --to <shim.dll> --to-type <S> <dll>: every call in <dll> to a static method of
// T (e.g. UnityEngine.Input::GetKey(KeyCode)) for which S in shim.dll has a public static method of the
// same name, parameter types and return type, calls S's method instead. Calls without a counterpart stay.
static int Redirect(string[] args)
{
    string fromType = null, toDll = null, toType = null, input = null;
    var search = new List<string>();
    var only = new List<string>();   // --in T::M (repeatable): only calls inside these methods
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--type") fromType = args[++i];
        else if (args[i] == "--to") toDll = args[++i];
        else if (args[i] == "--to-type") toType = args[++i];
        else if (args[i] == "--in") only.Add(args[++i]);
        else if (args[i] == "--search") search.Add(args[++i]);
        else input = args[i];
    }
    if (fromType == null || toDll == null || toType == null || input == null) return Usage();
    var resolver = new DefaultAssemblyResolver();
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input)));
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(toDll)));
    search.ForEach(resolver.AddSearchDirectory);
    using var shim = ModuleDefinition.ReadModule(new MemoryStream(File.ReadAllBytes(toDll)), new ReaderParameters { AssemblyResolver = resolver });
    var target = shim.Types.FirstOrDefault(t => t.FullName == toType);
    if (target == null) { Console.Error.WriteLine($"redirect: {toType} not in {toDll}"); return 1; }
    static string Key(MethodReference m) =>
        m.Name + "(" + string.Join(",", m.Parameters.Select(p => p.ParameterType.FullName)) + ")" + m.ReturnType.FullName;
    var counterparts = target.Methods.Where(m => m.IsStatic && m.IsPublic).GroupBy(Key).ToDictionary(g => g.Key, g => g.First());

    var bytes = File.ReadAllBytes(input);
    using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver });
    var imported = new Dictionary<string, MethodReference>();
    var counts = new Dictionary<string, int>();
    var seen = new HashSet<string>();
    foreach (var type in AllTypes(module))
        foreach (var method in type.Methods.Where(m => m.HasBody && (only.Count == 0 || only.Contains(type.FullName + "::" + m.Name))))
        {
            seen.Add(type.FullName + "::" + method.Name);
            foreach (var ins in method.Body.Instructions)
            {
                if ((ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Callvirt) || ins.Operand is not MethodReference mr) continue;
                if (mr.HasThis || mr.DeclaringType.FullName != fromType) continue;
                var key = Key(mr);
                if (!counterparts.TryGetValue(key, out var to)) continue;
                if (!imported.TryGetValue(key, out var reference)) imported[key] = reference = module.ImportReference(to);
                ins.OpCode = OpCodes.Call;
                ins.Operand = reference;
                counts[key] = counts.TryGetValue(key, out var c) ? c + 1 : 1;
            }
        }
    var missing = only.Where(m => !seen.Contains(m)).ToList();
    if (missing.Count > 0) { Console.Error.WriteLine("redirect: not found: " + string.Join(", ", missing)); return 1; }
    if (counts.Count == 0 && only.Count > 0) { Console.Error.WriteLine($"redirect: no call to {fromType} with a counterpart in " + string.Join(", ", only)); return 1; }
    if (counts.Count == 0) { Console.WriteLine($"redirect: no calls to {fromType} with a counterpart in {Path.GetFileName(input)}"); return 0; }
    module.Write(input);
    Console.WriteLine($"{Path.GetFileName(input)}: " + string.Join(", ", counts.Select(kv => $"{kv.Key.Split('(')[0]} x{kv.Value}")) + $" -> {toType}");
    return 0;
}

// gate --method <T::M> [--when <T::Getter>] --pref <key> --return <true|false> --to <shim.dll> <dll>:
// at the start of T::M (returning bool): if (this.Getter() && Recomp.Switches.On(key)) return value;
// otherwise the original body runs. For a setting the player switches in the iOS Settings app.
static int Gate(string[] args)
{
    string target = null, when = null, pref = null, value = null, toDll = null, input = null;
    bool whenOff = false;   // act when the setting is OFF (a feature the player switches on)
    var search = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--method") target = args[++i];
        else if (args[i] == "--when") when = args[++i];
        else if (args[i] == "--pref") pref = args[++i];
        else if (args[i] == "--return") value = args[++i];
        else if (args[i] == "--when-off") whenOff = true;
        else if (args[i] == "--to") toDll = args[++i];
        else if (args[i] == "--search") search.Add(args[++i]);
        else input = args[i];
    }
    bool result = false;
    if (target == null || pref == null || toDll == null || input == null || (value != null && !bool.TryParse(value, out result))) return Usage();
    var resolver = new DefaultAssemblyResolver();
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input)));
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(toDll)));
    search.ForEach(resolver.AddSearchDirectory);
    using var shim = ModuleDefinition.ReadModule(new MemoryStream(File.ReadAllBytes(toDll)), new ReaderParameters { AssemblyResolver = resolver });
    var on = shim.Types.FirstOrDefault(t => t.FullName == "Recomp.Switches")?.Methods.FirstOrDefault(m => m.Name == "On");
    if (on == null) { Console.Error.WriteLine("gate: Recomp.Switches.On not in " + toDll); return 1; }
    var bytes = File.ReadAllBytes(input);
    using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver });
    var parts = target.Split("::");
    var type = AllTypes(module).FirstOrDefault(t => t.FullName == parts[0]);
    var method = type?.Methods.FirstOrDefault(m => m.Name == parts[1] && m.HasBody);
    bool isVoid = method?.ReturnType.MetadataType == MetadataType.Void;
    if (method == null || (!isVoid && method.ReturnType.MetadataType != MetadataType.Boolean) || (!isVoid && value == null))
    { Console.Error.WriteLine($"gate: {target} not found, or not void/bool (bool needs --return)"); return 1; }
    MethodDefinition getter = null;
    if (when != null)
    {
        var wp = when.Split("::");
        getter = AllTypes(module).FirstOrDefault(t => t.FullName == wp[0])?.Methods.FirstOrDefault(m => m.Name == wp[1] && !m.HasParameters);
        if (getter == null || getter.IsStatic || method.IsStatic || getter.ReturnType.MetadataType != MetadataType.Boolean)
        { Console.Error.WriteLine($"gate: {when} must be an instance bool getter of {parts[0]}"); return 1; }
    }
    method.Body.SimplifyMacros();   // long branches while inserting; OptimizeMacros shortens them again
    var il = method.Body.GetILProcessor();
    var first = method.Body.Instructions[0];
    var seq = new List<Instruction>();
    if (getter != null)
    {
        seq.Add(il.Create(OpCodes.Ldarg_0));
        seq.Add(il.Create(OpCodes.Call, module.ImportReference(getter)));
        seq.Add(il.Create(OpCodes.Brfalse, first));
    }
    seq.Add(il.Create(OpCodes.Ldstr, pref));
    seq.Add(il.Create(OpCodes.Call, module.ImportReference(on)));
    seq.Add(il.Create(whenOff ? OpCodes.Brtrue : OpCodes.Brfalse, first));
    if (!isVoid) seq.Add(il.Create(result ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
    seq.Add(il.Create(OpCodes.Ret));
    foreach (var ins in seq) il.InsertBefore(first, ins);
    method.Body.OptimizeMacros();
    module.Write(input);
    Console.WriteLine($"{target}: {(isVoid ? "skipped" : "returns " + value)} when {(when != null ? when + " and " : "")}setting '{pref}' is {(whenOff ? "off" : "on")}");
    return 0;
}

static int Check(string[] args)
{
    var search = new List<string>();
    var inputs = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--search") search.Add(args[++i]);
        else inputs.Add(args[i]);
    }
    if (inputs.Count == 0) return Usage();
    foreach (var input in inputs)
    {
        var resolver = new DefaultAssemblyResolver();
        foreach (var d in resolver.GetSearchDirectories()) resolver.RemoveSearchDirectory(d);
        search.ForEach(resolver.AddSearchDirectory);
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input)));
        var bytes = File.ReadAllBytes(input);
        var result = new Dictionary<string, object> { ["path"] = input, ["sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() };
        try
        {
            using var module = ModuleDefinition.ReadModule(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver });
            var unresolved = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var t in module.GetTypeReferences())
                if (Resolves(() => t.Resolve()) == false) unresolved.Add(t.FullName);
            foreach (var m in module.GetMemberReferences())
                if (Resolves(() => m.Resolve()) == false) unresolved.Add(m.FullName);
            result["name"] = module.Assembly.Name.Name;
            result["version"] = module.Assembly.Name.Version.ToString();
            result["references"] = module.AssemblyReferences.Select(r => r.Name).ToList();
            result["unresolved"] = unresolved.ToList();
        }
        catch (BadImageFormatException e)
        {
            result["error"] = "not a .NET assembly: " + e.Message;
        }
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
    }
    return 0;
}

static bool Resolves(Func<object> resolve)
{
    try { return resolve() != null; }
    catch (AssemblyResolutionException) { return false; }
}

static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition module)
{
    var stack = new Stack<TypeDefinition>(module.Types);
    while (stack.Count > 0)
    {
        var t = stack.Pop();
        yield return t;
        foreach (var n in t.NestedTypes) stack.Push(n);
    }
}
