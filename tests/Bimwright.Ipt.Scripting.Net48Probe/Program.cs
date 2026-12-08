using System;
using System.IO;
using System.Reflection;
using Bimwright.Ipt.Shared.Plugin;

// Usage: probe baseline|resolver. Prints one line and exits 0 when the payload instrumented and compiled
// a script, or prints the exception chain and exits 1.
internal static class Program
{
    private static int Main(string[] args)
    {
        var engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine");
        if (args.Length == 1 && args[0] == "resolver") PrivateDependencyResolver.Register(engine);
        try
        {
            var entry = Assembly.LoadFrom(Path.Combine(engine, "Bimwright.Ipt.Scripting.Net48Payload.dll"))
                .GetType("Bimwright.Ipt.Scripting.Net48Payload.ProbeEntry", true)!;
            var instrumented = (string)entry.GetMethod("Instrument")!.Invoke(null, new object[] { "for (var i = 0; i < 2; i++) { } return 1;" })!;
            var errors = (int)entry.GetMethod("CompileErrors")!.Invoke(null, new object[] { "return 1;" })!;
            Console.WriteLine("instrumented=" + instrumented.Contains("IptGuard.Check") + " compile_errors=" + errors);
            return 0;
        }
        catch (Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException) Console.WriteLine(e.GetType().Name + ": " + e.Message);
            return 1;
        }
    }
}
