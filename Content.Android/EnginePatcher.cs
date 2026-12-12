using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Content.Android;

/// <summary>
///     Patches engine builds downloaded by the launcher so the Android-specific fixes made for the
///     bundled engine also apply there.
/// </summary>
/// <remarks>
///     A downloaded engine package contains only <c>Robust.*</c> assemblies, and those are loaded
///     into a separate <see cref="System.Runtime.Loader.AssemblyLoadContext"/>, so the patched
///     assemblies inside the APK are not used. This rewriter applies the fixes before the engine is
///     loaded:
///     <list type="bullet">
///         <item><c>Robust.Client</c>: <c>UserInterfaceManager.TouchFinger</c> calls
///             <see cref="EngineTouchBridge"/> (touch feeds the game UI and world).</item>
///         <item><c>Robust.Client</c>: <c>Clyde.DrawLightsAndFov</c> returns early when
///             <see cref="EngineGfxBridge.LightsDisabled"/> (cheap "lighting off" option).</item>
///         <item><c>Robust.Client</c>: <c>Clyde.Render</c> calls <see cref="EngineFrameBridge.OnFrame"/>
///             once per frame (FPS logging).</item>
///         <item><c>Robust.Shared</c>: <c>Eye.GetViewMatrix*</c> multiply the render scale by
///             <see cref="EngineZoomBridge"/>.Factor (camera zoom, fewer visible tiles).</item>
///     </list>
///
///     Everything is fail-safe: if a target method or its API is missing, that particular patch is
///     skipped; if nothing could be applied, the original engine directory is returned and the game
///     runs with stock behaviour.
/// </remarks>
public static class EnginePatcher
{
    /// <summary>
    ///     Bump when the injected code changes so cached patched engines are rebuilt.
    /// </summary>
    public const string PatchVersion = "3";

    private const string ClientAssembly = "Robust.Client.dll";
    private const string SharedAssembly = "Robust.Shared.dll";
    private const string MarkerFile = ".engine-patch";

    /// <summary>
    ///     Cecil needs to resolve every referenced assembly while writing. Some references live in
    ///     the APK (e.g. OpenToolkit.Graphics from OpenTK) and have no file next to the engine, so
    ///     missing ones are replaced by empty stubs: they are never touched by the patch.
    /// </summary>
    private sealed class TolerantResolver : IAssemblyResolver
    {
        private readonly DefaultAssemblyResolver _inner = new();
        private readonly Dictionary<string, AssemblyDefinition> _stubs = new(StringComparer.OrdinalIgnoreCase);

        public TolerantResolver(params string?[] directories)
        {
            foreach (var directory in directories)
            {
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    _inner.AddSearchDirectory(directory);
            }
        }

        public AssemblyDefinition Resolve(AssemblyNameReference name) => Resolve(name, new ReaderParameters());

        public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
        {
            try
            {
                return _inner.Resolve(name, parameters);
            }
            catch (AssemblyResolutionException)
            {
                if (_stubs.TryGetValue(name.Name, out var existing))
                    return existing;

                var stub = AssemblyDefinition.CreateAssembly(
                    new AssemblyNameDefinition(name.Name, name.Version ?? new Version(1, 0, 0, 0)),
                    name.Name,
                    ModuleKind.Dll);

                _stubs[name.Name] = stub;
                return stub;
            }
        }

        /// <summary>
        ///     Cecil resolves enum types when it writes default parameter values. Assemblies that only
        ///     exist inside the APK (OpenTK's OpenGL bindings, framework assemblies, ...) have no file
        ///     next to the engine, so pre-fill the stubs with the referenced type names.
        /// </summary>
        /// <summary>
        ///     Cecil resolves the type of a constant when it writes default parameter values. On
        ///     Android the referenced framework assemblies are not on disk, so any constant whose
        ///     type cannot be resolved is dropped instead: default values are only used by the
        ///     compiler at call sites, the IL of existing calls is unaffected.
        /// </summary>
        public static void DropUnresolvableConstants(ModuleDefinition module)
        {
            foreach (var type in AllTypes(module))
            {
                foreach (var field in type.Fields)
                {
                    if (field.HasConstant && !CanResolve(field.FieldType))
                        field.HasConstant = false;
                }

                foreach (var method in type.Methods)
                {
                    if (!method.HasParameters)
                        continue;

                    foreach (var parameter in method.Parameters)
                    {
                        if (parameter.HasConstant && !CanResolve(parameter.ParameterType))
                            parameter.HasConstant = false;
                    }
                }
            }
        }

        private static bool CanResolve(TypeReference reference)
        {
            try
            {
                return reference.Resolve() != null;
            }
            catch
            {
                return false;
            }
        }

        private static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition module)
        {
            foreach (var type in module.Types)
            {
                foreach (var nested in Walk(type))
                    yield return nested;
            }

            static IEnumerable<TypeDefinition> Walk(TypeDefinition type)
            {
                yield return type;
                foreach (var nested in type.NestedTypes)
                {
                    foreach (var inner in Walk(nested))
                        yield return inner;
                }
            }
        }

        public void PrepareStubs(ModuleDefinition module)
        {
            foreach (var reference in module.GetTypeReferences())
            {
                if (reference.Scope is not AssemblyNameReference scope)
                    continue;

                if (CanResolveFromDisk(scope.Name))
                    continue;

                if (!_stubs.TryGetValue(scope.Name, out var stub))
                {
                    stub = AssemblyDefinition.CreateAssembly(
                        new AssemblyNameDefinition(scope.Name, scope.Version ?? new Version(1, 0, 0, 0)),
                        scope.Name,
                        ModuleKind.Dll);
                    _stubs[scope.Name] = stub;
                }

                AddStubType(stub, reference);
            }
        }

        private bool CanResolveFromDisk(string name)
        {
            try
            {
                _inner.Resolve(new AssemblyNameReference(name, null));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void AddStubType(AssemblyDefinition stub, TypeReference reference)
        {
            try
            {
                var module = stub.MainModule;
                var name = reference.Name;
                if (string.IsNullOrEmpty(name))
                    return;

                var ns = reference.Namespace ?? string.Empty;
                var parent = reference.DeclaringType;

                if (parent != null)
                {
                    AddStubType(stub, parent);
                    var parentName = parent.FullName;
                    var parentDef = parentName == null ? null : FindNested(module, parentName);
                    if (parentDef != null && parentDef.NestedTypes.All(t => t.Name != name))
                    {
                        parentDef.NestedTypes.Add(new TypeDefinition(ns, name,
                            Mono.Cecil.TypeAttributes.NestedPublic | Mono.Cecil.TypeAttributes.Sealed,
                            null));
                    }

                    return;
                }

                var fullName = reference.FullName;
                if (fullName != null && module.GetType(fullName) != null)
                    return;

                // Enum-ness is what Cecil checks for constants; everything else only has to exist.
                module.Types.Add(new TypeDefinition(ns, name,
                    Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Sealed,
                    null));
            }
            catch
            {
                // A missing stub only means some constant of an external type keeps its default;
                // never fail the whole patch because of it.
            }
        }

        private static TypeDefinition? FindNested(ModuleDefinition module, string fullName)
        {
            foreach (var type in module.Types)
            {
                if (type.FullName == fullName)
                    return type;

                foreach (var nested in type.NestedTypes)
                {
                    if (nested.FullName == fullName)
                        return nested;
                }
            }

            return null;
        }

        public void Dispose()
        {
            _inner.Dispose();
            foreach (var stub in _stubs.Values)
                stub.Dispose();
        }
    }

    /// <summary>
    ///     Returns a directory containing the patched engine, or <paramref name="engineDirectory"/>
    ///     when patching is not possible.
    /// </summary>
    public static string TryPatch(string engineDirectory, Action<string>? log = null)
    {
        try
        {
            var trimmed = engineDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!File.Exists(Path.Combine(trimmed, ClientAssembly)) &&
                !File.Exists(Path.Combine(trimmed, SharedAssembly)))
            {
                log?.Invoke($"[EnginePatcher] no engine assemblies found in {trimmed}");
                return engineDirectory;
            }

            var parent = Path.GetDirectoryName(trimmed);
            var dirName = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(dirName))
                return engineDirectory;

            var patchedDir = Path.Combine(parent, $"{dirName}-p{PatchVersion}");
            var marker = Path.Combine(patchedDir, MarkerFile);

            if (Directory.Exists(patchedDir) && File.Exists(marker))
            {
                log?.Invoke($"[EnginePatcher] reusing patched engine {patchedDir}");
                return patchedDir;
            }

            if (Directory.Exists(patchedDir))
                Directory.Delete(patchedDir, true);

            Directory.CreateDirectory(patchedDir);

            foreach (var file in Directory.EnumerateFiles(trimmed))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, ClientAssembly, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, SharedAssembly, StringComparison.OrdinalIgnoreCase))
                    continue;

                File.Copy(file, Path.Combine(patchedDir, name), overwrite: true);
            }

            var hostAssembly = typeof(EngineTouchBridge).Assembly.GetName();
            var applied = new List<string>();

            PatchAssembly(
                Path.Combine(trimmed, ClientAssembly),
                Path.Combine(patchedDir, ClientAssembly),
                hostAssembly,
                PatchClientModule,
                applied,
                log);

            PatchAssembly(
                Path.Combine(trimmed, SharedAssembly),
                Path.Combine(patchedDir, SharedAssembly),
                hostAssembly,
                PatchSharedModule,
                applied,
                log);

            if (applied.Count == 0)
            {
                log?.Invoke("[EnginePatcher] nothing could be patched, using stock engine");
                CleanUp(patchedDir);
                return engineDirectory;
            }

            File.WriteAllText(marker, $"{PatchVersion} {hostAssembly.FullName} {string.Join(",", applied)}");
            log?.Invoke($"[EnginePatcher] patched engine ready at {patchedDir} ({string.Join(", ", applied)})");
            return patchedDir;
        }
        catch (Exception e)
        {
            log?.Invoke($"[EnginePatcher] failed: {e}");
            return engineDirectory;
        }
    }

    private static void PatchAssembly(
        string source,
        string target,
        AssemblyName host,
        Func<ModuleDefinition, AssemblyName, List<string>, Action<string>?, bool> patch,
        List<string> applied,
        Action<string>? log)
    {
        if (!File.Exists(source))
        {
            log?.Invoke($"[EnginePatcher] {Path.GetFileName(source)} is missing");
            return;
        }

        var resolver = new TolerantResolver(Path.GetDirectoryName(source), AppContext.BaseDirectory);
        var labels = new List<string>();

        try
        {
            using var module = ModuleDefinition.ReadModule(source, new ReaderParameters
            {
                ReadingMode = ReadingMode.Deferred,
                AssemblyResolver = resolver,
            });

            resolver.PrepareStubs(module);
            TolerantResolver.DropUnresolvableConstants(module);

            if (!patch(module, host, labels, log))
            {
                File.Copy(source, target, overwrite: true);
                return;
            }

            log?.Invoke($"[EnginePatcher] {Path.GetFileName(source)}: writing {labels.Count} patch(es)");
            module.Write(target);
        }
        catch (Exception e)
        {
            log?.Invoke($"[EnginePatcher] {Path.GetFileName(source)} patch failed: {e}");
            File.Copy(source, target, overwrite: true);
            return;
        }
        finally
        {
            resolver.Dispose();
        }

        if (Verify(target, host.Name ?? "Content.Android", labels, log))
            applied.AddRange(labels);
        else
            File.Copy(source, target, overwrite: true);
    }

    #region Robust.Client: touch, lighting, frame hook

    private static bool PatchClientModule(ModuleDefinition module, AssemblyName host, List<string> applied, Action<string>? log)
    {
        if (PatchTouchFinger(module, host, log))
            applied.Add("touch");

        if (PatchClydeLighting(module, host, log))
            applied.Add("lights");

        if (PatchClydeFrameHook(module, host, log))
            applied.Add("frames");

        return applied.Count > 0;
    }

    private static bool PatchTouchFinger(ModuleDefinition module, AssemblyName host, Action<string>? log)
    {
        var uiManager = module.GetType("Robust.Client.UserInterface.UserInterfaceManager");
        var touchFinger = uiManager?.Methods.FirstOrDefault(m =>
            m.Name == "TouchFinger" && m.Parameters.Count == 1 && m.HasBody);

        if (touchFinger == null)
        {
            log?.Invoke("[EnginePatcher] UserInterfaceManager.TouchFinger not found");
            return false;
        }

        var eventArgs = touchFinger.Parameters[0].ParameterType.Resolve();
        if (eventArgs == null || eventArgs.IsValueType)
        {
            log?.Invoke("[EnginePatcher] unexpected TouchFingerEventArgs type");
            return false;
        }

        foreach (var property in new[] { "Action", "FingerId", "Coordinates" })
        {
            if (eventArgs.Properties.All(p => p.Name != property))
            {
                log?.Invoke($"[EnginePatcher] TouchFingerEventArgs.{property} missing");
                return false;
            }
        }

        var overlay = module.GetType("Robust.Client.UserInterface.Mobile.MobileControlsOverlay");
        if (overlay == null || overlay.Methods.All(m => m.Name != "HandleTouch"))
        {
            log?.Invoke("[EnginePatcher] MobileControlsOverlay.HandleTouch missing");
            return false;
        }

        var bridgeMethod = BridgeMethod(module, host, nameof(EngineTouchBridge), "Handle",
            module.TypeSystem.Void, module.TypeSystem.Object, module.TypeSystem.Object);

        var body = touchFinger.Body;
        body.Instructions.Clear();
        body.Variables.Clear();
        body.ExceptionHandlers.Clear();
        body.InitLocals = false;
        body.MaxStackSize = 2;

        var il = body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, bridgeMethod);
        il.Emit(OpCodes.Ret);

        log?.Invoke("[EnginePatcher] rewrote UserInterfaceManager.TouchFinger");
        return true;
    }

    private static bool PatchClydeLighting(ModuleDefinition module, AssemblyName host, Action<string>? log)
    {
        var clyde = module.GetType("Robust.Client.Graphics.Clyde.Clyde");
        var method = clyde?.Methods.FirstOrDefault(m =>
            m.Name == "DrawLightsAndFov" && m.HasBody && m.Parameters.Count == 4);

        if (method == null)
        {
            log?.Invoke("[EnginePatcher] Clyde.DrawLightsAndFov not found");
            return false;
        }

        var getter = BridgeMethod(module, host, nameof(EngineGfxBridge), "LightsDisabled",
            module.TypeSystem.Boolean);

        var il = method.Body.GetILProcessor();
        var first = method.Body.Instructions[0];

        // if (EngineGfxBridge.LightsDisabled()) return;
        il.InsertBefore(first, il.Create(OpCodes.Call, getter));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
        il.InsertBefore(first, il.Create(OpCodes.Ret));

        method.Body.MaxStackSize = Math.Max(method.Body.MaxStackSize, 1);

        log?.Invoke("[EnginePatcher] patched Clyde.DrawLightsAndFov (lighting gate)");
        return true;
    }

    private static bool PatchClydeFrameHook(ModuleDefinition module, AssemblyName host, Action<string>? log)
    {
        var clyde = module.GetType("Robust.Client.Graphics.Clyde.Clyde");
        var render = clyde?.Methods.FirstOrDefault(m =>
            m.Name == "Render" && m.HasBody && m.Parameters.Count == 0);

        if (render == null)
        {
            log?.Invoke("[EnginePatcher] Clyde.Render not found");
            return false;
        }

        var onFrame = BridgeMethod(module, host, nameof(EngineFrameBridge), "OnFrame",
            module.TypeSystem.Void);

        var il = render.Body.GetILProcessor();
        var first = render.Body.Instructions[0];

        il.InsertBefore(first, il.Create(OpCodes.Call, onFrame));

        log?.Invoke("[EnginePatcher] patched Clyde.Render (frame hook)");
        return true;
    }

    #endregion

    #region Robust.Shared: camera zoom

    private static bool PatchSharedModule(ModuleDefinition module, AssemblyName host, List<string> applied, Action<string>? log)
    {
        if (PatchEyeZoom(module, host, log))
            applied.Add("zoom");

        return applied.Count > 0;
    }

    private static bool PatchEyeZoom(ModuleDefinition module, AssemblyName host, Action<string>? log)
    {
        var eye = module.GetType("Robust.Shared.Graphics.Eye");
        if (eye == null)
        {
            log?.Invoke("[EnginePatcher] Robust.Shared.Graphics.Eye not found");
            return false;
        }

        var vector = new TypeReference("System.Numerics", "Vector2", module, module.TypeSystem.CoreLibrary);
        var bridgeMethod = BridgeMethod(module, host, nameof(EngineZoomBridge), "Scale", vector, vector);

        var patched = 0;

        foreach (var name in new[] { "GetViewMatrix", "GetViewMatrixInv", "GetViewMatrixNoOffset" })
        {
            var method = eye.Methods.FirstOrDefault(m =>
                m.Name == name &&
                m.HasBody &&
                m.Parameters.Count == 2 &&
                m.Parameters[0].ParameterType.FullName == "System.Numerics.Matrix3x2&" &&
                m.Parameters[1].ParameterType.FullName == "System.Numerics.Vector2");

            if (method == null)
            {
                log?.Invoke($"[EnginePatcher] Eye.{name}(out Matrix3x2, Vector2) not found");
                continue;
            }

            var il = method.Body.GetILProcessor();
            var first = method.Body.Instructions[0];

            // renderScale *= EngineZoomBridge.Factor before the original math runs.
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_2));
            il.InsertBefore(first, il.Create(OpCodes.Call, bridgeMethod));
            il.InsertBefore(first, il.Create(OpCodes.Starg, method.Parameters[1]));

            method.Body.MaxStackSize = Math.Max(method.Body.MaxStackSize, 2);
            patched++;
        }

        if (patched == 0)
            return false;

        log?.Invoke($"[EnginePatcher] patched {patched} Eye view matrix methods");
        return patched == 3;
    }

    #endregion

    private static MethodReference BridgeMethod(
        ModuleDefinition module,
        AssemblyName host,
        string typeName,
        string methodName,
        TypeReference returnType,
        params TypeReference[] parameters)
    {
        var hostReference = module.AssemblyReferences.FirstOrDefault(r => r.Name == host.Name);
        if (hostReference == null)
        {
            hostReference = new AssemblyNameReference(host.Name!, host.Version ?? new Version(1, 0, 0, 0));
            module.AssemblyReferences.Add(hostReference);
        }

        var type = new TypeReference("Content.Android", typeName, module, hostReference);
        var method = new MethodReference(methodName, returnType, type) { HasThis = false };

        for (var i = 0; i < parameters.Length; i++)
            method.Parameters.Add(new ParameterDefinition($"arg{i}", Mono.Cecil.ParameterAttributes.None, parameters[i]));

        return method;
    }

    private static void CleanUp(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch
        {
            // ignored - a leftover directory is harmless, the marker file keeps it from being used
        }
    }

    private static bool Verify(string path, string hostAssemblyName, List<string> labels, Action<string>? log)
    {
        try
        {
            var resolver = new TolerantResolver(Path.GetDirectoryName(path), AppContext.BaseDirectory);

            using var module = ModuleDefinition.ReadModule(path, new ReaderParameters
            {
                ReadingMode = ReadingMode.Deferred,
                AssemblyResolver = resolver,
            });

            foreach (var label in labels)
            {
                if (!VerifyOne(module, label, hostAssemblyName, log))
                    return false;
            }

            log?.Invoke($"[EnginePatcher] verification ok ({string.Join(", ", labels)})");
            return true;
        }
        catch (Exception e)
        {
            log?.Invoke($"[EnginePatcher] verification failed: {e.Message}");
            return false;
        }
    }

    private static bool VerifyOne(ModuleDefinition module, string label, string hostAssemblyName, Action<string>? log)
    {
        switch (label)
        {
            case "touch":
            {
                var method = module.GetType("Robust.Client.UserInterface.UserInterfaceManager")?
                    .Methods.FirstOrDefault(m => m.Name == "TouchFinger");
                return CallsBridge(method, nameof(EngineTouchBridge), "Handle", hostAssemblyName, log);
            }

            case "lights":
            {
                var method = module.GetType("Robust.Client.Graphics.Clyde.Clyde")?
                    .Methods.FirstOrDefault(m => m.Name == "DrawLightsAndFov");
                return CallsBridge(method, nameof(EngineGfxBridge), "LightsDisabled", hostAssemblyName, log);
            }

            case "frames":
            {
                var method = module.GetType("Robust.Client.Graphics.Clyde.Clyde")?
                    .Methods.FirstOrDefault(m => m.Name == "Render" && m.Parameters.Count == 0);
                return CallsBridge(method, nameof(EngineFrameBridge), "OnFrame", hostAssemblyName, log);
            }

            case "zoom":
            {
                var eye = module.GetType("Robust.Shared.Graphics.Eye");
                if (eye == null)
                    return false;

                foreach (var name in new[] { "GetViewMatrix", "GetViewMatrixInv", "GetViewMatrixNoOffset" })
                {
                    var method = eye.Methods.FirstOrDefault(m => m.Name == name && m.HasBody);
                    if (method == null ||
                        !method.Body.Instructions.Any(i =>
                            i.OpCode == OpCodes.Call &&
                            i.Operand is MethodReference reference &&
                            reference.DeclaringType.Name == nameof(EngineZoomBridge) &&
                            reference.Name == "Scale"))
                    {
                        log?.Invoke($"[EnginePatcher] verification: Eye.{name} is not patched");
                        return false;
                    }
                }

                return true;
            }

            default:
                return true;
        }
    }

    private static bool CallsBridge(MethodDefinition? method, string typeName, string methodName, string hostAssemblyName, Action<string>? log)
    {
        if (method?.HasBody != true)
            return false;

        var found = method.Body.Instructions.Any(i =>
            i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference reference &&
            reference.DeclaringType.Name == typeName &&
            reference.Name == methodName &&
            reference.DeclaringType.Scope is AssemblyNameReference assembly &&
            assembly.Name == hostAssemblyName);

        if (!found)
            log?.Invoke($"[EnginePatcher] verification: {methodName} call is missing in {method.DeclaringType.Name}.{method.Name}");

        return found;
    }
}
