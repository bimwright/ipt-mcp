using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace Bimwright.Ipt.Scripting.Net48Payload;

/// <summary>Entry points the net48 probe calls by reflection, in the add-in's order: instrument, then compile.</summary>
public static class ProbeEntry
{
    public static string Instrument(string code) => Bimwright.Ipt.Shared.Handlers.Code.ScriptLoopGuard.Instrument(code);

    public static int CompileErrors(string code) =>
        CSharpScript.Create<object>(code, ScriptOptions.Default.WithReferences(typeof(object).Assembly))
            .GetCompilation().GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error);
}
