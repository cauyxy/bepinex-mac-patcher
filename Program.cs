// BepInEx macOS 26 + Apple Silicon Preloader Patcher
//
// Patches BepInEx.Preloader.dll to make it work on macOS 26.
//
// Background:
//   BepInEx's RuntimeFixes call MonoMod.RuntimeDetour.DetourHelper.GetIdentifiable() which
//   returns null on macOS 26's Mono runtime, causing NullReferenceException in the preloader
//   before any plugins can load. These three Apply() methods are patched to no-ops since they
//   only affect console output formatting and debug stack traces — not mod functionality.
//
// Usage:
//   dotnet run -- <path-to-BepInEx.Preloader.dll>
//
// Re-run this after every BepInEx update.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

return Run(args);

static int Run(string[] args)
{
    if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]))
    {
        PrintUsage();
        return 1;
    }

    var dllPath = args[0];
    Console.WriteLine($"[patcher] target_dll={dllPath}");
    if (!File.Exists(dllPath))
    {
        Console.Error.WriteLine($"File not found: {dllPath}");
        PrintUsage();
        return 1;
    }

    try
    {
        var result = PreloaderPatcher.ApplyPatch(dllPath);
        Console.WriteLine($"\nDone. {result.PatchedMethods}/{PreloaderPatcher.RequiredTargetCount} methods patched.");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Patch failed: {ex.Message}");
        return 1;
    }
}

static void PrintUsage()
{
    Console.Error.WriteLine("Usage: dotnet run -- <path-to-BepInEx.Preloader.dll>");
}

internal static class PreloaderPatcher
{
    private static readonly string[] TargetTypes =
    {
        "BepInEx.Preloader.RuntimeFixes.ConsoleSetOutFix",
        "BepInEx.Preloader.RuntimeFixes.HarmonyInteropFix",
        "BepInEx.Preloader.RuntimeFixes.UnityPatches",
    };

    public static int RequiredTargetCount => TargetTypes.Length;

    public static PatchResult ApplyPatch(string dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath))
            throw new ArgumentException("DLL path must not be empty.", nameof(dllPath));

        if (!File.Exists(dllPath))
            throw new FileNotFoundException("Preloader DLL not found.", dllPath);

        var backupPath = dllPath + ".bak";
        var tempPath = dllPath + ".patched";
        Console.WriteLine($"[patcher] backup_path={backupPath}");
        Console.WriteLine($"[patcher] temp_path={tempPath}");
        Console.WriteLine("[patcher] phase=load_module");

        try
        {
            using var module = ModuleDefMD.Load(dllPath);
            Console.WriteLine("[patcher] phase=resolve_targets");
            var methods = ResolvePatchTargets(module);
            Console.WriteLine($"[patcher] targets_resolved={methods.Count}");

            Console.WriteLine("[patcher] phase=backup");
            var backupCreated = EnsureBackup(dllPath, backupPath);

            Console.WriteLine("[patcher] phase=patch_methods");
            foreach (var method in methods)
            {
                Console.WriteLine($"Patching {method.FullName} ({method.Body!.Instructions.Count} instructions -> ret)");
                method.Body.Instructions.Clear();
                method.Body.Variables.Clear();
                method.Body.ExceptionHandlers.Clear();
                method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
            }

            Console.WriteLine("[patcher] phase=write_temp");
            module.Write(tempPath);
            Console.WriteLine("[patcher] temp_write_complete");

            Console.WriteLine("[patcher] phase=replace_original");
            File.Move(tempPath, dllPath, overwrite: true);
            Console.WriteLine("[patcher] replace_complete");
            return new PatchResult(methods.Count, backupCreated, backupPath);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
                Console.WriteLine("[patcher] cleaned_temp_file=true");
            }
        }
    }

    private static bool EnsureBackup(string dllPath, string backupPath)
    {
        if (File.Exists(backupPath))
        {
            Console.WriteLine($"[patcher] backup_reused=true path={backupPath}");
            return false;
        }

        File.Copy(dllPath, backupPath, overwrite: false);
        Console.WriteLine($"[patcher] backup_created=true path={backupPath}");
        return true;
    }

    private static List<MethodDef> ResolvePatchTargets(ModuleDefMD module)
    {
        var methods = new List<MethodDef>(TargetTypes.Length);
        var missingTargets = new List<string>();

        foreach (var typeName in TargetTypes)
        {
            Console.WriteLine($"[patcher] checking_type={typeName}");
            var type = module.Find(typeName, isReflectionName: false);
            if (type == null)
            {
                Console.WriteLine($"[patcher] missing_type={typeName}");
                missingTargets.Add(typeName);
                continue;
            }

            Console.WriteLine($"[patcher] found_type={typeName}");
            var method = type.Methods.FirstOrDefault(candidate => candidate.Name == "Apply");
            if (method?.Body == null)
            {
                Console.WriteLine($"[patcher] missing_method={typeName}.Apply");
                missingTargets.Add($"{typeName}.Apply");
                continue;
            }

            Console.WriteLine(
                $"[patcher] found_method={method.FullName} instruction_count={method.Body.Instructions.Count}"
            );
            methods.Add(method);
        }

        if (missingTargets.Count > 0)
        {
            throw new InvalidOperationException(
                "Required patch targets missing: " + string.Join(", ", missingTargets)
            );
        }

        return methods;
    }
}

internal sealed record PatchResult(int PatchedMethods, bool BackupCreated, string BackupPath);
