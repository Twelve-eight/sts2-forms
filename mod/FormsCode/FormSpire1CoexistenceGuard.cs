using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Threading;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Modding;

namespace Forms.FormsCode;

/// <summary>
/// Detects an enumerable Spire1 assembly that still compiles any of the same form models,
/// and fails closed before the engine's ModelDb registration sweep can hit
/// DuplicateModelException.
///
/// Detection is load-order independent and state-aware. It inspects only Spire1 mod entries that
/// the engine can actually enumerate: Loaded entries, or pending None entries in the Forms-first
/// order. Failed, Disabled, DisabledDuplicate and AddedAtRuntime entries never trigger
/// fail-closed, because ReflectionHelper only enumerates ModManager.GetLoadedMods().
///
/// The Spire1 DLL is opened with System.Reflection.Metadata only; it is never loaded into the
/// process by this guard. A loaded Spire1 assembly is inspected with reflection instead.
///
/// The engine unconditionally unions every AbstractModel subtype in every mod assembly
/// (ModelDb.AllAbstractModelSubtypes) and then instantiates them in ModelDb.Init. There is no
/// engine switch that makes Forms' own models opt out, so when coexistence is detected this guard
/// installs two process-lifetime Harmony faces that remove only the Forms model types whose
/// BaseLib-generated or CustomID identity collides with an enumerable Spire1 model:
///   - ModelDb.Init(Type[]) prefix: filters an explicit injection array.
///   - ModelDb.AllAbstractModelSubtypes getter postfix: filters the null-injection path and any
///     later AllPowers/Preload read that resolves types through Get(type).
///
/// The patch methods carry no HarmonyPatch attributes on purpose: MainFile's ordinary assembly
/// scan must never install this filter unless coexistence was detected. Installation is explicit
/// and only happens inside <see cref="EvaluateAndInstall"/>.
///
/// Exception policy (P3-4):
///   - Detection: if an eligible Spire1 carrier exists but cannot be inspected, fail closed and
///     filter all Forms form models. If the mod list itself cannot be read before an eligible
///     carrier is confirmed, fail open and keep ordinary Forms startup, because suppressing Forms
///     models without evidence of Spire1 would be a guaranteed regression.
///   - Filter: if the registration filter itself throws, log the error and return the input
///     unchanged. This is the only phase where a fail-closed guess could corrupt the engine's
///     model list; throwing out of ModelDb.Init would be worse.
/// </summary>
internal static class FormSpire1CoexistenceGuard
{
    public const string HarmonyId = "Forms.Spire1Coexistence";

    /// <summary>
    /// Forms model types whose BaseLib id may collide with a Spire1 model. This fixed list is used
    /// only as the conservative fallback when an eligible Spire1 carrier cannot be inspected;
    /// normal detection derives the exact collision set from the loaded Spire1 types/metadata.
    /// </summary>
    private static readonly Type[] FormsFormModelTypes =
    {
        typeof(CelestialFormPower),
        typeof(DemonFormPower),
        typeof(DemonReaperStancePower),
        typeof(EchoCelestialStancePower),
        typeof(EchoFormEffectPower),
        typeof(FormStanceModifier),
        typeof(ReaperFormEffectPower),
        typeof(SerpentFormPower),
        typeof(VoidFormEffectPower),
        typeof(VoidSerpentStancePower),
    };

    /// <summary>
    /// Forms model types keyed by their actual BaseLib id. The id is read from CustomIDAttribute
    /// when present and otherwise generated with the same root-namespace/slug rule as BaseLib.
    /// Built from the actual Forms [CustomID] values so a future Forms id change cannot silently
    /// drift.
    /// </summary>
    private static readonly Dictionary<string, Type> FormsTypeByCustomId = BuildFormsTypeByCustomId();

    // These mirror StringHelper.Slugify in the engine. They are used only on the metadata path;
    // the reflection path reads the actual CustomID attribute when present.
    private static readonly Regex CamelCaseRegex = new(
        @"([A-Za-z0-9]|\G(?!^))([A-Z])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex WhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SpecialCharRegex = new(
        @"[^A-Z0-9_]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly object Gate = new();
    private static bool _evaluated;
    private static bool _coexistenceDetected;
    private static bool _fuseProofHolds;
    private static Harmony? _harmony;
    private static MethodInfo? _initTarget;
    private static MethodInfo? _initPrefix;
    private static MethodInfo? _subtypesTarget;
    private static MethodInfo? _subtypesPostfix;
    private static string _detectionReason = "";
    private static Type[] _collidingFormsTypes = Array.Empty<Type>();
    private static int _removedWarningLogged;

    /// <summary>
    /// True once coexistence was detected, independent of whether the fuse proof holds. The bridge
    /// uses this only to publish a terminal state; it must not use it as a proof that the model
    /// registration filter itself installed successfully.
    /// </summary>
    public static bool CoexistenceDetected
    {
        get
        {
            lock (Gate)
            {
                return _evaluated && _coexistenceDetected;
            }
        }
    }

    public static string DetectionReason
    {
        get
        {
            lock (Gate)
            {
                return _detectionReason;
            }
        }
    }

    /// <summary>
    /// Runs once, early in MainFile.Initialize. Returns true when Forms must skip all ordinary
    /// work. Never throws into the ordinary mod-load path.
    ///
    /// Detection itself is fail-closed when an enumerable Spire1 carrier cannot be inspected, but
    /// the unconfirmed whole-subsystem failure is fail-open: no evidence of Spire1 means ordinary
    /// Forms must stay available. The caller in MainFile relies on this method never throwing.
    /// </summary>
    public static bool EvaluateAndInstall()
    {
        lock (Gate)
        {
            if (_evaluated)
                return _coexistenceDetected;

            _evaluated = true;
            try
            {
                _coexistenceDetected = Detect(out _detectionReason);
            }
            catch (Exception e)
            {
                // Detect itself decides fail-closed versus fail-open. This catch is a last-resort
                // guard for an unexpected failure before an eligible Spire1 carrier was confirmed.
                // Without that evidence, keep Forms usable rather than suppress its models.
                _coexistenceDetected = false;
                _detectionReason = "detection threw before an enumerable Spire1 carrier was confirmed ("
                    + e.GetType().Name + ": " + e.Message + "); treating as not coexistence";
                MainFile.Logger.Error("[Forms] Spire1 coexistence detection failed: " + _detectionReason);
                return false;
            }

            // Preserve the detailed negative reason when Detect supplied one.
            if (!_coexistenceDetected)
            {
                if (string.IsNullOrEmpty(_detectionReason))
                    _detectionReason = "no enumerable Spire1 model collides with a Forms CustomID";
                return false;
            }

            MainFile.Logger.Warn("[Forms] Spire1 model coexistence detected (" + _detectionReason
                + "); Forms will fail closed and leave the colliding SPIRE1-* model identities to Spire1.");

            try
            {
                InstallFilter();
            }
            catch (Exception e)
            {
                _fuseProofHolds = false;
                MainFile.Logger.Error("[Forms] Spire1 coexistence filter installation threw "
                    + e.GetType().Name + ": " + e.Message);
            }

            if (!_fuseProofHolds)
            {
                MainFile.Logger.Error("[Forms] Spire1 coexistence filter is NOT proven installed; "
                    + "Forms cannot suppress its duplicate models. DuplicateModelException remains possible.");
            }

            return true;
        }
    }

    /// <summary>
    /// Process-lifetime registration filter. Installed only in the coexistence branch and never
    /// removed by MainFile.Shutdown: if the filter disappeared, the engine's own model sweep could
    /// run later and duplicate again. The cost when coexistence is not detected is zero patches.
    /// Installation failure is logged and leaves ordinary Forms behavior unchanged; the filter is
    /// intentionally not allowed to throw into ModManager's initializer path (P3-4).
    /// </summary>
    private static void InstallFilter()
    {
        _initTarget = AccessTools.DeclaredMethod(typeof(ModelDb), nameof(ModelDb.Init), new[] { typeof(Type[]) });
        _initPrefix = typeof(FormSpire1CoexistenceGuard).GetMethod(
            nameof(FilterInitTypes), BindingFlags.Static | BindingFlags.NonPublic);
        _subtypesTarget = AccessTools.DeclaredPropertyGetter(typeof(ModelDb), nameof(ModelDb.AllAbstractModelSubtypes));
        _subtypesPostfix = typeof(FormSpire1CoexistenceGuard).GetMethod(
            nameof(FilterSubtypes), BindingFlags.Static | BindingFlags.NonPublic);

        if (_initTarget == null || _initPrefix == null || _subtypesTarget == null || _subtypesPostfix == null)
        {
            _fuseProofHolds = false;
            MainFile.Logger.Error("[Forms] Spire1 coexistence filter target/prefix reflection unresolved.");
            return;
        }

        Harmony harmony = _harmony ?? new Harmony(HarmonyId);
        if (!ProofHoldsLocked())
        {
            harmony.Patch(_initTarget, prefix: new HarmonyMethod(_initPrefix));
            harmony.Patch(_subtypesTarget, postfix: new HarmonyMethod(_subtypesPostfix));
        }

        _harmony = harmony;
        _fuseProofHolds = ProofHoldsLocked();
    }

    private static bool ProofHoldsLocked()
    {
        MethodInfo? initTarget = _initTarget;
        MethodInfo? initPrefix = _initPrefix;
        MethodInfo? subtypesTarget = _subtypesTarget;
        MethodInfo? subtypesPostfix = _subtypesPostfix;
        if (initTarget == null || initPrefix == null || subtypesTarget == null || subtypesPostfix == null)
            return false;

        try
        {
            HarmonyLib.Patches? initInfo = Harmony.GetPatchInfo(initTarget);
            HarmonyLib.Patches? subtypeInfo = Harmony.GetPatchInfo(subtypesTarget);
            return initInfo != null
                && initInfo.Prefixes.Any(patch => patch.owner == HarmonyId && patch.PatchMethod == initPrefix)
                && subtypeInfo != null
                && subtypeInfo.Postfixes.Any(patch => patch.owner == HarmonyId && patch.PatchMethod == subtypesPostfix);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error("[Forms] Spire1 coexistence filter proof threw "
                + e.GetType().Name + ": " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// Load-order independent detection. Loaded Spire1 entries are inspected through their actual
    /// assemblies; pending None entries are inspected through their DLL metadata without loading
    /// the assembly. Only entries the engine can enumerate are considered.
    /// </summary>
    private static bool Detect(out string reason)
    {
        var colliding = new HashSet<Type>();
        var inspectedAssemblies = new HashSet<Assembly>();
        bool eligibleSpire1Seen = false;

        try
        {
            // Assemblies the engine will enumerate through Loaded mods. This intentionally avoids
            // an AppDomain-wide scan: a Failed/Disabled Spire1 can be loaded but is not in
            // GetLoadedMods(), and must not trigger fail-closed (P2-1). The one exception is an
            // assembly instance also associated with a Loaded mod.
            var enumerableAssemblies = new HashSet<Assembly>();
            foreach (Mod loadedMod in ModManager.Mods)
            {
                if (loadedMod.state != ModLoadState.Loaded)
                    continue;
                foreach (Assembly assembly in loadedMod.assemblies)
                    enumerableAssemblies.Add(assembly);
            }

            foreach (Mod mod in ModManager.Mods)
            {
                if (mod.manifest?.id != "Spire1")
                    continue;

                if (!IsEnumerableSpire1State(mod.state))
                {
                    // P2-1: a Failed/Disabled/DisabledDuplicate Spire1 is not enumerated by the
                    // engine, so it must not trigger fail-closed. The only exception is the narrow
                    // case where another Loaded mod associated the exact same assembly instance;
                    // then the engine does enumerate its types.
                    foreach (Assembly assembly in mod.assemblies)
                    {
                        if (!enumerableAssemblies.Contains(assembly) || !inspectedAssemblies.Add(assembly))
                            continue;
                        eligibleSpire1Seen = true;
                        if (!TryCollectCollidingFormsTypes(assembly, colliding, out string? indirectError))
                        {
                            return FailClosedUncertain(colliding, out reason, "Spire1 assembly "
                                + AssemblyNameOf(assembly) + " is enumerated indirectly by a Loaded mod but "
                                + "could not be inspected (" + indirectError
                                + "); treating as coexistence (fail closed)");
                        }
                    }
                    continue;
                }

                // Loaded is definitely enumerable. None is enumerable only when the manifest
                // declares a DLL that TryLoadMod will load later; a manifest without a DLL cannot
                // become a carrier and must not be treated as one.
                if (mod.state == ModLoadState.None && mod.manifest?.hasDll != true)
                    continue;

                // From here on, any inspection failure is fail-closed for this carrier.
                eligibleSpire1Seen = true;

                if (mod.state == ModLoadState.Loaded)
                {
                    // The engine enumerates exactly mod.assemblies for a Loaded entry. Inspect
                    // those actual assemblies; a metadata probe is unnecessary and could produce
                    // a false positive for a DLL the engine did not load.
                    foreach (Assembly assembly in mod.assemblies)
                    {
                        if (!inspectedAssemblies.Add(assembly))
                            continue;
                        if (!TryCollectCollidingFormsTypes(assembly, colliding, out string? loadedAssemblyError))
                        {
                            return FailClosedUncertain(colliding, out reason, "enabled Spire1 assembly "
                                + AssemblyNameOf(assembly) + " could not be inspected ("
                                + loadedAssemblyError + "); treating as coexistence (fail closed)");
                        }
                    }

                    // A Loaded entry with hasDll but no associated assembly is anomalous; probe the
                    // exact DLL rather than silently assuming there are no models.
                    if (mod.assemblies.Count == 0 && mod.manifest?.hasDll == true)
                    {
                        string loadedDllPath = Path.Combine(mod.path, mod.manifest.id + ".dll");
                        if (File.Exists(loadedDllPath)
                            && !TryCollectCollidingFormsTypesFromMetadata(
                                loadedDllPath, colliding, out string? loadedMetadataError))
                        {
                            return FailClosedUncertain(colliding, out reason, "enabled Spire1 DLL "
                                + loadedDllPath + " could not be inspected (" + loadedMetadataError
                                + "); treating as coexistence (fail closed)");
                        }
                    }
                    continue;
                }

                // state == None: Forms is loading first. TryLoadMod will load
                // <mod.path>/<manifest id>.dll later; inspect that exact file without loading it.
                string dllPath = Path.Combine(mod.path, mod.manifest.id + ".dll");
                if (!File.Exists(dllPath))
                    continue;

                if (!TryCollectCollidingFormsTypesFromMetadata(dllPath, colliding, out string? metadataError))
                {
                    return FailClosedUncertain(colliding, out reason, "enabled Spire1 DLL " + dllPath
                        + " could not be inspected (" + metadataError
                        + "); treating as coexistence (fail closed)");
                }
            }

            // The engine enumerates assemblies through Loaded mods. Inspect every assembly in that
            // exact set that was not already inspected above, regardless of simple name, so a
            // renamed or indirectly associated Spire1 carrier cannot escape the state-aware scan.
            foreach (Assembly assembly in enumerableAssemblies)
            {
                if (!inspectedAssemblies.Add(assembly))
                    continue;

                eligibleSpire1Seen = true;
                if (!TryCollectCollidingFormsTypes(assembly, colliding, out string? enumerableError))
                {
                    return FailClosedUncertain(colliding, out reason, "assembly "
                        + AssemblyNameOf(assembly) + " is enumerable through a Loaded mod but could not "
                        + "be inspected (" + enumerableError
                        + "); treating as coexistence (fail closed)");
                }
            }
        }
        catch (Exception e)
        {
            if (eligibleSpire1Seen)
            {
                return FailClosedUncertain(colliding, out reason,
                    "an enumerable Spire1 entry was present but detection failed ("
                    + e.GetType().Name + ": " + e.Message + "); treating as coexistence (fail closed)");
            }

            reason = "detection failed before an enumerable Spire1 entry was confirmed ("
                + e.GetType().Name + ": " + e.Message + "); treating as not coexistence";
            return false;
        }

        if (colliding.Count == 0)
        {
            reason = "no enumerable Spire1 model id collides with a Forms CustomID";
            return false;
        }

        // Freeze the exact collision set before any patch can observe it.
        _collidingFormsTypes = colliding.ToArray();
        reason = "Spire1 exposes " + colliding.Count + " colliding model id(s): "
            + string.Join(", ", colliding.Select(FormsModelIdOf).OrderBy(id => id, StringComparer.Ordinal));
        return true;
    }

    private static bool FailClosedUncertain(HashSet<Type> colliding, out string reason, string detail)
    {
        // We know an eligible Spire1 carrier exists, but not which of its types collide.
        // Filtering all Forms form models is the only safe fallback.
        foreach (Type type in FormsFormModelTypes)
            colliding.Add(type);
        // Freeze the conservative all-forms fallback before any patch can observe it.
        _collidingFormsTypes = colliding.ToArray();
        reason = detail;
        return true;
    }

    /// <summary>
    /// The exact state set ReflectionHelper can enumerate at ModelDb.Init time. Loaded is
    /// definitive; None is the pending Forms-first entry. Other states are not enumerated here.
    /// </summary>
    private static bool IsEnumerableSpire1State(ModLoadState state)
    {
        // Loaded is returned by ModManager.GetLoadedMods(). None is a pending entry that
        // will be loaded later in the Forms-first order. Failed/Disabled/DisabledDuplicate/
        // AddedAtRuntime are never enumerated by ReflectionHelper at ModelDb.Init time.
        return state is ModLoadState.Loaded or ModLoadState.None;
    }

    /// <summary>
    /// Reflection collision scan for a Loaded Spire1 assembly. It derives each type's actual
    /// BaseLib id and compares it with the Forms ids, so renamed namespaces remain covered.
    /// The exact collision set is collected rather than a yes/no answer (P3-1).
    /// </summary>
    private static bool TryCollectCollidingFormsTypes(
        Assembly assembly,
        HashSet<Type> colliding,
        out string? error)
    {
        error = null;
        try
        {
            foreach (Type type in assembly.GetTypes())
            {
                if (!typeof(AbstractModel).IsAssignableFrom(type))
                    continue;

                // Match the engine's own registration predicate: ReflectionHelper excludes
                // abstract types and interfaces before instantiating AbstractModel subtypes.
                if (type.IsAbstract || type.IsInterface)
                    continue;

                string id = GetBaseLibModelId(type);
                if (FormsTypeByCustomId.TryGetValue(id, out Type? formsType))
                    colliding.Add(formsType);
            }
            return true;
        }
        catch (Exception e)
        {
            error = e.GetType().Name + ": " + e.Message;
            return false;
        }
    }

    /// <summary>
    /// Metadata-only collision scan. This intentionally scans all TypeDefs and matches the
    /// generated/overridden id instead of hard-coding Spire1 full names, so moving the type to a
    /// different namespace or assembly still produces the same collision set (P3-1).
    /// </summary>
    private static bool TryCollectCollidingFormsTypesFromMetadata(
        string dllPath,
        HashSet<Type> colliding,
        out string? error)
    {
        error = null;
        try
        {
            using var stream = new FileStream(
                dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                error = "PE image has no managed metadata";
                return false;
            }

            MetadataReader reader = peReader.GetMetadataReader();
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                TypeDefinition definition = reader.GetTypeDefinition(handle);
                string name = reader.GetString(definition.Name);
                string ns = reader.GetString(definition.Namespace);
                if ((definition.Attributes & TypeAttributes.Abstract) != 0
                    || (definition.Attributes & TypeAttributes.Interface) != 0)
                    continue;

                // P3-1: prefer the explicit CustomID so a moved/renamed Spire1 type is still caught.
                string? customId = TryReadCustomId(reader, definition);
                string id = customId ?? GetBaseLibModelId(ns, name);
                if (FormsTypeByCustomId.TryGetValue(id, out Type? formsType))
                    colliding.Add(formsType);
            }
            return true;
        }
        catch (Exception e)
        {
            error = e.GetType().Name + ": " + e.Message;
            return false;
        }
    }

    /// <summary>
    /// Best-effort metadata read of a [CustomID("...")] string. This lets the guard recognize a
    /// future Spire1 type that keeps a historical SPIRE1-* id after moving namespace or assembly.
    /// If the blob shape is not understood the caller falls back to BaseLib's generated id.
    /// </summary>
    private static string? TryReadCustomId(MetadataReader reader, TypeDefinition definition)
    {
        foreach (CustomAttributeHandle handle in definition.GetCustomAttributes())
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (!AttributeTypeNameMatches(reader, attribute, "BaseLib.Utils.Attributes.CustomIDAttribute"))
                continue;
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
                continue;

            // ECMA-335 custom attribute blob: prolog 0x0001, then a SerString argument.
            // A malformed blob or unknown argument shape falls back to the generated id.
            BlobReader blob = reader.GetBlobReader(attribute.Value);
            if (blob.RemainingBytes < 2 || blob.ReadUInt16() != 1)
                continue;
            return blob.ReadSerializedString();
        }
        return null;
    }

    /// <summary>
    /// Resolves a CustomAttribute constructor's parent type name without loading the referenced
    /// assembly, and compares it with the BaseLib CustomIDAttribute full name.
    /// </summary>
    private static bool AttributeTypeNameMatches(
        MetadataReader reader,
        CustomAttribute attribute,
        string expectedFullName)
    {
        try
        {
            if (attribute.Constructor.Kind == HandleKind.MemberReference)
            {
                MemberReference member = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                string name;
                if (member.Parent.Kind == HandleKind.TypeReference)
                {
                    TypeReference parent = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                    name = reader.GetString(parent.Namespace) + "." + reader.GetString(parent.Name);
                }
                else if (member.Parent.Kind == HandleKind.TypeDefinition)
                {
                    TypeDefinition parent = reader.GetTypeDefinition((TypeDefinitionHandle)member.Parent);
                    name = reader.GetString(parent.Namespace) + "." + reader.GetString(parent.Name);
                }
                else
                {
                    return false;
                }
                return string.Equals(name, expectedFullName, StringComparison.Ordinal);
            }
        }
        catch (Exception)
        {
            // A malformed custom attribute must not abort the whole metadata probe; the caller
            // falls back to the generated BaseLib id.
        }
        return false;
    }

    /// <summary>
    /// Builds the Forms id lookup from the actual CustomID attributes. If a future Forms type
    /// changes its id, this map follows it instead of drifting from a hard-coded copy.
    /// </summary>
    private static Dictionary<string, Type> BuildFormsTypeByCustomId()
    {
        var map = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (Type type in FormsFormModelTypes)
        {
            string id = GetBaseLibModelId(type);
            if (!map.ContainsKey(id))
                map.Add(id, type);
        }
        return map;
    }

    /// <summary>
    /// Reads a loaded type's actual BaseLib id. CustomIDAttribute wins; otherwise BaseLib prefixes
    /// the root namespace and slugifies the type name. This mirrors PrefixIdPatch.GetEntry.
    /// CustomAttributeData is used instead of instantiating the attribute, so a malformed or
    /// missing attribute assembly cannot throw during detection.
    /// </summary>
    private static string GetBaseLibModelId(Type type)
    {
        foreach (CustomAttributeData attribute in type.GetCustomAttributesData())
        {
            if (attribute.AttributeType.FullName != "BaseLib.Utils.Attributes.CustomIDAttribute")
                continue;
            if (attribute.ConstructorArguments.Count != 1)
                continue;

            string? customId = attribute.ConstructorArguments[0].Value as string;
            if (!string.IsNullOrEmpty(customId))
                return customId;
        }

        return GetRootNamespacePrefix(type.Namespace) + Slugify(type.Name);
    }

    /// <summary>
    /// Metadata-only id calculation. The caller first tries to decode [CustomID] from metadata;
    /// this generated form is the BaseLib fallback used by the current Spire1 1.2.3 types.
    /// The generated form mirrors BaseLib's root-namespace prefix plus StringHelper.Slugify.
    /// </summary>
    private static string GetBaseLibModelId(string ns, string name)
        => GetRootNamespacePrefix(ns) + Slugify(name);

    private static string GetRootNamespacePrefix(string? ns)
    {
        if (string.IsNullOrEmpty(ns))
            return "";

        int dot = ns.IndexOf('.');
        string root = dot < 0 ? ns : ns.Substring(0, dot);
        return root.ToUpperInvariant() + "-";
    }

    private static string Slugify(string text)
    {
        string camel = CamelCaseRegex.Replace(text.Trim(), "$1_$2");
        string upper = WhitespaceRegex.Replace(camel.ToUpperInvariant(), "_");
        return SpecialCharRegex.Replace(upper, "");
    }

    /// <summary>Diagnostic helper: returns the Forms CustomID for a collision-set member.</summary>
    private static string FormsModelIdOf(Type type)
    {
        foreach (KeyValuePair<string, Type> entry in FormsTypeByCustomId)
        {
            if (entry.Value == type)
                return entry.Key;
        }
        return type.Name;
    }

    /// <summary>Best-effort diagnostic name; never allowed to throw during detection.</summary>
    private static string AssemblyNameOf(Assembly assembly)
    {
        try
        {
            return assembly.GetName().Name ?? "<unknown>";
        }
        catch (Exception)
        {
            // Diagnostics only: an assembly name failure must not change the fail direction.
            return "<unknown>";
        }
    }

    /// <summary>
    /// Harmony prefix on ModelDb.Init(Type[]). Installed explicitly, never attribute-scanned, so a
    /// non-coexistence process never filters an explicit model injection array.
    /// </summary>
    private static void FilterInitTypes(ref Type[]? injectedModelTypes)
    {
        if (injectedModelTypes == null)
            return;
        injectedModelTypes = FilterFormsTypes(injectedModelTypes);
    }

    /// <summary>
    /// Harmony postfix on ModelDb.AllAbstractModelSubtypes getter. It filters every read, including
    /// later reads of the engine's cached array, but logs only the first non-empty removal (P3-3).
    /// </summary>
    private static void FilterSubtypes(ref Type[] __result)
    {
        if (__result == null)
            return;
        __result = FilterFormsTypes(__result);
    }

    /// <summary>
    /// Removes only this assembly's Forms model types whose ids were proven to collide with an
    /// enumerable Spire1 model. The collision set is frozen during Detect before the patches are
    /// installed; every other Forms type, every other assembly and the original order are kept.
    /// The warning is emitted once for the first non-empty filter result; later getter reads are
    /// expected and remain silent (P3-3). A filter failure returns the input unchanged.
    /// </summary>
    private static Type[] FilterFormsTypes(Type[] types)
    {
        try
        {
            Type[] colliding = _collidingFormsTypes;
            if (colliding.Length == 0)
                return types;

            Assembly formsAssembly = typeof(MainFile).Assembly;
            int removed = 0;
            for (int i = 0; i < types.Length; i++)
            {
                Type? type = types[i];
                if (type != null && type.Assembly == formsAssembly && IsCollidingFormType(type, colliding))
                    removed++;
            }

            if (removed == 0)
                return types;

            Type[] filtered = new Type[types.Length - removed];
            int j = 0;
            for (int i = 0; i < types.Length; i++)
            {
                Type? type = types[i];
                if (type == null || type.Assembly != formsAssembly || !IsCollidingFormType(type, colliding))
                    filtered[j++] = type!;
            }

            if (Interlocked.Exchange(ref _removedWarningLogged, 1) == 0)
            {
                MainFile.Logger.Warn("[Forms] Spire1 coexistence: filtered " + removed
                    + " colliding Forms model type(s) from the ModelDb registration input; "
                    + "Spire1 keeps the corresponding SPIRE1-* identities. This warning covers "
                    + "all identical later reads and is logged only once.");
            }
            return filtered;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error("[Forms] Spire1 coexistence filter threw " + e.GetType().Name + ": "
                + e.Message + " - returning the unfiltered input.");
            return types;
        }
    }

    /// <summary>Identity check against the frozen collision set; order-preserving by design.</summary>
    private static bool IsCollidingFormType(Type type, Type[] colliding)
    {
        for (int i = 0; i < colliding.Length; i++)
        {
            if (colliding[i] == type)
                return true;
        }
        return false;
    }
}
