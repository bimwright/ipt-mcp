using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Plugin;
using Xunit;

namespace Bimwright.Ipt.Tests;

// Inventor 2022-2024 (net48): System.Memory asks for System.Runtime.CompilerServices.Unsafe 4.0.4.1 while the
// add-in ships 6.0.0.0, so without a resolver the first Roslyn parse fails with PerTypeValues`1 (dwg-mcp#37).
public sealed class Net48ScriptDependencyTests
{
    private const string Token = "b03f5f7f11d50a3a";

    [Fact]
    public async Task Net48_payload_without_the_resolver_fails_with_PerTypeValues()
    {
        // Guards the probe itself: if this passes without the resolver, the probe no longer reproduces the bug.
        var (exitCode, output) = await RunProbe("baseline");
        Assert.True(exitCode == 1, output);
        Assert.Contains("PerTypeValues`1", output);
        Assert.Contains("System.Runtime.CompilerServices.Unsafe, Version=4.0.4.1", output);
    }

    [Fact]
    public async Task Net48_payload_with_the_resolver_instruments_and_compiles()
    {
        var (exitCode, output) = await RunProbe("resolver");
        Assert.True(exitCode == 0, output);
        Assert.Contains("instrumented=True compile_errors=0", output);
    }

    [Fact]
    public void Resolver_serves_a_newer_copy_of_a_listed_dependency()
    {
        using var dir = new TempDir("System.Runtime.CompilerServices.Unsafe");
        var path = PrivateDependencyResolver.FindCopy(dir.Path, Request("System.Runtime.CompilerServices.Unsafe", "4.0.4.1"),
            _ => Copy("System.Runtime.CompilerServices.Unsafe", "6.0.0.0"));
        Assert.Equal(System.IO.Path.Combine(dir.Path, "System.Runtime.CompilerServices.Unsafe.dll"), path);
    }

    [Fact]
    public void Resolver_refuses_an_older_copy()
    {
        using var dir = new TempDir("System.Memory");
        Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path, Request("System.Memory", "4.0.2.0"),
            _ => Copy("System.Memory", "4.0.1.2")));
    }

    [Fact]
    public void Resolver_refuses_a_copy_with_another_public_key_token()
    {
        using var dir = new TempDir("System.Memory");
        var other = Copy("System.Memory", "4.0.1.2");
        other.SetPublicKeyToken(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path, Request("System.Memory", "4.0.1.2"), _ => other));
    }

    [Fact]
    public void Resolver_ignores_assemblies_outside_the_script_dependency_set()
    {
        using var dir = new TempDir("Newtonsoft.Json");
        Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path, "Newtonsoft.Json, Version=12.0.0.0, Culture=neutral, PublicKeyToken=30ad4fe6b2a6aeed",
            _ => throw new InvalidOperationException("must not read a file outside the set")));
    }

    [Fact]
    public void Resolver_returns_null_when_the_add_in_has_no_copy()
    {
        using var dir = new TempDir();
        Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path, Request("System.Buffers", "4.0.3.0"),
            _ => throw new InvalidOperationException("must not read a missing file")));
    }

    private static string Request(string name, string version) =>
        $"{name}, Version={version}, Culture=neutral, PublicKeyToken={Token}";

    private static AssemblyName Copy(string name, string version) => new(Request(name, version));

    private static async Task<(int ExitCode, string Output)> RunProbe(string mode)
    {
        var probe = System.IO.Path.Combine(AppContext.BaseDirectory, "script-probe-net48", "Bimwright.Ipt.Scripting.Net48Probe.exe");
        using var process = Process.Start(new ProcessStartInfo(probe)
        {
            ArgumentList = { mode }, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        })!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout + await stderr);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "iptmcp-deps-" + Guid.NewGuid().ToString("N"));

        public TempDir(params string[] assemblies)
        {
            Directory.CreateDirectory(Path);
            foreach (var name in assemblies) File.WriteAllText(System.IO.Path.Combine(Path, name + ".dll"), "");
        }

        public void Dispose() => Directory.Delete(Path, true);
    }
}
