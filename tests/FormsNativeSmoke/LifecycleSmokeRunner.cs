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
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using Forms.FormsCode;

namespace FormsNativeSmoke.Run;

/// <summary>
/// TEST-ONLY lifecycle smoke for the standalone Forms mod.
///
/// It is explicitly opt-in (--forms-lifecycle-smoke) and runs only in a process where the
/// production Forms.dll is already loaded by the mod loader. It answers four narrow questions:
///
///   1. after ModelDb is ready, is FormStanceWatcherBridge actually Bound?
///   2. do repeated MainFile.Initialize() / FormStanceWatcherBridge.TryBind() calls stack
///      patches under the two Forms Harmony owners ("Forms" and
///      "Forms.FormStanceMode.Watcher")?
///   3. when a SECOND assembly with the same simple name "Watcher" but a different identity is
///      loaded from the already-loaded Watcher's bytes, does the real main-thread pump consume
///      the AssemblyLoad notification and fail closed (Terminal) instead of reusing the stale
///      binding?
///   4. after Shutdown() is called twice, are there no patches left under either Forms owner?
///
/// HONEST BOUNDARY: this reproduces same-simple-name / different-identity assembly isolation.
/// It is NOT a true unload or hot-swap proof. Assembly.Load(byte[]) cannot be unloaded from the
/// default load context, so the duplicate assembly object intentionally stays resident; the test
/// only proves the bridge stops exposing the stale binding and requires a restart.
///
/// It deliberately does NOT call ModelDb.Init a second time (that would mutate the engine cache).
/// </summary>
internal static class LifecycleSmokeRunner
{
    private const string ReportEnvironmentVariable = "SPIRE1_FORM_SMOKE_REPORT";
    private const string SwitchArgument = "--forms-lifecycle-smoke";
    private const string BridgeOwner = "Forms.FormStanceMode.Watcher";
    private const string FormsOwner = "Forms";
    private const string SafetyOwner = "Forms.FormStanceSafety";
    private const string RemoveTargetIdentity =
        "MegaCrit.Sts2.Core.Commands.PowerCmd.Remove(MegaCrit.Sts2.Core.Models.PowerModel power)";
    private const string PlayTargetIdentity =
        "MegaCrit.Sts2.Core.GameActions.PlayCardAction.ExecuteAction()";
    private const string AutoPlayTargetIdentity =
        "MegaCrit.Sts2.Core.Commands.CardCmd.AutoPlay("
        + "MegaCrit.Sts2.Core.GameActions.Multiplayer.PlayerChoiceContext choiceContext,"
        + "MegaCrit.Sts2.Core.Models.CardModel card,MegaCrit.Sts2.Core.Entities.Creatures.Creature target,"
        + "MegaCrit.Sts2.Core.Entities.Cards.AutoPlayType type,System.Boolean skipXCapture,System.Boolean skipCardPileVisuals)";
    private const string SafetyPrefixType = "Forms.FormsCode.FormStanceSafetyGuard";
    private const int BridgeTimeoutSeconds = 120;
    private const int TerminalTimeoutSeconds = 30;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static int _started;

    public static void TryStart(NGame game)
    {
        if (!IsRequested(System.Environment.GetCommandLineArgs()))
            return;
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        TaskHelper.RunSafely(RunAndQuitAsync(game));
    }

    private static bool IsRequested(IReadOnlyList<string> args)
        => args.Any(arg => string.Equals(arg.Trim(), SwitchArgument, StringComparison.OrdinalIgnoreCase));

    private static async Task RunAndQuitAsync(NGame game)
    {
        var payload = new Dictionary<string, object?>
        {
            ["status"] = "failed",
            ["testOnly"] = true,
            ["claim"] = "same-simple-name multi-assembly isolation only; NOT a true unload/hot-swap",
            ["startedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["mainSmokeReportEnv"] = System.Environment.GetEnvironmentVariable(ReportEnvironmentVariable) ?? ""
        };
        int exitCode = 1;
        try
        {
            exitCode = await RunChecksAsync(game, payload);
        }
        catch (Exception exception)
        {
            payload["failure"] = exception.ToString();
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] lifecycle smoke threw: " + exception);
        }
        finally
        {
            payload["status"] = exitCode == 0 ? "completed" : "failed";
            payload["finishedUtc"] = DateTimeOffset.UtcNow.ToString("O");
            WriteJson(payload);
            await QuitOnMainThreadAsync(game, exitCode);
        }
    }

    private static async Task<int> RunChecksAsync(NGame game, Dictionary<string, object?> payload)
    {
        // 1. Wait for the real ModelDb-driven bind on the main thread.
        bool bound = await WaitForAsync(
            () => FormStanceWatcherBridge.TryBind() && FormStanceWatcherBridge.IsAvailable,
            TimeSpan.FromSeconds(BridgeTimeoutSeconds));
        payload["bridgeBound"] = bound;
        payload["boundTargets"] = FormStanceWatcherBridge.BoundTargets.ToArray();
        if (!bound)
        {
            payload["failure"] = "Forms bridge was not Bound within the bounded wait: "
                + FormStanceWatcherBridge.UnavailableReason;
            return 1;
        }

        // 2. Repeated Initialize/TryBind must not stack patches under either Forms owner.
        var before = CountOwnerPatches();
        Dictionary<string, object?> safetyBound = SafetyGuardEvidence();
        payload["safetyGuardBound"] = safetyBound;
        bool safetyBoundOk = SafetyGuardProof(safetyBound);
        for (int i = 0; i < 3; i++)
        {
            await InvokeOnMainThreadAsync(() =>
            {
                // Fully qualified: MainFile here is the PRODUCTION Forms initializer, not this
                // test carrier's own MainFile. Re-running the production initializer must be
                // idempotent and must not stack patches under either Forms owner.
                Forms.FormsCode.MainFile.Initialize();
                FormStanceWatcherBridge.TryBind();
                return true;
            });
        }
        var after = CountOwnerPatches();
        payload["ownerPatchCountBefore"] = OwnerPatchCounts(before);
        payload["ownerPatchCountAfter"] = OwnerPatchCounts(after);
        bool noStacking = SameCounts(before, after);
        payload["repeatedInitializeDidNotStackPatches"] = noStacking;

        // 3. Same simple name, different identity: load a second Watcher from the first one's bytes.
        Dictionary<string, object?> duplicate = await LoadDuplicateWatcherAsync();
        payload["duplicateAssembly"] = duplicate;
        if (duplicate.TryGetValue("loaded", out object? loaded) && loaded is true)
        {
            bool terminal = await WaitForAsync(
                () => !FormStanceWatcherBridge.IsAvailable
                    && FormStanceWatcherBridge.UnavailableReason.Contains("identity changed", StringComparison.Ordinal),
                TimeSpan.FromSeconds(TerminalTimeoutSeconds));
            payload["bridgeFailedClosedAfterDuplicate"] = terminal;
            payload["unavailableReasonAfterDuplicate"] = FormStanceWatcherBridge.UnavailableReason;
            payload["terminalRequiresRestart"] = terminal;
        }
        else
        {
            // Not safely implementable in this process: report the reason, do not fabricate a pass.
            payload["bridgeFailedClosedAfterDuplicate"] = "not-attempted";
            payload["duplicateBlockedReason"] = duplicate.TryGetValue("failure", out object? reason)
                ? reason
                : "unknown";
        }

        // 3b. Engine guard owner proof after duplicate identity: exactly three prefixes under
        // Forms.FormStanceSafety on Remove, ExecuteAction and the six-parameter AutoPlay target.
        // This is read from Harmony metadata (owner + patched method + patch type), NOT by
        // direct-calling the prefix.
        Dictionary<string, object?> safetyBefore = SafetyGuardEvidence();
        payload["safetyGuardBefore"] = safetyBefore;
        bool safetyBeforeOk = SafetyGuardProof(safetyBefore)
            && SafetyGuardSameIdentity(safetyBound, safetyBefore);
        var terminalOwners = CountOwnerPatches();
        payload["ownerPatchCountAfterTerminalBeforeShutdown"] = OwnerPatchCounts(terminalOwners);
        bool terminalOwnersCleared = terminalOwners[BridgeOwner] == 0 && terminalOwners[FormsOwner] == 0;
        payload["terminalClearedOrdinaryOwners"] = terminalOwnersCleared;

        // Re-run the production initializer (idempotent) and prove the safety guard identity and
        // count do not change: all three guard prefixes must stay installed exactly once.
        await InvokeOnMainThreadAsync(() =>
        {
            Forms.FormsCode.MainFile.Initialize();
            return true;
        });
        Dictionary<string, object?> safetyAfterReinit = SafetyGuardEvidence();
        payload["safetyGuardAfterReinit"] = safetyAfterReinit;
        bool safetyStable = SafetyGuardProof(safetyAfterReinit)
            && SafetyGuardSameIdentity(safetyBefore, safetyAfterReinit);
        var terminalAfterReinit = CountOwnerPatches();
        payload["ownerPatchCountAfterTerminalReinitialize"] = OwnerPatchCounts(terminalAfterReinit);
        bool terminalStayedClosed = terminalAfterReinit[BridgeOwner] == 0 && terminalAfterReinit[FormsOwner] == 0;

        // 4. Shutdown twice; the two original owners must clear, but the safety guard is an
        // intentional process-lifetime resident and must survive with exactly three prefixes.
        await InvokeOnMainThreadAsync(() =>
        {
            // Production Forms teardown, twice, then the bridge owner directly, twice.
            Forms.FormsCode.MainFile.Shutdown();
            Forms.FormsCode.MainFile.Shutdown();
            FormStanceWatcherBridge.Shutdown();
            FormStanceWatcherBridge.Shutdown();
            return true;
        });
        var residual = CountOwnerPatches();
        payload["ownerPatchCountAfterShutdown"] = OwnerPatchCounts(residual);
        bool noResidual = residual[BridgeOwner] == 0 && residual[FormsOwner] == 0;
        payload["noResidualFormsOwnerPatches"] = noResidual;
        payload["shutdownIdempotent"] = true;

        Dictionary<string, object?> safetyAfterShutdown = SafetyGuardEvidence();
        payload["safetyGuardAfterShutdown"] = safetyAfterShutdown;
        bool safetyResidentAfterShutdown = SafetyGuardProof(safetyAfterShutdown)
            && SafetyGuardSameIdentity(safetyBefore, safetyAfterShutdown);
        payload["safetyGuardSurvivesShutdown"] = safetyResidentAfterShutdown;

        bool ok = noStacking && noResidual && terminalOwnersCleared && terminalStayedClosed
            && safetyBoundOk && safetyBeforeOk && safetyStable && safetyResidentAfterShutdown
            && payload.TryGetValue("bridgeFailedClosedAfterDuplicate", out object? closed) && closed is true;
        if (!ok)
        {
            payload["failure"] = "One or more lifecycle invariants did not hold; see the boolean fields above.";
        }
        return ok ? 0 : 1;
    }

    /// <summary>Same identity string the production bridge uses: FullName plus the module MVID.</summary>
    private static string AssemblyIdentity(Assembly assembly)
    {
        try
        {
            return assembly.FullName + "|MVID=" + assembly.ManifestModule.ModuleVersionId.ToString("N");
        }
        catch (Exception error)
        {
            return assembly.FullName + "|MVID=unavailable(" + error.GetType().Name + ")";
        }
    }
    private static async Task<Dictionary<string, object?>> LoadDuplicateWatcherAsync()
    {
        var result = new Dictionary<string, object?>();
        try
        {
            Assembly[] matches = AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => assembly.GetName().Name == "Watcher").ToArray();
            result["watcherAssembliesBefore"] = matches.Length;
            if (matches.Length != 1)
            {
                result["loaded"] = false;
                result["failure"] = "Expected exactly one loaded Watcher assembly before the duplicate; found "
                    + matches.Length;
                return result;
            }
            Assembly original = matches[0];
            string location = original.Location;
            result["originalLocation"] = location;
            if (string.IsNullOrWhiteSpace(location) || !File.Exists(location))
            {
                result["loaded"] = false;
                result["failure"] = "Watcher was not loaded from a file location; cannot build a same-name byte copy safely";
                return result;
            }
            byte[] bytes = await File.ReadAllBytesAsync(location);
            Assembly duplicate = Assembly.Load(bytes);
            result["loaded"] = true;
            result["duplicateFullName"] = duplicate.FullName;
            result["duplicateLocation"] = duplicate.Location;
            result["sameSimpleName"] = duplicate.GetName().Name == original.GetName().Name;
            // HONEST: a byte copy keeps the SAME FullName and the SAME MVID. What differs is the
            // assembly INSTANCE. The production bridge fails closed on a duplicate simple name
            // (it counts loaded "Watcher" assemblies), which is exactly what this reproduces.
            result["originalIdentity"] = AssemblyIdentity(original);
            result["duplicateIdentity"] = AssemblyIdentity(duplicate);
            result["distinctAssemblyInstance"] = !ReferenceEquals(duplicate, original);
            result["sameMvidByteCopy"] = string.Equals(
                AssemblyIdentity(duplicate), AssemblyIdentity(original), StringComparison.Ordinal);
        }
        catch (Exception exception)
        {
            result["loaded"] = false;
            result["failure"] = exception.ToString();
        }
        return result;
    }

    // ---------------------------------------------------------------- owner patch accounting

    /// <summary>
    /// Counts PATCH ENTRIES (not just patched methods) per Forms owner. Counting entries is what
    /// makes a stacked/re-installed patch visible: a second entry under the same owner on the same
    /// method changes the count even though the method set is unchanged.
    /// </summary>
    private static Dictionary<string, int> CountOwnerPatches()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [BridgeOwner] = 0,
            [FormsOwner] = 0,
            [SafetyOwner] = 0
        };
        try
        {
            foreach (MethodBase method in Harmony.GetAllPatchedMethods())
            {
                var info = Harmony.GetPatchInfo(method);
                if (info == null)
                    continue;
                foreach (HarmonyLib.Patch patch in info.Prefixes)
                    if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
                foreach (HarmonyLib.Patch patch in info.Postfixes)
                    if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
                foreach (HarmonyLib.Patch patch in info.Transpilers)
                    if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
                foreach (HarmonyLib.Patch patch in info.Finalizers)
                    if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
            }
        }
        catch (Exception exception)
        {
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] owner patch accounting failed: " + exception.Message);
            throw;
        }
        return counts;
    }

    private static Dictionary<string, object?> OwnerPatchCounts(Dictionary<string, int> counts)
        => counts.ToDictionary(pair => pair.Key, pair => (object?)pair.Value);

    private static bool SameCounts(Dictionary<string, int> a, Dictionary<string, int> b)
        => a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out int value) && value == pair.Value);

    // ---------------------------------------------------------------- safety guard owner proof

    /// <summary>
    /// Reads the real Harmony metadata for the process-lifetime safety guard: the patched target
    /// methods (PowerCmd.Remove, PlayCardAction.ExecuteAction and exact CardCmd.AutoPlay), the
    /// owner (Forms.FormStanceSafety), the number of prefixes, and paired target/prefix identities.
    /// Uses reflection over HarmonyLib.Patch so it does not depend on a specific Harmony
    /// field name layout.
    /// </summary>
    private static Dictionary<string, object?> SafetyGuardEvidence()
    {
        var evidence = new Dictionary<string, object?>
        {
            ["owner"] = SafetyOwner,
            ["prefixCount"] = 0,
            ["targets"] = Array.Empty<string>(),
            ["prefixPatchTypes"] = Array.Empty<string>(),
            ["prefixDeclaringMethods"] = Array.Empty<string>(),
            ["targetPrefixPairs"] = Array.Empty<string>(),
            ["autoPlayMethodFound"] = false,
            ["autoPlayMethodIdentity"] = null,
            ["autoPlayMethodCanonicalIdentity"] = null,
            ["autoPlayPatchedBySafetyOwner"] = false,
            ["removeMethodFound"] = false,
            ["removeMethodIdentity"] = null,
            ["removeMethodCanonicalIdentity"] = null,
            ["removePatchedBySafetyOwner"] = false
        };
        try
        {
            MethodBase? removeMethod = FindPowerCmdRemoveMethod();
            evidence["removeMethodFound"] = removeMethod != null;
            evidence["removeMethodIdentity"] = removeMethod?.ToString();
            evidence["removeMethodCanonicalIdentity"] = removeMethod == null ? null : MethodIdentity(removeMethod);
            MethodInfo? autoPlayMethod = typeof(CardCmd).GetMethod(
                nameof(CardCmd.AutoPlay), BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(PlayerChoiceContext), typeof(CardModel), typeof(Creature),
                    typeof(AutoPlayType), typeof(bool), typeof(bool) }, null);
            evidence["autoPlayMethodFound"] = autoPlayMethod != null && autoPlayMethod.ReturnType == typeof(Task);
            evidence["autoPlayMethodIdentity"] = autoPlayMethod?.ToString();
            evidence["autoPlayMethodCanonicalIdentity"] = autoPlayMethod == null ? null : MethodIdentity(autoPlayMethod);
            var targets = new List<string>();
            var patchTypes = new List<string>();
            var declaring = new List<string>();
            var pairs = new List<string>();
            int prefixCount = 0;
            foreach (MethodBase method in Harmony.GetAllPatchedMethods())
            {
                var info = Harmony.GetPatchInfo(method);
                if (info == null)
                    continue;
                foreach (object patch in info.Prefixes)
                {
                    string? owner = ReadPatchMember(patch, "owner") as string;
                    if (!string.Equals(owner, SafetyOwner, StringComparison.Ordinal))
                        continue;
                    prefixCount++;
                    targets.Add(MethodIdentity(method));
                    object? patchMethod = ReadPatchMember(patch, "PatchMethod");
                    if (patchMethod is MethodBase patchMethodBase)
                    {
                        patchTypes.Add(patchMethodBase.DeclaringType?.FullName ?? "unknown");
                        declaring.Add(patchMethodBase.Name);
                        pairs.Add(MethodIdentity(method) + " -> "
                            + patchMethodBase.DeclaringType?.FullName + "." + patchMethodBase.Name);
                    }
                    else
                    {
                        patchTypes.Add("unknown");
                        declaring.Add("unknown");
                        pairs.Add(MethodIdentity(method) + " -> unknown");
                    }
                    if (removeMethod != null && ReferenceEquals(method, removeMethod))
                        evidence["removePatchedBySafetyOwner"] = true;
                    if (autoPlayMethod != null && method.Equals(autoPlayMethod))
                        evidence["autoPlayPatchedBySafetyOwner"] = true;
                }
            }
            evidence["prefixCount"] = prefixCount;
            evidence["targets"] = targets.ToArray();
            evidence["prefixPatchTypes"] = patchTypes.ToArray();
            evidence["prefixDeclaringMethods"] = declaring.ToArray();
            evidence["targetPrefixPairs"] = pairs.ToArray();
        }
        catch (Exception exception)
        {
            evidence["failure"] = exception.ToString();
        }
        return evidence;
    }

    private static string MethodIdentity(MethodBase method)
    {
        string parameters = string.Join(",", method.GetParameters()
            .Select(p => (p.ParameterType.FullName ?? p.ParameterType.Name) + " " + p.Name));
        return (method.DeclaringType?.FullName ?? "unknown") + "." + method.Name + "(" + parameters + ")";
    }

    private static object? ReadPatchMember(object patch, string name)
    {
        Type type = patch.GetType();
        System.Reflection.PropertyInfo? property = type.GetProperty(name);
        if (property != null)
            return property.GetValue(patch);
        System.Reflection.FieldInfo? field = type.GetField(name);
        return field?.GetValue(patch);
    }

    private static MethodBase? FindPowerCmdRemoveMethod()
    {
        try
        {
            Type? powerCmd = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("MegaCrit.Sts2.Core.Commands.PowerCmd"))
                .FirstOrDefault(type => type != null);
            if (powerCmd == null)
                return null;
            return powerCmd.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method =>
                    string.Equals(method.Name, "Remove", StringComparison.Ordinal)
                    && method.GetParameters().Length == 1
                    && method.GetParameters()[0].ParameterType.Name == "PowerModel");
        }
        catch
        {
            return null;
        }
    }

    private static bool SafetyGuardProof(Dictionary<string, object?> evidence)
    {
        bool removeFound = evidence["removeMethodFound"] is true;
        bool removePatched = evidence["removePatchedBySafetyOwner"] is true;
        int prefixCount = evidence["prefixCount"] is int count ? count : -1;
        string removeCanonical = evidence["removeMethodCanonicalIdentity"]?.ToString() ?? "";
        bool autoPlayFound = evidence["autoPlayMethodFound"] is true;
        bool autoPlayPatched = evidence["autoPlayPatchedBySafetyOwner"] is true;
        string autoPlayCanonical = evidence["autoPlayMethodCanonicalIdentity"]?.ToString() ?? "";
        string[] targets = evidence["targets"] as string[] ?? Array.Empty<string>();
        string[] patchTypes = evidence["prefixPatchTypes"] as string[] ?? Array.Empty<string>();
        string[] declaring = evidence["prefixDeclaringMethods"] as string[] ?? Array.Empty<string>();
        string[] pairs = evidence["targetPrefixPairs"] as string[] ?? Array.Empty<string>();
        // Prove each real target maps to its own prefix, not merely two independent name sets.
        bool exactTargets = SameSet(targets, new[] { RemoveTargetIdentity, PlayTargetIdentity, AutoPlayTargetIdentity })
            && string.Equals(removeCanonical, RemoveTargetIdentity, StringComparison.Ordinal)
            && string.Equals(autoPlayCanonical, AutoPlayTargetIdentity, StringComparison.Ordinal);
        bool exactPatchTypes = patchTypes.Length == 3
            && patchTypes.All(type => string.Equals(type, SafetyPrefixType, StringComparison.Ordinal));
        bool exactDeclaring = SameSet(declaring, new[] { "RemovePrefix", "PlayPrefix", "AutoPlayPrefix" });
        bool exactPairs = SameSet(pairs, new[]
        {
            RemoveTargetIdentity + " -> " + SafetyPrefixType + ".RemovePrefix",
            PlayTargetIdentity + " -> " + SafetyPrefixType + ".PlayPrefix",
            AutoPlayTargetIdentity + " -> " + SafetyPrefixType + ".AutoPlayPrefix"
        });
        return removeFound && removePatched && autoPlayFound && autoPlayPatched && prefixCount == 3
            && exactTargets && exactPatchTypes && exactDeclaring && exactPairs && !evidence.ContainsKey("failure");
    }

    private static bool SafetyGuardSameIdentity(Dictionary<string, object?> before, Dictionary<string, object?> after)
    {
        int beforeCount = before["prefixCount"] is int a ? a : -1;
        int afterCount = after["prefixCount"] is int b ? b : -1;
        string[] beforeTargets = (before["targets"] as string[]) ?? Array.Empty<string>();
        string[] afterTargets = (after["targets"] as string[]) ?? Array.Empty<string>();
        string[] beforeDeclaring = (before["prefixDeclaringMethods"] as string[]) ?? Array.Empty<string>();
        string[] afterDeclaring = (after["prefixDeclaringMethods"] as string[]) ?? Array.Empty<string>();
        string[] beforePatchTypes = (before["prefixPatchTypes"] as string[]) ?? Array.Empty<string>();
        string[] afterPatchTypes = (after["prefixPatchTypes"] as string[]) ?? Array.Empty<string>();
        string beforeRemove = before["removeMethodIdentity"]?.ToString() ?? "";
        string afterRemove = after["removeMethodIdentity"]?.ToString() ?? "";
        string beforeCanonical = before["removeMethodCanonicalIdentity"]?.ToString() ?? "";
        string afterCanonical = after["removeMethodCanonicalIdentity"]?.ToString() ?? "";
        string[] beforePairs = before["targetPrefixPairs"] as string[] ?? Array.Empty<string>();
        string[] afterPairs = after["targetPrefixPairs"] as string[] ?? Array.Empty<string>();
        string beforeAutoPlay = before["autoPlayMethodIdentity"]?.ToString() ?? "";
        string afterAutoPlay = after["autoPlayMethodIdentity"]?.ToString() ?? "";
        string beforeAutoPlayCanonical = before["autoPlayMethodCanonicalIdentity"]?.ToString() ?? "";
        string afterAutoPlayCanonical = after["autoPlayMethodCanonicalIdentity"]?.ToString() ?? "";
        // Harmony ordering is unstable; paired identities for all three targets must be stable.
        return beforeCount == afterCount
            && beforeCount == 3
            && SameSet(beforeTargets, afterTargets)
            && SameSet(beforeDeclaring, afterDeclaring)
            && SameSet(beforePatchTypes, afterPatchTypes)
            && SameSet(beforePairs, afterPairs)
            && string.Equals(beforeAutoPlay, afterAutoPlay, StringComparison.Ordinal)
            && string.Equals(beforeAutoPlayCanonical, afterAutoPlayCanonical, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(beforeAutoPlay)
            && !string.IsNullOrWhiteSpace(beforeAutoPlayCanonical)
            && string.Equals(beforeRemove, afterRemove, StringComparison.Ordinal)
            && string.Equals(beforeCanonical, afterCanonical, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(beforeRemove)
            && !string.IsNullOrWhiteSpace(beforeCanonical);
    }

    private static bool SameSet(string[] left, string[] right)
        => left.OrderBy(item => item, StringComparer.Ordinal)
            .SequenceEqual(right.OrderBy(item => item, StringComparer.Ordinal));

    // ---------------------------------------------------------------- main-thread + timeout

    private static async Task<bool> WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            bool met;
            try
            {
                met = await InvokeOnMainThreadAsync(condition);
            }
            catch (Exception exception)
            {
                FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] lifecycle condition gate failed: " + exception.Message);
                met = false;
            }
            if (met)
                return true;
            await Task.Delay(50);
        }
        return false;
    }

    private static Task<T> InvokeOnMainThreadAsync<T>(Func<T> operation)
    {
        if (NGame.IsMainThread())
        {
            try
            {
                return Task.FromResult(operation());
            }
            catch (Exception exception)
            {
                return Task.FromException<T>(exception);
            }
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Callable.From(() =>
            {
                try
                {
                    completion.TrySetResult(operation());
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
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
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] lifecycle quit failed: " + exception.Message);
        }
    }

    // ---------------------------------------------------------------- evidence

    private static void WriteJson(Dictionary<string, object?> payload)
    {
        string? configured = System.Environment.GetEnvironmentVariable(ReportEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured))
        {
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] SPIRE1_FORM_SMOKE_REPORT is not configured; lifecycle evidence not written");
            return;
        }
        try
        {
            string directory = Path.GetFullPath(configured);
            if (!directory.StartsWith("G:\\", StringComparison.OrdinalIgnoreCase)
                && !directory.StartsWith("G:/", StringComparison.OrdinalIgnoreCase))
            {
                FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] refusing lifecycle JSON outside G: temporary storage: " + directory);
                return;
            }
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "forms-lifecycle-smoke.json");
            File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions));
        }
        catch (Exception exception)
        {
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] lifecycle JSON write failed: " + exception.Message);
        }
    }
}