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

        // 4. Shutdown twice; neither Forms owner may keep patches.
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

        bool ok = noStacking && noResidual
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
            [FormsOwner] = 0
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
            }
        }
        catch (Exception exception)
        {
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] owner patch accounting failed: " + exception.Message);
        }
        return counts;
    }

    private static Dictionary<string, object?> OwnerPatchCounts(Dictionary<string, int> counts)
        => counts.ToDictionary(pair => pair.Key, pair => (object?)pair.Value);

    private static bool SameCounts(Dictionary<string, int> a, Dictionary<string, int> b)
        => a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out int value) && value == pair.Value);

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