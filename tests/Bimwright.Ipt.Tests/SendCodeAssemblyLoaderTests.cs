using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using Bimwright.Ipt.Scripting;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers.Code;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

[CollectionDefinition("CollectibleAssemblyUnload", DisableParallelization = true)]
public sealed class CollectibleAssemblyUnloadCollection
{
}

public sealed class SendCodeTestGlobals
{
    public int Factor { get; set; } = 1;
    public string Label { get; set; } = "";
}

[Collection("CollectibleAssemblyUnload")]
public sealed class SendCodeAssemblyLoaderTests : IDisposable
{
    private static readonly string[] DefaultImports =
    {
        "System",
        "System.Collections.Generic",
        "System.Linq",
        "System.Threading.Tasks",
        "Newtonsoft.Json.Linq",
        "Bimwright.Ipt.Scripting",
    };

    private static readonly Lazy<MetadataReference[]> TestReferences = new(() =>
    {
        var paths = new List<string>();
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            paths.AddRange(tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        paths.Add(typeof(SendCodeAssemblyLoaderTests).Assembly.Location);
        paths.Add(typeof(McpTaskResult).Assembly.Location);
        paths.Add(typeof(JObject).Assembly.Location);
        paths.Add(typeof(ScriptResultToken).Assembly.Location);

        return paths
            .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    });

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "iptmcp-alc-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        ScriptReferences.ClearCacheForTests();
        SendCodeAssemblyLoader.ClearCachesForTests();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // 1. Anonymous DTO detaches to JObject and unloads cleanly with 0 AppDomain assembly delta over 10 runs.
    [Fact]
    public void AnonymousDto_DetachesToJObject_AndUnloadsWithZeroAppDomainDeltaOverTenRuns()
    {
        const string source = "return new { answer = 42, label = Label, day = DayOfWeek.Monday };";

        // Warm-up run so any lazily loaded runtime assemblies settle before taking the AppDomain baseline.
        var warmupArtifact = CompileScript(source, "ScriptUnloadWarmup_");
        var warmupResult = RunCollectible(warmupArtifact, new SendCodeTestGlobals { Label = "warmup" }, out var warmupAlc, out var warmupErr);
        Assert.Null(warmupErr);
        Assert.IsType<JObject>(warmupResult);
        WaitForUnload(warmupAlc);
        Assert.False(warmupAlc.IsAlive);

        var baselineAssemblies = AppDomain.CurrentDomain.GetAssemblies().Length;

        for (int i = 0; i < 10; i++)
        {
            var artifact = CompileScript(source, "ScriptUnloadLoop_");
            var result = RunCollectible(artifact, new SendCodeTestGlobals { Label = "run-" + i }, out var alcRef, out var detachError);
            Assert.Null(detachError);
            var obj = Assert.IsType<JObject>(result);
            Assert.Equal(42, obj.Value<int>("answer"));
            Assert.Equal("run-" + i, obj.Value<string>("label"));
            Assert.Equal(JTokenType.Integer, obj["day"]!.Type);
            Assert.Equal(1, obj.Value<int>("day"));

            WaitForUnload(alcRef);
            Assert.False(alcRef.IsAlive);
            GC.KeepAlive(obj);
        }

        var loadedAfter = AppDomain.CurrentDomain.GetAssemblies();
        Assert.DoesNotContain(loadedAfter, a => a.GetName().Name?.StartsWith("ScriptUnloadLoop_", StringComparison.Ordinal) == true);
        Assert.Equal(0, loadedAfter.Length - baselineAssemblies);
    }

    // 2. McpTaskResult.Pass and McpTaskResult.Fail preserve the wrapper with detached JToken payloads and unload cleanly.
    [Fact]
    public void McpTaskResult_PassAndFail_PreserveWrapperWithDetachedPayload_AndUnload()
    {
        var passArtifact = CompileScript("return McpTaskResult.Pass(new { count = 7 });");
        var passRaw = RunCollectible(passArtifact, new SendCodeTestGlobals(), out var passAlc, out var passError);
        Assert.Null(passError);
        var passTask = Assert.IsType<McpTaskResult>(passRaw);
        Assert.True(passTask.IsPassed);
        var passValue = Assert.IsType<JObject>(passTask.Value);
        Assert.Equal(7, passValue.Value<int>("count"));

        WaitForUnload(passAlc);
        Assert.False(passAlc.IsAlive);
        GC.KeepAlive(passTask);

        var failArtifact = CompileScript("return McpTaskResult.Fail(\"E\", \"msg\", new { id = 1 });");
        var failRaw = RunCollectible(failArtifact, new SendCodeTestGlobals(), out var failAlc, out var failError);
        Assert.Null(failError);
        var failTask = Assert.IsType<McpTaskResult>(failRaw);
        Assert.False(failTask.IsPassed);
        Assert.Equal("E", failTask.ErrorCode);
        Assert.Equal("msg", failTask.ErrorMessage);
        var failDetails = Assert.IsType<JObject>(failTask.Details);
        Assert.Equal(1, failDetails.Value<int>("id"));

        WaitForUnload(failAlc);
        Assert.False(failAlc.IsAlive);
        GC.KeepAlive(failTask);
    }

    // 3. Top-level async/await + local record type executes and unloads cleanly.
    [Fact]
    public void TopLevelAsyncAwait_WithLocalRecord_ExecutesAndUnloads()
    {
        const string source = @"
record LocalPart(string Name, int Quantity);
await Task.Delay(5);
return new LocalPart(Label, Factor * 3);
";
        var artifact = CompileScript(source);
        var result = RunCollectible(artifact, new SendCodeTestGlobals { Label = "flange", Factor = 4 }, out var alcRef, out var detachError);
        Assert.Null(detachError);
        var obj = Assert.IsType<JObject>(result);
        Assert.Equal("flange", obj.Value<string>("Name"));
        Assert.Equal(12, obj.Value<int>("Quantity"));

        WaitForUnload(alcRef);
        Assert.False(alcRef.IsAlive);
        GC.KeepAlive(obj);
    }

    // 4. Runtime exception in a #line 1 "script" submission preserves "script" + line number and unloads cleanly.
    [Fact]
    public void RuntimeException_PreservesScriptSourceAndLine_AndUnloads()
    {
        const string source =
            "#line 1 \"script\"\n" +
            "var a = 10;\n" +
            "var b = 20;\n" +
            "throw new InvalidOperationException(\"boom_\" + (a + b));\n";

        var artifact = CompileScript(source);
        var (message, stackTrace) = RunCollectibleExpectingInvalidOperation(artifact, new SendCodeTestGlobals(), out var alcRef);

        Assert.Equal("boom_30", message);
        Assert.NotNull(stackTrace);
        Assert.Contains("script", stackTrace);
        Assert.True(SendCodeSource.TryGetFailingLocation(stackTrace, out var failingSource, out var failingLine),
            "Expected #line-mapped script frame in stack trace:\n" + stackTrace);
        Assert.Equal("script", failingSource);
        Assert.Equal(3, failingLine);

        WaitForUnload(alcRef);
        Assert.False(alcRef.IsAlive);
    }

    // 5. Compiled-bytes cache hit: same compiled artifact executes against two distinct Globals and unloads cleanly.
    [Fact]
    public void CompiledBytesCache_ReusesArtifactAcrossDistinctGlobals_AndUnloads()
    {
        SendCodeAssemblyLoader.ClearCachesForTests();

        const string source = "return new { label = Label, total = Factor * 10 };";
        var sigs = new[] { "refA.dll|0001" };
        var key = SendCodeAssemblyLoader.ComputeCacheKey(source, DefaultImports, sigs);

        Assert.NotEqual(key, SendCodeAssemblyLoader.ComputeCacheKey(source + " ", DefaultImports, sigs));
        Assert.NotEqual(key, SendCodeAssemblyLoader.ComputeCacheKey(source, new[] { "System" }, sigs));
        Assert.NotEqual(key, SendCodeAssemblyLoader.ComputeCacheKey(source, DefaultImports, new[] { "refA.dll|0002" }));

        Assert.False(SendCodeAssemblyLoader.TryGetCached(key, out _));
        var artifact = CompileScript(source);
        SendCodeAssemblyLoader.Cache(key, artifact);
        Assert.True(SendCodeAssemblyLoader.TryGetCached(key, out var cached));
        Assert.Same(artifact, cached);

        var r1 = Assert.IsType<JObject>(RunCollectible(cached!, new SendCodeTestGlobals { Label = "first", Factor = 2 }, out var alc1, out var err1));
        var r2 = Assert.IsType<JObject>(RunCollectible(cached!, new SendCodeTestGlobals { Label = "second", Factor = 9 }, out var alc2, out var err2));

        Assert.Null(err1);
        Assert.Null(err2);
        Assert.Equal("first", r1.Value<string>("label"));
        Assert.Equal(20, r1.Value<int>("total"));
        Assert.Equal("second", r2.Value<string>("label"));
        Assert.Equal(90, r2.Value<int>("total"));

        WaitForUnload(alc1);
        WaitForUnload(alc2);
        Assert.False(alc1.IsAlive);
        Assert.False(alc2.IsAlive);
        GC.KeepAlive(r1);
        GC.KeepAlive(r2);
    }

    // 6. Non-pinning detacher proof: passing a collectible-ALC anonymous type through TryToDetachedJToken / ToDetachedJToken does not pin the ALC.
    [Fact]
    public void TryToDetachedJToken_DoesNotPinCollectibleAlc_ForAnonymousObject()
    {
        const string source = @"
public static class SelectorFactory
{
    public static object Create() => new { regex = ""^VENT_"", limit = 5, nested = new { axis = ""+Z"" } };
}";
        var dllBytes = CompileLibraryBytes("CollectibleSelector_" + Guid.NewGuid().ToString("N"), source);
        var (token, helperToken, error) = DetachFromCollectibleLibrary(dllBytes, out var alcRef);

        Assert.Null(error);
        var obj = Assert.IsType<JObject>(token);
        Assert.Equal("^VENT_", obj.Value<string>("regex"));
        Assert.Equal(5, obj.Value<int>("limit"));
        Assert.Equal("+Z", obj["nested"]!.Value<string>("axis"));
        Assert.True(JToken.DeepEquals(obj, helperToken));

        WaitForUnload(alcRef);
        Assert.False(alcRef.IsAlive);
        GC.KeepAlive(obj);
        GC.KeepAlive(helperToken);
    }

    private sealed class SelfLoopNode
    {
        public SelfLoopNode? Self;
    }

    private sealed class ViewLineLikeDto
    {
        [JsonIgnore] public object? Curve { get; set; }
        public double LengthMm { get; set; }
    }

    // 7. Cycles return "not JSON-serializable" + "return a DTO", API objects are refused, and [JsonIgnore] skips live COM properties.
    [Fact]
    public void TryToDetachedJToken_RejectsCyclesAndApiObjects_AndRespectsJsonIgnore()
    {
        var loop = new SelfLoopNode();
        loop.Self = loop;
        Assert.False(SendCodeAssemblyLoader.TryToDetachedJToken(loop, out var loopToken, out var loopError));
        Assert.Null(loopToken);
        Assert.NotNull(loopError);
        Assert.Contains("not JSON-serializable", loopError);
        Assert.Contains("return a DTO", loopError);

        // Same cycle created inside a collectible script must fail cleanly AND still unload the ALC.
        const string cycleScript = @"
class LocalLoop { public LocalLoop Next; }
var n = new LocalLoop();
n.Next = n;
return n;
";
        var cycleArtifact = CompileScript(cycleScript);
        var cycleResult = RunCollectible(cycleArtifact, new SendCodeTestGlobals(), out var cycleAlc, out var cycleDetachError);
        Assert.Null(cycleResult);
        Assert.NotNull(cycleDetachError);
        Assert.Contains("not JSON-serializable", cycleDetachError);
        Assert.Contains("return a DTO", cycleDetachError);
        WaitForUnload(cycleAlc);
        Assert.False(cycleAlc.IsAlive);

        // Direct and nested Inventor API objects are refused without reflecting COM properties.
        var nestedApi = new { label = "ok", live = new Inventor.F2Harness.FakeApiObject() };
        Assert.False(SendCodeAssemblyLoader.TryToDetachedJToken(nestedApi, out var apiToken, out var apiError));
        Assert.Null(apiToken);
        Assert.NotNull(apiError);
        Assert.Contains("live Inventor API object", apiError);
        Assert.Contains("Return a plain DTO", apiError);

        // [JsonIgnore] properties (such as Ipt.ViewLine.Curve / Ipt.SheetText.Item) are skipped safely.
        var dto = new ViewLineLikeDto { Curve = new Inventor.F2Harness.FakeApiObject(), LengthMm = 12.5 };
        Assert.True(SendCodeAssemblyLoader.TryToDetachedJToken(dto, out var dtoToken, out var dtoError));
        Assert.Null(dtoError);
        var dtoObj = Assert.IsType<JObject>(dtoToken);
        Assert.Null(dtoObj["Curve"]);
        Assert.Equal(12.5, dtoObj.Value<double>("LengthMm"));
    }

    // 8. ScriptReferences.FromPaths caches hits (Assert.Same) and invalidates when timestamp or length changes.
    [Fact]
    public void ScriptReferences_FromPaths_CachesHitsAndInvalidatesOnTimestampAndLengthChange()
    {
        Directory.CreateDirectory(_tempDir);
        ScriptReferences.ClearCacheForTests();

        var validBytes = CompileLibraryBytes("CachedRefSample", "namespace CachedRefSample { public class Marker { } }");
        var goodPath = Path.Combine(_tempDir, "CachedRefSample.dll");
        File.WriteAllBytes(goodPath, validBytes);

        var refs1 = ScriptReferences.FromPaths(new[] { goodPath }, out var skip1);
        var refs2 = ScriptReferences.FromPaths(new[] { goodPath }, out var skip2);
        Assert.Empty(skip1);
        Assert.Empty(skip2);
        var r1 = Assert.Single(refs1);
        var r2 = Assert.Single(refs2);
        Assert.Same(r1, r2);

        // Timestamp change invalidates cache entry.
        var bumpedUtc = File.GetLastWriteTimeUtc(goodPath).AddSeconds(10);
        File.SetLastWriteTimeUtc(goodPath, bumpedUtc);
        var refs3 = ScriptReferences.FromPaths(new[] { goodPath }, out var skip3);
        Assert.Empty(skip3);
        var r3 = Assert.Single(refs3);
        Assert.NotSame(r1, r3);

        // Skipped entry is cached too, and a length-only change (keeping timestamp identical) invalidates it cleanly.
        var changingPath = Path.Combine(_tempDir, "ChangingRefSample.dll");
        File.WriteAllBytes(changingPath, new byte[] { 0x4D, 0x5A, 0x00, 0x00 });
        var originalUtc = File.GetLastWriteTimeUtc(changingPath);

        var badRefs1 = ScriptReferences.FromPaths(new[] { changingPath }, out var badSkip1);
        var badRefs2 = ScriptReferences.FromPaths(new[] { changingPath }, out var badSkip2);
        Assert.Empty(badRefs1);
        Assert.Empty(badRefs2);
        Assert.Same(Assert.Single(badSkip1), Assert.Single(badSkip2));

        File.WriteAllBytes(changingPath, validBytes);
        File.SetLastWriteTimeUtc(changingPath, originalUtc);

        var recoveredRefs = ScriptReferences.FromPaths(new[] { changingPath }, out var recoveredSkip);
        Assert.Empty(recoveredSkip);
        Assert.Single(recoveredRefs);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private static CompiledScriptArtifact CompileScript(string source, string? assemblyPrefix = null)
    {
        var parseOptions = new CSharpParseOptions(languageVersion: LanguageVersion.Latest, kind: SourceCodeKind.Script);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "", encoding: Encoding.UTF8);
        var options = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Debug,
            usings: DefaultImports);
        var compilation = CSharpCompilation.CreateScriptCompilation(
            (assemblyPrefix ?? "ScriptTest_") + Guid.NewGuid().ToString("N"),
            tree,
            TestReferences.Value,
            options,
            previousScriptCompilation: null,
            returnType: typeof(object),
            globalsType: typeof(SendCodeTestGlobals));

        using var peStream = new MemoryStream();
        var emit = compilation.Emit(
            peStream,
            options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded));
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));

        var ep = compilation.GetEntryPoint(default);
        Assert.NotNull(ep);
        var ns = ep!.ContainingType.ContainingNamespace;
        var entryType = ns is null || ns.IsGlobalNamespace
            ? ep.ContainingType.MetadataName
            : ns.ToDisplayString() + "." + ep.ContainingType.MetadataName;
        return new CompiledScriptArtifact(peStream.ToArray(), null, entryType, ep.MetadataName);
    }

    private static byte[] CompileLibraryBytes(string assemblyName, string source)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { CSharpSyntaxTree.ParseText(source, encoding: Encoding.UTF8) },
            TestReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return ms.ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? RunCollectible(
        CompiledScriptArtifact artifact,
        SendCodeTestGlobals globals,
        out WeakReference alcRef,
        out string? detachError)
    {
        return SendCodeAssemblyLoader.ExecuteCollectible(artifact, globals, out alcRef, out detachError);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string Message, string? StackTrace) RunCollectibleExpectingInvalidOperation(
        CompiledScriptArtifact artifact,
        SendCodeTestGlobals globals,
        out WeakReference alcRef)
    {
        WeakReference? capturedAlc = null;
        try
        {
            SendCodeAssemblyLoader.ExecuteCollectible(artifact, globals, out capturedAlc, out _);
            throw new Xunit.Sdk.XunitException("Expected script to throw InvalidOperationException.");
        }
        catch (InvalidOperationException ex)
        {
            alcRef = capturedAlc!;
            return (ex.Message, ex.StackTrace);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (JToken? Token, JToken? HelperToken, string? Error) DetachFromCollectibleLibrary(
        byte[] dllBytes,
        out WeakReference alcRef)
    {
        var alc = new AssemblyLoadContext("SelectorDetachTest", isCollectible: true);
        alcRef = new WeakReference(alc, trackResurrection: true);
        try
        {
            Assembly asm;
            using (var ms = new MemoryStream(dllBytes, writable: false))
                asm = alc.LoadFromStream(ms);

            var factoryType = asm.GetType("SelectorFactory")!;
            var createMethod = factoryType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
            var anon = createMethod.Invoke(null, null);

            var ok = SendCodeAssemblyLoader.TryToDetachedJToken(anon, out var token, out var error);
            Assert.True(ok, error);
            var helperToken = SendCodeAssemblyLoader.ToDetachedJToken(anon);
            return (token, helperToken, error);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void Host_jobject_wrapping_jvalue_object_detaches_collectible_type_and_rejects_api_object()
    {
        // 1. Live COM/API object smuggled via JRaw (JValue subclass) inside JObject must still be refused by IsApiObject.
        var wrappedApi = new JObject { ["d"] = new JRaw(new Inventor.F2Harness.FakeApiObject()) };
        Assert.False(SendCodeAssemblyLoader.TryToDetachedJToken(wrappedApi, out _, out var apiErr));
        Assert.NotNull(apiErr);
        Assert.Contains("live Inventor API object", apiErr);

        // 2. Collectible script enum (JValue(enum)) and POCO (JRaw(obj)) inside host JObject must detach & unload ALC.
        var artifact = CompileScript(@"
            enum LocalKind { Alpha = 7 }
            return new Newtonsoft.Json.Linq.JObject
            {
                [""e""] = new Newtonsoft.Json.Linq.JValue(LocalKind.Alpha),
                [""x""] = new Newtonsoft.Json.Linq.JRaw(new { tag = ""wrapped"", count = 7 }),
            };
        ");
        var detached = RunCollectible(artifact, new SendCodeTestGlobals(), out var alcRef, out var err);
        Assert.Null(err);
        var jo = Assert.IsType<JObject>(detached);
        Assert.Equal(7, jo.Value<int>("e"));
        Assert.Equal("wrapped", (string?)jo["x"]?["tag"]);
        Assert.Equal(7, jo["x"]?.Value<int>("count"));
        WaitForUnload(alcRef);
        Assert.False(alcRef.IsAlive, "Collectible ALC was pinned by JValue/JRaw inside host JObject.");
    }

    [Fact]
    public void ExpandoObject_and_generic_dictionary_detach_as_jobject_not_jarray()
    {
        dynamic expando = new System.Dynamic.ExpandoObject();
        expando.width = 42;
        expando.label = "plate";

        Assert.True(SendCodeAssemblyLoader.TryToDetachedJToken((object)expando, out var token, out var err), err);
        var jo = Assert.IsType<JObject>(token);
        Assert.Equal(42, jo.Value<int>("width"));
        Assert.Equal("plate", (string?)jo["label"]);
    }

    private static void WaitForUnload(WeakReference alcRef)
    {
        for (int i = 0; i < 40 && alcRef.IsAlive; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            if (alcRef.IsAlive)
                Thread.Sleep(15);
        }
    }
}
