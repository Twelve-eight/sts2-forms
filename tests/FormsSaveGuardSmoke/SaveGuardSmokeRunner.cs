using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace FormsSaveGuardSmoke.Run;

/// <summary>
/// TEST-ONLY save-guard smoke for the production Spire1 FormsMissingModifierSaveGuardPatch.
///
/// This carrier has NO compile-time reference to Spire1 or Forms. It exercises the engine's real
/// ModifierModel.FromSerializable path and reflects the production guard's Harmony metadata and the
/// standalone Forms entry point by name. Nothing here is a direct prefix invocation.
///
/// It never starts a run, never enters combat, never reads or writes a real save, never changes mod
/// selection or shared config, and never calls ModelDb.Init a second time.
/// </summary>
internal static class SaveGuardSmokeRunner
{
    private const string ReportEnvironmentVariable = "SPIRE1_FORM_SMOKE_REPORT";
    private const string SwitchArgument = "--forms-save-guard-smoke";
    private const string OutputFileName = "forms-save-guard-smoke.json";
    private const string Spire1Owner = "Spire1";
    private const string LegacyFormStanceModifierId = "SPIRE1-FORM_STANCE_MODIFIER";
    private const string FormStanceModifierTypeFullName = "Forms.FormsCode.FormStanceModifier";
    private const string FormsEntryPointTypeFullName = "Forms.FormsCode.Interop.FormsRuntimeEntryPoint";
    private const string AllowedReportRoot = @"G:\omp works\.tmp\forms-independent-20261005";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static int _started;

    public static void TryStart(NGame game)
    {
        if (!IsRequested(System.Environment.GetCommandLineArgs()))
            return;
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        TaskHelper.RunSafely(RunGuardedAsync(game));
    }

    /// <summary>
    /// Fail-closed outer guard: if RunAndQuitAsync itself faults before it could report (or inside its
    /// own terminal path), a minimal failure report is still written and the process still exits
    /// non-zero. Exceptions are never swallowed into a silent no-op.
    /// </summary>
    private static async Task RunGuardedAsync(NGame game)
    {
        try
        {
            await RunAndQuitAsync(game);
        }
        catch (Exception exception)
        {
            MainFile.Logger.Error("[FormsSaveGuardSmoke] unhandled smoke failure: " + exception);
            try
            {
                WriteJson(new Dictionary<string, object?>
                {
                    ["status"] = "failed",
                    ["testOnly"] = true,
                    ["finalPassed"] = false,
                    ["exitCode"] = 1,
                    ["failure"] = "unhandled smoke failure: " + exception,
                    ["finishedUtc"] = DateTimeOffset.UtcNow.ToString("O")
                });
            }
            catch (Exception writeException)
            {
                MainFile.Logger.Error("[FormsSaveGuardSmoke] failure report write also failed: " + writeException.Message);
            }
            await QuitOnMainThreadAsync(game, 1);
        }
    }

    private static bool IsRequested(IReadOnlyList<string> args)
        => args.Any(arg => string.Equals(arg.Trim(), SwitchArgument, StringComparison.OrdinalIgnoreCase));

    private static async Task RunAndQuitAsync(NGame game)
    {
        var payload = new Dictionary<string, object?>
        {
            ["status"] = "failed",
            ["testOnly"] = true,
            ["claim"] = "actual ModifierModel.FromSerializable path after the production Spire1 save guard is installed; no cross-process old-save claim",
            ["startedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["reportEnv"] = System.Environment.GetEnvironmentVariable(ReportEnvironmentVariable) ?? "",
            ["checks"] = new List<object?>()
        };

        int exitCode = 1;
        try
        {
            exitCode = await RunChecksAsync(game, payload);
        }
        catch (Exception exception)
        {
            payload["failure"] = exception.ToString();
            MainFile.Logger.Error("[FormsSaveGuardSmoke] smoke threw: " + exception);
        }
        finally
        {
            payload["finishedUtc"] = DateTimeOffset.UtcNow.ToString("O");
            payload["exitCode"] = exitCode;
            payload["finalPassed"] = exitCode == 0;
            payload["status"] = exitCode == 0 ? "completed" : "failed";
            JsonWriteResult write = WriteJson(payload);
            payload["evidenceWriteSucceeded"] = write.Succeeded;
            if (!write.Succeeded)
            {
                // The evidence file must never claim success when the write failed: re-emit with the
                // real terminal state and a non-zero exit code.
                MainFile.Logger.Error("[FormsSaveGuardSmoke] evidence write failed: " + write.Failure);
                exitCode = 1;
                payload["exitCode"] = exitCode;
                payload["finalPassed"] = false;
                payload["status"] = "failed";
                payload["failure"] = string.IsNullOrEmpty(payload["failure"]?.ToString())
                    ? "evidence write failed: " + write.Failure
                    : payload["failure"] + "; evidence write failed: " + write.Failure;
                WriteJson(payload);
            }
            await QuitOnMainThreadAsync(game, exitCode);
        }
    }

    private static async Task<int> RunChecksAsync(NGame game, Dictionary<string, object?> payload)
    {
        await WaitWithTimeoutAsync(
            () => game.GameStartupComplete,
            TimeSpan.FromSeconds(120),
            "game startup completion");

        bool patchesHealthy = MainFile.PatchesHealthy;
        payload["carrierPatchesHealthy"] = patchesHealthy;
        payload["carrierPatchFailure"] = MainFile.LastPatchFailure;
        if (!patchesHealthy)
        {
            payload["failure"] = "carrier NGame._Ready patch was not installed: " + MainFile.LastPatchFailure;
            return 1;
        }

        var checks = (List<object?>)payload["checks"]!;
        bool allPassed = true;

        // Every engine-facing probe runs on the Godot main thread after startup completion; the
        // carrier never touches ModelDb/Harmony patch state from a worker continuation.
        CheckResult ownerCheck = await RunCheckOnMainThreadAsync(
            () => CheckGuardOwner(payload), checks, "guard-owner");
        allPassed &= ownerCheck.Passed;

        CheckResult identityCheck = await RunCheckOnMainThreadAsync(
            () => CheckFormStanceIdentity(payload), checks, "form-stance-identity");
        allPassed &= identityCheck.Passed;

        CheckResult vanillaCheck = await RunCheckOnMainThreadAsync(
            () => CheckVanillaModifierRoundTrip(payload), checks, "vanilla-modifier-round-trip");
        allPassed &= vanillaCheck.Passed;

        CheckResult unknownCheck = await RunCheckOnMainThreadAsync(
            () => CheckUnknownModifierStillDeprecated(payload), checks, "unknown-modifier-deprecated");
        allPassed &= unknownCheck.Passed;

        payload["allChecksPassed"] = allPassed;
        if (!allPassed)
            payload["failure"] = "one or more save-guard smoke checks failed; see checks[]";
        return allPassed ? 0 : 1;
    }

    // ------------------------------------------------------------------ check 1: real patch owner

    private static void CheckGuardOwner(Dictionary<string, object?> payload)
    {
        MethodInfo fromSerializable = AccessTools.Method(
            typeof(ModifierModel),
            nameof(ModifierModel.FromSerializable),
            new[] { typeof(SerializableModifier) })
            ?? throw new InvalidOperationException("ModifierModel.FromSerializable(SerializableModifier) was not found.");

        var info = Harmony.GetPatchInfo(fromSerializable);
        var owners = new List<object?>();
        if (info != null)
        {
            foreach (HarmonyLib.Patch patch in info.Prefixes)
            {
                owners.Add(new Dictionary<string, object?>
                {
                    ["owner"] = patch.owner,
                    ["priority"] = patch.priority,
                    ["method"] = patch.PatchMethod.DeclaringType?.FullName + "." + patch.PatchMethod.Name,
                    ["returnType"] = patch.PatchMethod.ReturnType.FullName,
                    ["parameters"] = patch.PatchMethod.GetParameters()
                        .Select(p => p.ParameterType.FullName + " " + p.Name).ToArray()
                });
            }
        }

        payload["guardOwner"] = new Dictionary<string, object?>
        {
            ["target"] = fromSerializable.DeclaringType?.FullName + "." + fromSerializable.Name,
            ["targetParameters"] = fromSerializable.GetParameters().Select(p => p.ParameterType.FullName).ToArray(),
            ["allPrefixOwners"] = owners,
            ["hasPatchInfo"] = info != null
        };

        HarmonyLib.Patch? spire1Prefix = info?.Prefixes.FirstOrDefault(p => string.Equals(p.owner, Spire1Owner, StringComparison.Ordinal));
        if (spire1Prefix is null)
        {
            throw new InvalidOperationException(
                "no Harmony prefix under owner '" + Spire1Owner + "' on ModifierModel.FromSerializable; the production save guard is not installed in this process, so this scenario is NOT accepted.");
        }

        MethodInfo method = spire1Prefix.PatchMethod;
        Type[] parameterTypes = method.GetParameters().Select(p => p.ParameterType).ToArray();
        if (method.ReturnType != typeof(bool)
            || parameterTypes.Length != 1
            || parameterTypes[0] != typeof(SerializableModifier))
        {
            throw new InvalidOperationException(
                "Spire1 prefix signature mismatch: expected static bool Prefix(SerializableModifier), found "
                + method.ReturnType.FullName + " " + method.Name + "("
                + string.Join(",", parameterTypes.Select(t => t.FullName)) + ").");
        }

        payload["guardPrefixSignature"] = method.ReturnType.FullName + " " + method.Name + "("
            + string.Join(",", parameterTypes.Select(t => t.FullName)) + ")";
        payload["guardPrefixPriority"] = spire1Prefix.priority;
        payload["guardPrefixOwnerConfirmed"] = true;
    }

    // ------------------------------------------------------------------ check 2: exact Forms identity

    private static void CheckFormStanceIdentity(Dictionary<string, object?> payload)
    {
        string category = ModelDb.GetCategory(typeof(ModifierModel));
        var raw = new SerializableModifier
        {
            Id = new ModelId(category, LegacyFormStanceModifierId),
            Props = null
        };

        payload["formStanceRaw"] = new Dictionary<string, object?>
        {
            ["category"] = category,
            ["entry"] = LegacyFormStanceModifierId,
            ["categorySource"] = "ModelDb.GetCategory(typeof(ModifierModel)) (engine identity generation, not a literal)"
        };

        Assembly? formsAssembly = FindSingleAssembly("Forms");
        Type? formsType = formsAssembly?.GetType(FormStanceModifierTypeFullName, throwOnError: false);
        bool? formsIsAvailable = TryReadFormsAvailability(formsAssembly, payload);
        payload["formsAssemblyLoaded"] = formsAssembly != null;
        payload["formsTypeFound"] = formsType != null;
        payload["formsIsAvailable"] = formsIsAvailable;

        ModifierModel? resolved = null;
        Exception? caught = null;
        try
        {
            resolved = ModifierModel.FromSerializable(raw);
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        payload["formStanceResolution"] = new Dictionary<string, object?>
        {
            ["returnedType"] = resolved?.GetType().FullName,
            ["returnedId"] = resolved?.Id.ToString(),
            ["exceptionType"] = caught?.GetType().FullName,
            ["exceptionMessage"] = caught?.Message
        };

        if (caught != null)
        {
            // Forms/Watcher absent or unavailable: the guard must fail loudly, never DeprecatedModifier.
            // If the reflected Forms entry point reported IsAvailable == true, the guard must have
            // allowed the load instead; an exception there is a real failure, not a fail-closed pass.
            if (formsIsAvailable == true)
            {
                throw new InvalidOperationException(
                    "FormsRuntimeEntryPoint.IsAvailable reflected true, yet the guarded FromSerializable threw "
                    + caught.GetType().FullName + ": " + caught.Message, caught);
            }

            if (caught is InvalidOperationException)
            {
                if (resolved != null)
                    throw new InvalidOperationException("both a result and an exception were observed for the Forms identity.");
                payload["formStanceFailClosed"] = true;
                return;
            }

            throw new InvalidOperationException(
                "Forms identity resolution threw " + caught.GetType().FullName
                + " instead of InvalidOperationException; the guard contract is not met.", caught);
        }

        if (resolved is null)
            throw new InvalidOperationException("Forms identity resolution returned null.");

        if (string.Equals(resolved.GetType().FullName, "MegaCrit.Sts2.Core.Models.Modifiers.DeprecatedModifier", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "the exact SPIRE1-FORM_STANCE_MODIFIER identity silently degraded to DeprecatedModifier; the save guard did not protect the load.");
        }

        if (formsType == null)
        {
            throw new InvalidOperationException(
                "Forms assembly was absent or the FormStanceModifier type was not found, yet FromSerializable returned "
                + resolved.GetType().FullName + "; expected an explicit InvalidOperationException instead.");
        }

        if (resolved.GetType() != formsType)
        {
            throw new InvalidOperationException(
                "FromSerializable returned " + resolved.GetType().FullName + " instead of " + formsType.FullName + ".");
        }

        if (!string.Equals(resolved.Id.Entry, LegacyFormStanceModifierId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "resolved Forms modifier Id.Entry was '" + resolved.Id.Entry + "', expected '" + LegacyFormStanceModifierId + "'.");
        }

        payload["formStanceFailClosed"] = false;
        payload["formStanceResolvedExact"] = true;
        payload["formStanceActualType"] = resolved.GetType().FullName;
        payload["formStanceActualId"] = resolved.Id.ToString();
    }

    // ------------------------------------------------------------------ check 3: vanilla round trip

    private static void CheckVanillaModifierRoundTrip(Dictionary<string, object?> payload)
    {
        ModifierModel canonical = ModelDb.GoodModifiers
            .Concat(ModelDb.BadModifiers)
            .FirstOrDefault(m => m.GetType().Assembly == typeof(ModifierModel).Assembly)
            ?? throw new InvalidOperationException("no vanilla ModifierModel candidate was found in ModelDb.GoodModifiers/BadModifiers.");

        ModifierModel mutable = canonical.ToMutable();
        SerializableModifier serialized = mutable.ToSerializable();
        ModifierModel roundTripped = ModifierModel.FromSerializable(serialized);

        payload["vanillaRoundTrip"] = new Dictionary<string, object?>
        {
            ["canonicalType"] = canonical.GetType().FullName,
            ["canonicalId"] = canonical.Id.ToString(),
            ["serializedId"] = serialized.Id?.ToString(),
            ["roundTrippedType"] = roundTripped.GetType().FullName,
            ["roundTrippedId"] = roundTripped.Id.ToString()
        };

        if (!string.Equals(serialized.Id?.ToString(), canonical.Id.ToString(), StringComparison.Ordinal))
            throw new InvalidOperationException("vanilla ToSerializable did not preserve the canonical identity.");

        if (roundTripped.GetType() != canonical.GetType())
        {
            throw new InvalidOperationException(
                "vanilla round trip changed type: " + canonical.GetType().FullName + " -> " + roundTripped.GetType().FullName + ".");
        }

        if (!string.Equals(roundTripped.Id.ToString(), canonical.Id.ToString(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "vanilla round trip changed identity: " + canonical.Id + " -> " + roundTripped.Id + ".");
        }

        payload["vanillaIdentityPreserved"] = true;
    }

    // ------------------------------------------------------------------ check 4: unknown still deprecated

    private static void CheckUnknownModifierStillDeprecated(Dictionary<string, object?> payload)
    {
        string category = ModelDb.GetCategory(typeof(ModifierModel));
        string unknownEntry = "__FORMS_SAVE_GUARD_SMOKE_UNKNOWN_" + Guid.NewGuid().ToString("N");
        var raw = new SerializableModifier
        {
            Id = new ModelId(category, unknownEntry),
            Props = null
        };

        if (ModelDb.GetByIdOrNull<ModifierModel>(raw.Id) != null)
            throw new InvalidOperationException("the generated unknown modifier id unexpectedly exists in ModelDb.");

        ModifierModel resolved = ModifierModel.FromSerializable(raw);
        payload["unknownModifier"] = new Dictionary<string, object?>
        {
            ["entry"] = unknownEntry,
            ["category"] = category,
            ["returnedType"] = resolved.GetType().FullName,
            ["returnedId"] = resolved.Id.ToString()
        };

        if (resolved.GetType() != typeof(MegaCrit.Sts2.Core.Models.Modifiers.DeprecatedModifier))
        {
            throw new InvalidOperationException(
                "a precise non-Forms unknown modifier did not take the engine DeprecatedModifier path; got "
                + resolved.GetType().FullName + ". The guard may be blocking all unknown modifiers.");
        }

        payload["unknownModifierStillDeprecated"] = true;
        payload["guardDoesNotBlockAllUnknown"] = true;
    }

    // ------------------------------------------------------------------ reflection helpers

    private static bool? TryReadFormsAvailability(Assembly? formsAssembly, Dictionary<string, object?> payload)
    {
        if (formsAssembly is null)
            return null;

        try
        {
            Type? entryPoint = formsAssembly.GetType(FormsEntryPointTypeFullName, throwOnError: false);
            payload["formsEntryPointFound"] = entryPoint != null;
            if (entryPoint is null)
                return null;

            PropertyInfo? property = entryPoint.GetProperty(
                "IsAvailable",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            if (property is null || property.PropertyType != typeof(bool))
            {
                payload["formsEntryPointSignature"] = "IsAvailable is not a public static bool property";
                return null;
            }

            MethodInfo? getter = property.GetGetMethod(nonPublic: false);
            if (getter is null || !getter.IsStatic || getter.GetParameters().Length != 0)
            {
                payload["formsEntryPointSignature"] = "IsAvailable getter is not a public static parameterless getter";
                return null;
            }

            payload["formsEntryPointSignature"] = "public static bool IsAvailable { get; }";
            return getter.Invoke(null, null) is bool value ? value : null;
        }
        catch (Exception exception)
        {
            payload["formsAvailabilityProbeFailure"] = exception.GetType().FullName + ": " + exception.Message;
            return null;
        }
    }

    private static Assembly? FindSingleAssembly(string simpleName)
    {
        Assembly[] matches = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => string.Equals(a.GetName().Name, simpleName, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
            return null;
        if (matches.Length > 1)
            throw new InvalidOperationException("expected at most one loaded '" + simpleName + "' assembly, found " + matches.Length + ".");
        return matches[0];
    }

    // ------------------------------------------------------------------ main-thread + evidence

    private static async Task<CheckResult> RunCheckOnMainThreadAsync(Action action, List<object?> checks, string name)
    {
        var entry = new Dictionary<string, object?>
        {
            ["name"] = name,
            ["status"] = "failed"
        };

        try
        {
            await InvokeOnMainThreadAsync(() =>
            {
                action();
                return true;
            });
            entry["status"] = "passed";
            checks.Add(entry);
            return new CheckResult(true, null);
        }
        catch (Exception exception)
        {
            entry["failure"] = exception.GetType().FullName + ": " + exception.Message;
            checks.Add(entry);
            MainFile.Logger.Error("[FormsSaveGuardSmoke] check " + name + " failed: " + exception);
            return new CheckResult(false, exception);
        }
    }

    private static async Task WaitWithTimeoutAsync(Func<Task> operationFactory, TimeSpan timeout, string description)
    {
        // Access the engine node only on the Godot main thread; the returned Task is then awaited here
        // (never IsCompleted-polled) so a faulted or cancelled startup task surfaces as a failure
        // instead of being mistaken for a completed startup.
        Task startup = await InvokeOnMainThreadAsync(operationFactory);
        Task completed = await Task.WhenAny(startup, Task.Delay(timeout));
        if (completed != startup)
            throw new TimeoutException("timed out waiting for " + description + " within " + timeout.TotalSeconds + "s.");
        await startup;
    }

    private static Task<T> InvokeOnMainThreadAsync<T>(Func<T> operation)
    {
        if (NGame.IsMainThread())
        {
            try { return Task.FromResult(operation()); }
            catch (Exception exception) { return Task.FromException<T>(exception); }
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Callable.From(() =>
            {
                try { completion.TrySetResult(operation()); }
                catch (Exception exception) { completion.TrySetException(exception); }
            }).CallDeferred();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }

        return completion.Task;
    }

    private static async Task QuitOnMainThreadAsync(NGame game, int exitCode)
    {
        try
        {
            await InvokeOnMainThreadAsync(() =>
            {
                game.GetTree().Quit(exitCode);
                return true;
            });
        }
        catch (Exception exception)
        {
            MainFile.Logger.Error("[FormsSaveGuardSmoke] quit failed: " + exception.Message);
        }
    }

    private static JsonWriteResult WriteJson(Dictionary<string, object?> payload)
    {
        string? configured = System.Environment.GetEnvironmentVariable(ReportEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured))
            return new JsonWriteResult(false, null, ReportEnvironmentVariable + " is not configured");

        try
        {
            string directory = Path.GetFullPath(configured);
            string allowed = Path.GetFullPath(AllowedReportRoot);
            if (!directory.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                return new JsonWriteResult(false, null, "refusing to write evidence outside " + allowed + ": " + directory);

            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, OutputFileName);
            File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions));
            return new JsonWriteResult(true, path, null);
        }
        catch (Exception exception)
        {
            return new JsonWriteResult(false, null, exception.ToString());
        }
    }

    private sealed record CheckResult(bool Passed, Exception? Failure);
    private sealed record JsonWriteResult(bool Succeeded, string? FilePath, string? Failure);
}