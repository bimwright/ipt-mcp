using System;
using System.Collections;
#if !NET
using System.Collections.Concurrent;
#endif
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
#if NET
using System.Runtime.Loader;
#endif
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Bimwright.Ipt.Scripting;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Handlers.Code;

/// <summary>
/// Immutable compiled output of a <c>send_code</c> Roslyn script submission ready for repeated execution
/// across distinct <c>Globals</c> instances without recompiling.
/// </summary>
public sealed class CompiledScriptArtifact
{
    public CompiledScriptArtifact(byte[] peBytes, byte[]? pdbBytes, string entryTypeName, string entryMethodName)
    {
        PeBytes = peBytes ?? throw new ArgumentNullException(nameof(peBytes));
        PdbBytes = pdbBytes;
        EntryTypeName = string.IsNullOrEmpty(entryTypeName)
            ? throw new ArgumentException("Entry type name is required.", nameof(entryTypeName))
            : entryTypeName;
        EntryMethodName = string.IsNullOrEmpty(entryMethodName)
            ? throw new ArgumentException("Entry method name is required.", nameof(entryMethodName))
            : entryMethodName;
    }

    public byte[] PeBytes { get; }
    public byte[]? PdbBytes { get; }
    public string EntryTypeName { get; }
    public string EntryMethodName { get; }
}

/// <summary>
/// Executes compiled <c>send_code</c> script submissions without leaking dynamic assemblies across calls:
/// <list type="bullet">
/// <item>On .NET 8/10 (Inventor 2025–2027), loads each run inside a collectible <c>AssemblyLoadContext</c>,
/// detaches the return value via reflection-only conversion into host <see cref="JToken"/> / <see cref="McpTaskResult"/>
/// (never calling <see cref="JToken.FromObject(object)"/>, whose static caches pin collectible types), and unloads
/// the context in <c>finally</c>.</item>
/// <item>On .NET Framework 4.8 (Inventor 2022–2024), reuses a bounded cache of loaded assemblies keyed by source +
/// imports + references hash with a scoped <c>AssemblyResolve</c> handler for LoadFrom host assemblies.</item>
/// <item>Maintains a bounded LRU cache of compiled PE/PDB artifacts so repeated calls with different <c>data</c>
/// payloads skip Roslyn compilation.</item>
/// </list>
/// </summary>
internal static class SendCodeAssemblyLoader
{
    private const int MaxCachedByteEntries = 64;
#if !NET
    private const int MaxCachedNet48Assemblies = 128;
#endif
    private const int MaxGraphDepth = 64;
    private const int MaxGraphNodes = 100_000;

    private sealed class ByteCacheEntry
    {
        public ByteCacheEntry(string key, CompiledScriptArtifact artifact)
        {
            Key = key;
            Artifact = artifact;
        }

        public string Key { get; }
        public CompiledScriptArtifact Artifact { get; set; }
    }

    private static readonly object ByteCacheGate = new object();
    private static readonly Dictionary<string, LinkedListNode<ByteCacheEntry>> CompiledBytesCache =
        new Dictionary<string, LinkedListNode<ByteCacheEntry>>(StringComparer.Ordinal);
    private static readonly LinkedList<ByteCacheEntry> ByteCacheOrder = new LinkedList<ByteCacheEntry>();

#if !NET
    private static readonly ConcurrentDictionary<string, System.Reflection.Assembly> Net48AssemblyCache =
        new ConcurrentDictionary<string, System.Reflection.Assembly>(StringComparer.Ordinal);
    [ThreadStatic] private static bool _inAssemblyResolve;
#endif

    internal static string ComputeCacheKey(
        string source,
        IEnumerable<string>? imports,
        IEnumerable<string>? referenceSignatures)
    {
        using var sha = SHA256.Create();
        var sb = new StringBuilder();
        sb.Append("v1\0");
        sb.Append(source ?? string.Empty).Append('\0');
        if (imports is not null)
        {
            foreach (var imp in imports)
                sb.Append(imp ?? string.Empty).Append('\n');
        }
        sb.Append('\0');
        if (referenceSignatures is not null)
        {
            foreach (var sig in referenceSignatures)
                sb.Append(sig ?? string.Empty).Append('\n');
        }

        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
        var hex = new StringBuilder(hash.Length * 2);
        foreach (var b in hash)
            hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return hex.ToString();
    }

    internal static bool TryGetCached(string cacheKey, out CompiledScriptArtifact? artifact)
    {
        artifact = null;
        if (string.IsNullOrEmpty(cacheKey)) return false;
        lock (ByteCacheGate)
        {
            if (!CompiledBytesCache.TryGetValue(cacheKey, out var node))
                return false;

            if (node != ByteCacheOrder.Last)
            {
                ByteCacheOrder.Remove(node);
                ByteCacheOrder.AddLast(node);
            }

            artifact = node.Value.Artifact;
            return true;
        }
    }

    internal static void Cache(string cacheKey, CompiledScriptArtifact artifact)
    {
        if (string.IsNullOrEmpty(cacheKey) || artifact is null || artifact.PeBytes.Length == 0)
            return;

        lock (ByteCacheGate)
        {
            if (CompiledBytesCache.TryGetValue(cacheKey, out var existing))
            {
                existing.Value.Artifact = artifact;
                if (existing != ByteCacheOrder.Last)
                {
                    ByteCacheOrder.Remove(existing);
                    ByteCacheOrder.AddLast(existing);
                }
                return;
            }

            while (CompiledBytesCache.Count >= MaxCachedByteEntries && ByteCacheOrder.First is { } oldest)
            {
                ByteCacheOrder.RemoveFirst();
                CompiledBytesCache.Remove(oldest.Value.Key);
            }

            var node = ByteCacheOrder.AddLast(new ByteCacheEntry(cacheKey, artifact));
            CompiledBytesCache[cacheKey] = node;
        }
    }

    internal static void ClearCachesForTests()
    {
        lock (ByteCacheGate)
        {
            CompiledBytesCache.Clear();
            ByteCacheOrder.Clear();
        }
#if !NET
        Net48AssemblyCache.Clear();
#endif
    }

    internal static object? Execute(
        CompiledScriptArtifact artifact,
        string cacheKey,
        object globals,
        out string? detachError)
    {
        if (artifact is null) throw new ArgumentNullException(nameof(artifact));
#if NET
        return ExecuteCollectible(artifact, globals, out _, out detachError);
#else
        return ExecuteNet48(artifact, cacheKey, globals, out detachError);
#endif
    }

#if NET
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static object? ExecuteCollectible(
        CompiledScriptArtifact artifact,
        object globals,
        out WeakReference contextRef,
        out string? detachError)
    {
        if (artifact is null) throw new ArgumentNullException(nameof(artifact));
        detachError = null;
        var hostContext = AssemblyLoadContext.GetLoadContext(typeof(SendCodeAssemblyLoader).Assembly)
            ?? AssemblyLoadContext.Default;
        var alc = new CollectibleScriptLoadContext(hostContext);
        contextRef = new WeakReference(alc, trackResurrection: true);
        try
        {
            System.Reflection.Assembly assembly;
            using (var peMs = new MemoryStream(artifact.PeBytes, writable: false))
            {
                if (artifact.PdbBytes is { Length: > 0 })
                {
                    using var pdbMs = new MemoryStream(artifact.PdbBytes, writable: false);
                    assembly = alc.LoadFromStream(peMs, pdbMs);
                }
                else
                {
                    assembly = alc.LoadFromStream(peMs);
                }
            }

            var raw = InvokeEntryPoint(assembly, artifact.EntryTypeName, artifact.EntryMethodName, globals);
            return DetachReturnValue(raw, assembly, out detachError);
        }
        finally
        {
            alc.Unload();
        }
    }

    private sealed class CollectibleScriptLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyLoadContext _hostContext;

        public CollectibleScriptLoadContext(AssemblyLoadContext hostContext)
            : base(name: "Bimwright.Ipt.SendCode", isCollectible: true)
        {
            _hostContext = hostContext;
        }

        protected override System.Reflection.Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is null) return null;
            try
            {
                return _hostContext.LoadFromAssemblyName(assemblyName);
            }
            catch
            {
                foreach (var asm in _hostContext.Assemblies)
                {
                    if (string.Equals(asm.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                        return asm;
                }
                foreach (var asm in AssemblyLoadContext.Default.Assemblies)
                {
                    if (string.Equals(asm.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                        return asm;
                }
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!asm.IsDynamic
                        && AssemblyLoadContext.GetLoadContext(asm)?.IsCollectible != true
                        && string.Equals(asm.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                        return asm;
                }
                return null;
            }
        }
    }
#else
    private static object? ExecuteNet48(
        CompiledScriptArtifact artifact,
        string cacheKey,
        object globals,
        out string? detachError)
    {
        detachError = null;
        ResolveEventHandler resolver = ResolveNet48Assembly;
        AppDomain.CurrentDomain.AssemblyResolve += resolver;
        try
        {
            System.Reflection.Assembly assembly;
            if (!string.IsNullOrEmpty(cacheKey) && Net48AssemblyCache.TryGetValue(cacheKey, out var cached))
            {
                assembly = cached;
            }
            else
            {
                assembly = artifact.PdbBytes is { Length: > 0 }
                    ? System.Reflection.Assembly.Load(artifact.PeBytes, artifact.PdbBytes)
                    : System.Reflection.Assembly.Load(artifact.PeBytes);
                if (!string.IsNullOrEmpty(cacheKey) && Net48AssemblyCache.Count < MaxCachedNet48Assemblies)
                    Net48AssemblyCache.TryAdd(cacheKey, assembly);
            }

            var raw = InvokeEntryPoint(assembly, artifact.EntryTypeName, artifact.EntryMethodName, globals);
            return DetachReturnValue(raw, assembly, out detachError);
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyResolve -= resolver;
        }
    }

    private static System.Reflection.Assembly? ResolveNet48Assembly(object? sender, ResolveEventArgs args)
    {
        if (_inAssemblyResolve || string.IsNullOrEmpty(args.Name))
            return null;

        _inAssemblyResolve = true;
        try
        {
            string? simpleName;
            try
            {
                simpleName = new AssemblyName(args.Name).Name;
            }
            catch
            {
                return null;
            }

            if (string.IsNullOrEmpty(simpleName))
                return null;

            var selfAsm = typeof(SendCodeAssemblyLoader).Assembly;
            if (string.Equals(selfAsm.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                return selfAsm;

            var jsonAsm = typeof(JObject).Assembly;
            if (string.Equals(jsonAsm.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                return jsonAsm;

            System.Reflection.Assembly? best = null;
            Version? bestVersion = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.IsDynamic) continue;
                var asmName = asm.GetName();
                if (!string.Equals(asmName.Name, simpleName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.Equals(asm.FullName, args.Name, StringComparison.OrdinalIgnoreCase))
                    return asm;

                var v = asmName.Version ?? new Version(0, 0);
                if (best is null || v > bestVersion)
                {
                    best = asm;
                    bestVersion = v;
                }
            }

            return best;
        }
        finally
        {
            _inAssemblyResolve = false;
        }
    }
#endif

    private static object? InvokeEntryPoint(
        System.Reflection.Assembly assembly,
        string entryTypeName,
        string entryMethodName,
        object? globals)
    {
        var entryType = assembly.GetType(entryTypeName)
            ?? throw new InvalidOperationException($"Compiled script entry type '{entryTypeName}' was not found.");
        var entryMethod = entryType.GetMethod(
                entryMethodName,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Compiled script entry method '{entryTypeName}.{entryMethodName}' was not found.");

        object? invokeResult;
        try
        {
            var parameters = entryMethod.GetParameters();
            var invokeArgs = parameters.Length == 0
                ? null
                : new object?[] { new object?[] { globals, null } };
            invokeResult = entryMethod.Invoke(null, invokeArgs);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            throw;
        }

        if (invokeResult is Task<object> objectTask)
            return objectTask.GetAwaiter().GetResult();

        if (invokeResult is Task task)
        {
            task.GetAwaiter().GetResult();
            var taskType = task.GetType();
            if (taskType.IsGenericType && taskType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var resultType = taskType.GetGenericArguments()[0];
                if (resultType.Name != "VoidTaskResult")
                    return taskType.GetProperty("Result")?.GetValue(task);
            }
            return null;
        }

        return invokeResult;
    }

    internal static object? DetachReturnValue(object? value, System.Reflection.Assembly? dynamicAssembly, out string? error)
    {
        _ = dynamicAssembly;
        error = null;
        if (value is null)
            return null;

        if (value is McpTaskResult taskResult)
        {
            if (taskResult.IsPassed)
            {
                JToken? detachedValue = null;
                if (taskResult.Value is not null
                    && !TryToDetachedJToken(taskResult.Value, out detachedValue, out error))
                {
                    return McpTaskResult.Pass(null);
                }
                return McpTaskResult.Pass(detachedValue);
            }

            JToken? detachedDetails = null;
            if (taskResult.Details is not null
                && !TryToDetachedJToken(taskResult.Details, out detachedDetails, out error))
            {
                return McpTaskResult.Fail(taskResult.ErrorCode ?? "TASK_FAILED", taskResult.ErrorMessage ?? "", null);
            }
            return McpTaskResult.Fail(taskResult.ErrorCode ?? "TASK_FAILED", taskResult.ErrorMessage ?? "", detachedDetails);
        }

        if (!TryToDetachedJToken(value, out var token, out error))
            return null;

        return token;
    }

    /// <summary>
    /// Converts an arbitrary object (including anonymous/record types created inside a collectible script ALC)
    /// into a host <see cref="JToken"/> using pure reflection without touching Newtonsoft's static caches.
    /// Throws <see cref="InvalidOperationException"/> on cycles, API objects, or graph-limit violations.
    /// </summary>
    internal static JToken? ToDetachedJToken(object? value)
    {
        if (!TryToDetachedJToken(value, out var token, out var error))
            throw new InvalidOperationException(error ?? "Value could not be converted to JSON.");
        return token;
    }

    /// <summary>
    /// Converts <paramref name="value"/> into a host <see cref="JToken"/> without invoking
    /// <see cref="JToken.FromObject(object)"/>, refusing live Inventor API objects and reference cycles cleanly.
    /// Returns <c>true</c> with <paramref name="token"/> = <c>null</c> when <paramref name="value"/> is <c>null</c>.
    /// </summary>
    internal static bool TryToDetachedJToken(object? value, out JToken? token, out string? error)
    {
        error = null;
        if (value is null)
        {
            token = null;
            return true;
        }

        var visiting = new HashSet<object>(ObjectReferenceEqualityComparer.Instance);
        int nodeCount = 0;
        return TryConvertNode(value, visiting, 0, ref nodeCount, out token, out error);
    }

    private static bool TryConvertNode(
        object? value,
        HashSet<object> visiting,
        int depth,
        ref int nodeCount,
        out JToken? token,
        out string? error)
    {
        error = null;
        if (value is null || value is DBNull)
        {
            token = JValue.CreateNull();
            return true;
        }

        if (depth > MaxGraphDepth)
        {
            token = null;
            error = $"return value is not JSON-serializable (maximum depth {MaxGraphDepth} exceeded); {ScriptResultToken.ApiObjectError}";
            return false;
        }

        if (++nodeCount > MaxGraphNodes)
        {
            token = null;
            error = $"return value is not JSON-serializable (maximum node count {MaxGraphNodes} exceeded); {ScriptResultToken.ApiObjectError}";
            return false;
        }

        switch (value)
        {
            case JToken jt:
                return TryConvertHostJToken(jt, visiting, depth, ref nodeCount, out token, out error);
            case string s:
                token = new JValue(s);
                return true;
            case bool b:
                token = new JValue(b);
                return true;
            case int i:
                token = new JValue(i);
                return true;
            case long l:
                token = new JValue(l);
                return true;
            case double d:
                token = new JValue(d);
                return true;
            case float f:
                token = new JValue(f);
                return true;
            case decimal m:
                token = new JValue(m);
                return true;
            case short sh:
                token = new JValue(sh);
                return true;
            case byte by:
                token = new JValue(by);
                return true;
            case sbyte sb:
                token = new JValue(sb);
                return true;
            case ushort us:
                token = new JValue(us);
                return true;
            case uint ui:
                token = new JValue(ui);
                return true;
            case ulong ul:
                token = new JValue(ul);
                return true;
            case char ch:
                token = new JValue(ch.ToString());
                return true;
            case DateTime dt:
                token = new JValue(dt);
                return true;
            case DateTimeOffset dto:
                token = new JValue(dto);
                return true;
            case Guid g:
                token = new JValue(g);
                return true;
            case TimeSpan ts:
                token = new JValue(ts);
                return true;
            case Uri uri:
                token = new JValue(uri);
                return true;
            case byte[] bytes:
                token = new JValue(bytes);
                return true;
            case IntPtr ip:
                token = new JValue(ip.ToInt64());
                return true;
            case UIntPtr up:
                token = new JValue(up.ToUInt64());
                return true;
#if NET
            case DateOnly dateOnly:
                token = new JValue(dateOnly.ToString("O", CultureInfo.InvariantCulture));
                return true;
            case TimeOnly timeOnly:
                token = new JValue(timeOnly.ToString("O", CultureInfo.InvariantCulture));
                return true;
#endif
            case Type typeValue:
                token = new JValue(typeValue.AssemblyQualifiedName ?? typeValue.FullName ?? typeValue.Name);
                return true;
        }

        var type = value.GetType();
        if (type.IsEnum)
        {
            // Match Newtonsoft.Json default numeric enum serialization across all Inventor years.
            var underlying = Enum.GetUnderlyingType(type);
            token = underlying == typeof(ulong)
                ? new JValue(Convert.ToUInt64(value, CultureInfo.InvariantCulture))
                : new JValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            return true;
        }

        // Cross-ALC Newtonsoft.Json.Linq.* token (e.g. when Inventor loads its own Newtonsoft.Json copy).
        if (type.FullName?.StartsWith("Newtonsoft.Json.Linq.", StringComparison.Ordinal) == true)
        {
            try
            {
                if (type.Name == "JValue")
                {
                    var inner = type.GetProperty("Value")?.GetValue(value);
                    return TryConvertNode(inner, visiting, depth + 1, ref nodeCount, out token, out error);
                }

                if (type.Name == "JProperty")
                {
                    var propName = type.GetProperty("Name")?.GetValue(value) as string ?? string.Empty;
                    var propVal = type.GetProperty("Value")?.GetValue(value);
                    if (!TryConvertNode(propVal, visiting, depth + 1, ref nodeCount, out var childToken, out error))
                    {
                        token = null;
                        return false;
                    }
                    token = new JObject { [propName] = childToken ?? JValue.CreateNull() };
                    return true;
                }

                using var reader = new JsonTextReader(new StringReader(value.ToString() ?? "null"))
                {
                    DateParseHandling = DateParseHandling.None,
                    FloatParseHandling = FloatParseHandling.Double
                };
                token = JToken.Load(reader);
                return true;
            }
            catch (Exception ex)
            {
                token = null;
                error = $"return value is not JSON-serializable ({ex.GetType().Name}); {ScriptResultToken.ApiObjectError}";
                return false;
            }
        }

        // Refuse live Inventor COM / API objects at every node before reflecting properties or enumerating.
        if (ScriptResultToken.IsApiObject(value))
        {
            token = null;
            error = FormatApiObjectError(type);
            return false;
        }

        if (value is Delegate)
        {
            token = null;
            error = $"return value is not JSON-serializable ({type.Name}); {ScriptResultToken.ApiObjectError}";
            return false;
        }

        var isRef = !type.IsValueType;
        if (isRef && !visiting.Add(value))
        {
            token = null;
            error = $"return value is not JSON-serializable (self-referencing loop on {type.Name}); {ScriptResultToken.ApiObjectError}";
            return false;
        }

        try
        {
            if (value is IDictionary dict)
            {
                var obj = new JObject();
                foreach (DictionaryEntry entry in dict)
                {
                    if (entry.Key is not null && ScriptResultToken.IsApiObject(entry.Key))
                    {
                        token = null;
                        error = FormatApiObjectError(entry.Key.GetType());
                        return false;
                    }

                    var key = entry.Key is IFormattable formattable
                        ? formattable.ToString(null, CultureInfo.InvariantCulture)
                        : entry.Key?.ToString() ?? string.Empty;
                    if (!TryConvertNode(entry.Value, visiting, depth + 1, ref nodeCount, out var valToken, out error))
                    {
                        token = null;
                        return false;
                    }
                    obj[key] = valToken ?? JValue.CreateNull();
                }
                token = obj;
                return true;
            }

            if (TryConvertGenericDictionary(value, type, visiting, depth, ref nodeCount, out var genericDictToken, out error))
            {
                token = genericDictToken;
                return true;
            }
            if (error is not null)
            {
                token = null;
                return false;
            }

            if (value is IEnumerable seq)
            {
                var arr = new JArray();
                foreach (var item in seq)
                {
                    if (!TryConvertNode(item, visiting, depth + 1, ref nodeCount, out var itemToken, out error))
                    {
                        token = null;
                        return false;
                    }
                    arr.Add(itemToken ?? JValue.CreateNull());
                }
                token = arr;
                return true;
            }

            var result = new JObject();
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length != 0) continue;
                if (HasJsonIgnore(prop)) continue;
                var jsonName = GetMemberJsonName(prop);
                if (result.ContainsKey(jsonName)) continue;

                object? propValue;
                try
                {
                    propValue = prop.GetValue(value, null);
                }
                catch (TargetInvocationException tie)
                {
                    var inner = tie.InnerException ?? tie;
                    token = null;
                    error = $"return value is not JSON-serializable ({inner.GetType().Name} reading {type.Name}.{prop.Name}); {ScriptResultToken.ApiObjectError}";
                    return false;
                }
                catch (Exception ex)
                {
                    token = null;
                    error = $"return value is not JSON-serializable ({ex.GetType().Name} reading {type.Name}.{prop.Name}); {ScriptResultToken.ApiObjectError}";
                    return false;
                }

                if (!TryConvertNode(propValue, visiting, depth + 1, ref nodeCount, out var propToken, out error))
                {
                    token = null;
                    return false;
                }
                result[jsonName] = propToken ?? JValue.CreateNull();
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (HasJsonIgnore(field)) continue;
                var jsonName = GetMemberJsonName(field);
                if (result.ContainsKey(jsonName)) continue;

                object? fieldValue;
                try
                {
                    fieldValue = field.GetValue(value);
                }
                catch (Exception ex)
                {
                    token = null;
                    error = $"return value is not JSON-serializable ({ex.GetType().Name} reading {type.Name}.{field.Name}); {ScriptResultToken.ApiObjectError}";
                    return false;
                }

                if (!TryConvertNode(fieldValue, visiting, depth + 1, ref nodeCount, out var fieldToken, out error))
                {
                    token = null;
                    return false;
                }
                result[jsonName] = fieldToken ?? JValue.CreateNull();
            }

            token = result;
            return true;
        }
        catch (Exception ex)
        {
            token = null;
            error = $"return value is not JSON-serializable ({ex.GetType().Name}); {ScriptResultToken.ApiObjectError}";
            return false;
        }
        finally
        {
            if (isRef) visiting.Remove(value);
        }
    }

    private static bool TryConvertHostJToken(
        JToken jt,
        HashSet<object> visiting,
        int depth,
        ref int nodeCount,
        out JToken? token,
        out string? error)
    {
        error = null;
        switch (jt)
        {
            case JObject jo:
            {
                var copy = new JObject();
                foreach (var prop in jo.Properties())
                {
                    if (!TryConvertNode(prop.Value, visiting, depth + 1, ref nodeCount, out var valToken, out error))
                    {
                        token = null;
                        return false;
                    }
                    copy[prop.Name] = valToken ?? JValue.CreateNull();
                }
                token = copy;
                return true;
            }
            case JArray ja:
            {
                var copy = new JArray();
                foreach (var item in ja)
                {
                    if (!TryConvertNode(item, visiting, depth + 1, ref nodeCount, out var itemToken, out error))
                    {
                        token = null;
                        return false;
                    }
                    copy.Add(itemToken ?? JValue.CreateNull());
                }
                token = copy;
                return true;
            }
            case JProperty jp:
                return TryConvertNode(jp.Value, visiting, depth + 1, ref nodeCount, out token, out error);
            case JValue jv:
            {
                if (jv.Value is null)
                {
                    token = JValue.CreateNull();
                    return true;
                }
                // JValue can wrap a script-ALC enum or any object assigned via JValue.Value;
                // always unwrap non-primitive payloads and route through TryConvertNode so IsApiObject and
                // non-pinning reflection detachment apply uniformly.
                if (jv.Type == JTokenType.Object
                    || jv.Value is not (string or bool or int or long or double or float or decimal
                        or short or byte or sbyte or ushort or uint or ulong
                        or DateTime or DateTimeOffset or Guid or TimeSpan or Uri or byte[]))
                    return TryConvertNode(jv.Value, visiting, depth + 1, ref nodeCount, out token, out error);
                token = jv.DeepClone();
                return true;
            }
            default:
                token = jt.DeepClone();
                return true;
        }
    }

    private static bool TryConvertGenericDictionary(
        object value,
        Type type,
        HashSet<object> visiting,
        int depth,
        ref int nodeCount,
        out JToken? token,
        out string? error)
    {
        token = null;
        error = null;
        if (value is not IEnumerable seq)
            return false;

        var isGenericDict = false;
        foreach (var iface in type.GetInterfaces())
        {
            if (!iface.IsGenericType) continue;
            var def = iface.GetGenericTypeDefinition();
            if (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
            {
                isGenericDict = true;
                break;
            }
        }
        if (!isGenericDict)
            return false;

        var obj = new JObject();
        foreach (var entry in seq)
        {
            if (entry is null) continue;
            var entryType = entry.GetType();
            var entryKey = entryType.GetProperty("Key")?.GetValue(entry, null);
            var entryVal = entryType.GetProperty("Value")?.GetValue(entry, null);
            if (entryKey is not null && ScriptResultToken.IsApiObject(entryKey))
            {
                error = FormatApiObjectError(entryKey.GetType());
                return false;
            }
            var key = entryKey is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : entryKey?.ToString() ?? string.Empty;
            if (!TryConvertNode(entryVal, visiting, depth + 1, ref nodeCount, out var valToken, out error))
                return false;
            obj[key] = valToken ?? JValue.CreateNull();
        }

        token = obj;
        return true;
    }

    private static string FormatApiObjectError(Type type)
        => $"script returned a live Inventor API object ({type.FullName ?? type.Name}). Return a plain DTO (anonymous object / primitives / arrays), not an Inventor API object.";

    private static bool HasJsonIgnore(MemberInfo member)
    {
        foreach (var attr in member.CustomAttributes)
        {
            var fullName = attr.AttributeType.FullName;
            if (fullName == "Newtonsoft.Json.JsonIgnoreAttribute"
                || fullName == "System.Text.Json.Serialization.JsonIgnoreAttribute")
                return true;
        }
        return false;
    }

    private static string GetMemberJsonName(MemberInfo member)
    {
        foreach (var attr in member.CustomAttributes)
        {
            var fullName = attr.AttributeType.FullName;
            if (fullName == "Newtonsoft.Json.JsonPropertyAttribute"
                || fullName == "System.Text.Json.Serialization.JsonPropertyNameAttribute")
            {
                if (attr.ConstructorArguments.Count > 0
                    && attr.ConstructorArguments[0].Value is string ctorName
                    && !string.IsNullOrEmpty(ctorName))
                    return ctorName;

                foreach (var named in attr.NamedArguments)
                {
                    if (named.MemberName == "PropertyName"
                        && named.TypedValue.Value is string propName
                        && !string.IsNullOrEmpty(propName))
                        return propName;
                }
            }
        }
        return member.Name;
    }

    private sealed class ObjectReferenceEqualityComparer : IEqualityComparer<object>
    {
        public static readonly ObjectReferenceEqualityComparer Instance = new ObjectReferenceEqualityComparer();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
