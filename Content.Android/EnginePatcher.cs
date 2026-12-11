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
///     assemblies inside the APK are not used. This rewriter applies the touch fix to
///     <c>Robust.Client.dll</c> before it is loaded: <c>UserInterfaceManager.TouchFinger</c> is
///     replaced with a call into <see cref="EngineTouchBridge"/>, which does the actual work with
///     reflection so it stays compatible with different engine versions.
///
///     Everything is fail-safe: if the target method or its API is missing, the original engine
///     directory is returned and the game runs with stock behaviour.
/// </remarks>
public static class EnginePatcher
{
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
        ///     next to the engine, so pre-fill the stubs with the referenced type names as enums.
        /// </summary>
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
            var module = stub.MainModule;
            var parent = reference.DeclaringType;

            if (parent != null)
            {
                AddStubType(stub, parent);
                var parentDef = FindNested(module, parent.FullName);
                if (parentDef != null && parentDef.NestedTypes.All(t => t.Name != reference.Name))
                {
                    var nested = new TypeDefinition(reference.Namespace, reference.Name,
                        Mono.Cecil.TypeAttributes.NestedPublic | Mono.Cecil.TypeAttributes.Sealed,
                        module.TypeSystem.Object);
                    parentDef.NestedTypes.Add(nested);
                }

                return;
            }

            if (module.GetType(reference.FullName) != null)
                return;

            // Enum-ness is what Cecil checks for constants; everything else only has to exist.
            var type = new TypeDefinition(reference.Namespace, reference.Name,
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Sealed,
                module.TypeSystem.Object);
            module.Types.Add(type);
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
    ///     Bump when the injected code changes so cached patched engines are rebuilt.
    /// </summary>
    public const string PatchVersion = "1";

    private const string ClientAssembly = "Robust.Client.dll";
    private const string MarkerFile = ".engine-patch";

    /// <summary>
    ///     Returns a directory containing the patched engine, or <paramref name="engineDirectory"/>
    ///     when patching is not possible.
    /// </summary>
    public static string TryPatch(string engineDirectory, Action<string>? log = null)
    {
        try
        {
            var trimmed = engineDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var source = Path.Combine(trimmed, ClientAssembly);
            if (!File.Exists(source))
            {
                log?.Invoke($"[EnginePatcher] {ClientAssembly} not found in {trimmed}");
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
                if (string.Equals(name, ClientAssembly, StringComparison.OrdinalIgnoreCase))
                    continue;

                File.Copy(file, Path.Combine(patchedDir, name), overwrite: true);
            }

            var hostAssembly = typeof(EngineTouchBridge).Assembly.GetName();
            var target = Path.Combine(patchedDir, ClientAssembly);

            var resolver = new TolerantResolver(trimmed, AppContext.BaseDirectory);

            using (var module = ModuleDefinition.ReadModule(source, new ReaderParameters
                   {
                       ReadingMode = ReadingMode.Deferred,
                       AssemblyResolver = resolver,
                   }))
            {
                resolver.PrepareStubs(module);

                if (!PatchTouchFinger(module, hostAssembly, log))
                {
                    log?.Invoke("[EnginePatcher] touch patch not applicable, using stock engine");
                    CleanUp(patchedDir);
                    return engineDirectory;
                }

                module.Write(target);
            }

            if (!Verify(target, hostAssembly.Name ?? "Content.Android", log))
            {
                log?.Invoke("[EnginePatcher] patched assembly failed verification, using stock engine");
                CleanUp(patchedDir);
                return engineDirectory;
            }

            File.WriteAllText(marker, $"{PatchVersion} {hostAssembly.FullName}");
            log?.Invoke($"[EnginePatcher] patched engine ready at {patchedDir}");
            return patchedDir;
        }
        catch (Exception e)
        {
            log?.Invoke($"[EnginePatcher] failed: {e}");
            return engineDirectory;
        }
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

        // Already patched by an earlier run?
        foreach (var reference in module.AssemblyReferences)
        {
            if (reference.Name == host.Name)
            {
                log?.Invoke("[EnginePatcher] engine is already patched");
                return true;
            }
        }

        var hostReference = new AssemblyNameReference(host.Name!, host.Version ?? new Version(1, 0, 0, 0));
        module.AssemblyReferences.Add(hostReference);

        var bridgeType = new TypeReference("Content.Android", nameof(EngineTouchBridge), module, hostReference);
        var bridgeMethod = new MethodReference("Handle", module.TypeSystem.Void, bridgeType) { HasThis = false };
        bridgeMethod.Parameters.Add(new ParameterDefinition("uiManager", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.Object));
        bridgeMethod.Parameters.Add(new ParameterDefinition("finger", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.Object));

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

    private static bool Verify(string path, string hostAssemblyName, Action<string>? log)
    {
        try
        {
            var resolver = new TolerantResolver(Path.GetDirectoryName(path), AppContext.BaseDirectory);

            using var module = ModuleDefinition.ReadModule(path, new ReaderParameters
            {
                ReadingMode = ReadingMode.Deferred,
                AssemblyResolver = resolver,
                InMemory = true,
            });
            var method = module.GetType("Robust.Client.UserInterface.UserInterfaceManager")?
                .Methods.FirstOrDefault(m => m.Name == "TouchFinger");

            if (method?.HasBody != true)
                return false;

            var callsBridge = method.Body.Instructions.Any(i =>
                i.OpCode == OpCodes.Call &&
                i.Operand is MethodReference reference &&
                reference.DeclaringType.Name == nameof(EngineTouchBridge) &&
                reference.DeclaringType.Scope is AssemblyNameReference assembly &&
                assembly.Name == hostAssemblyName);

            if (!callsBridge)
            {
                log?.Invoke("[EnginePatcher] verification: bridge call is missing");
                return false;
            }

            log?.Invoke("[EnginePatcher] verification ok");
            return true;
        }
        catch (Exception e)
        {
            log?.Invoke($"[EnginePatcher] verification failed: {e.Message}");
            return false;
        }
    }
}
