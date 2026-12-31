using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// F4-P1: batch iteration semantics — max-20 cap, blocked command names, stop-at-first-error
/// vs continue_on_error, per-step result shape. The transaction lifecycle and real dispatch
/// live in BatchExecuteHandler (plugin-side); here the invoke lambda is a stub.
/// </summary>
public sealed class BatchExecutorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_step_rollback_stops_even_a_continue_on_error_batch(bool continueOnError)
    {
        var calls = 0;
        var outcome = BatchExecutor.Run(Cmds(new { command = "first" }, new { command = "second" }),
            continueOnError, (_, _) => { calls++; return BatchExecutor.StepResult.Failure("rollback failed", requiresRollback: true); });
        Assert.True(outcome.AnyFailed);
        Assert.True(outcome.RequiresRollback);
        Assert.Equal(1, calls);
        Assert.Single(outcome.Results);
    }

    private static JArray Cmds(params object[] items)
        => new(items.Select(i => JObject.FromObject(i)).Cast<JToken>().ToArray());

    [Fact]
    public void Happy_path_runs_every_step_and_collects_data()
    {
        var cmds = Cmds(
            new { command = "create_sketch", @params = new { plane = "XY" } },
            new { command = "close_sketch" });

        var outcome = BatchExecutor.Run(cmds, false,
            (name, p) => BatchExecutor.StepResult.Success(new JObject { ["echo"] = name }));

        Assert.False(outcome.AnyFailed);
        Assert.Equal(2, outcome.Results.Count);
        Assert.Equal("create_sketch", (string?)outcome.Results[0]?["data"]?["echo"]);
        Assert.Equal("close_sketch", (string?)outcome.Results[1]?["data"]?["echo"]);
    }

    [Fact]
    public void Over_20_commands_fails_upfront()
    {
        var cmds = new JArray(Enumerable.Range(0, 21).Select(_ => JObject.FromObject(new { command = "noop" })));
        var invoked = 0;

        var outcome = BatchExecutor.Run(cmds, true, (_, _) => { invoked++; return BatchExecutor.StepResult.Success(null); });

        Assert.True(outcome.AnyFailed);
        Assert.Equal(0, invoked);
        Assert.Single(outcome.Results);
        Assert.Contains("at most 20", (string?)outcome.Results[0]?["error"]);
    }

    [Theory]
    [InlineData("batch_execute")]
    [InlineData("Batch_Execute")]        // registry is OrdinalIgnoreCase — so is the block list
    [InlineData("send_code")]
    [InlineData("SEND_CODE")]
    [InlineData("run_baked_tool")]
    [InlineData("apply_bake")]
    [InlineData("new_part")]             // document lifecycle — would move later steps onto another doc
    [InlineData("new_assembly")]
    [InlineData("open_document")]
    [InlineData("close_document")]
    [InlineData("save_document")]
    [InlineData("derive_envelope")]     // creates + activates a new document mid-transaction
    public void Blocked_commands_are_rejected_without_invoking(string blocked)
    {
        var cmds = Cmds(new { command = blocked });
        var invoked = 0;

        var outcome = BatchExecutor.Run(cmds, false, (_, _) => { invoked++; return BatchExecutor.StepResult.Success(null); });

        Assert.True(outcome.AnyFailed);
        Assert.Equal(0, invoked);
        Assert.Contains("cannot run inside batch_execute", (string?)outcome.Results[0]?["error"]);
    }

    [Fact]
    public void Stops_at_first_error_by_default()
    {
        var cmds = Cmds(
            new { command = "good" },
            new { command = "bad" },
            new { command = "never" });

        var outcome = BatchExecutor.Run(cmds, false, (name, _) =>
            name == "bad"
                ? BatchExecutor.StepResult.Failure("boom")
                : BatchExecutor.StepResult.Success(null));

        Assert.True(outcome.AnyFailed);
        Assert.Equal(2, outcome.Results.Count);         // 'never' never ran
        Assert.Equal("boom", (string?)outcome.Results[1]?["error"]);
    }

    [Theory]
    [InlineData("new_sheet_fabrication_part", false)]
    [InlineData("NEW_SHEET_FABRICATION_PART", false)]
    [InlineData("new_sheet_fabrication_part", true)]
    [InlineData("NEW_SHEET_FABRICATION_PART", true)]
    public void Sheet_fabrication_creation_never_redirects_batch_writes(string command, bool continueOnError)
    {
        var invoked = new List<string>();
        var outcome = BatchExecutor.Run(Cmds(
            new { command },
            new { command = "sheet_fabrication_info" }), continueOnError,
            (name, _) => { invoked.Add(name); return BatchExecutor.StepResult.Success(null); });

        Assert.True(outcome.AnyFailed);
        Assert.DoesNotContain(command, invoked);
        Assert.Contains("cannot run inside batch_execute", (string?)outcome.Results[0]?["error"]);
        Assert.Equal(continueOnError ? new[] { "sheet_fabrication_info" } : Array.Empty<string>(), invoked);
    }

    [Fact]
    public void Continue_on_error_runs_remaining_steps()
    {
        var cmds = Cmds(
            new { command = "good" },
            new { command = "bad" },
            new { command = "also_good" });

        var outcome = BatchExecutor.Run(cmds, true, (name, _) =>
            name == "bad"
                ? BatchExecutor.StepResult.Failure("boom")
                : BatchExecutor.StepResult.Success(null));

        Assert.True(outcome.AnyFailed);
        Assert.Equal(3, outcome.Results.Count);
        Assert.True((bool?)outcome.Results[2]?["ok"]);
    }

    [Fact]
    public void Missing_command_field_is_a_step_failure()
    {
        var cmds = Cmds(new { @params = new { a = 1 } });

        var outcome = BatchExecutor.Run(cmds, false, (_, _) => BatchExecutor.StepResult.Success(null));

        Assert.True(outcome.AnyFailed);
        Assert.Contains("missing 'command'", (string?)outcome.Results[0]?["error"]);
    }

    [Fact]
    public void Invoke_exceptions_become_step_failures_not_throws()
    {
        var cmds = Cmds(new { command = "explode" });

        var outcome = BatchExecutor.Run(cmds, false, (_, _) => throw new InvalidOperationException("kaboom"));

        Assert.True(outcome.AnyFailed);
        Assert.Contains("kaboom", (string?)outcome.Results[0]?["error"]);
    }

    [Fact]
    public void Non_object_params_is_a_step_failure_not_silent_empty()
    {
        var cmds = Cmds(new { command = "x", @params = "not-an-object" });

        var invoked = 0;
        var outcome = BatchExecutor.Run(cmds, false, (_, _) => { invoked++; return BatchExecutor.StepResult.Success(null); });

        Assert.True(outcome.AnyFailed);
        Assert.Equal(0, invoked);
        Assert.Contains("'params' must be an object", (string?)outcome.Results[0]?["error"]);
    }

    [Fact]
    public void Invoke_receives_params_and_empty_object_by_default()
    {
        JObject? seen = null;
        var cmds = Cmds(new { command = "x", @params = new { n = 7 } });
        BatchExecutor.Run(cmds, false, (_, p) => { seen = p; return BatchExecutor.StepResult.Success(null); });
        Assert.Equal(7, (int?)seen?["n"]);

        var cmds2 = Cmds(new { command = "x" });
        BatchExecutor.Run(cmds2, false, (_, p) => { seen = p; return BatchExecutor.StepResult.Success(null); });
        Assert.Empty(seen!);
    }

    [Theory]
    [InlineData(false, """{"document":"Other.ipt","name":"d0","value":"10 mm"}""")]
    [InlineData(true, """{"document":"Other.ipt","name":"d0","value":"10 mm"}""")]
    [InlineData(false, """{"Document":"C:\\work\\Other.ipt"}""")]
    [InlineData(true, """{"document":123}""")]
    [InlineData(false, """{"document":{"path":"Other.ipt"}}""")]
    public void Cross_document_params_are_rejected_without_invoking(bool continueOnError, string subParamsJson)
    {
        var cmds = new JArray(
            new JObject { ["command"] = "set_parameter", ["params"] = JObject.Parse(subParamsJson) },
            new JObject { ["command"] = "list_bodies", ["params"] = new JObject() });
        var invoked = new List<string>();

        var outcome = BatchExecutor.Run(cmds, continueOnError, (name, _) =>
        {
            invoked.Add(name);
            return BatchExecutor.StepResult.Success(null);
        });

        Assert.True(outcome.AnyFailed);
        Assert.DoesNotContain("set_parameter", invoked);
        Assert.False((bool)outcome.Results[0]["ok"]!);
        var err = (string?)outcome.Results[0]["error"] ?? "";
        Assert.Contains("params.document", err);
        Assert.Contains("active document", err);
        Assert.Equal(continueOnError ? new[] { "list_bodies" } : Array.Empty<string>(), invoked);
    }

    [Theory]
    [InlineData("""{"document":null}""")]
    [InlineData("""{"document":""}""")]
    [InlineData("""{"document":"   "}""")]
    public void Null_or_whitespace_params_document_targets_active_document_and_is_allowed(string subParamsJson)
    {
        var cmds = new JArray(
            new JObject { ["command"] = "set_parameter", ["params"] = JObject.Parse(subParamsJson) });
        var invoked = 0;

        var outcome = BatchExecutor.Run(cmds, false, (_, _) =>
        {
            invoked++;
            return BatchExecutor.StepResult.Success(new JObject { ["ok"] = true });
        });

        Assert.False(outcome.AnyFailed);
        Assert.Equal(1, invoked);
    }

    [Fact]
    public void TransactionRollback_reports_rolled_back_honestly_when_abort_succeeds()
    {
        var aborted = false;
        var result = TransactionRollback.Fail(
            new InventorCommandContext(),
            "delete_occurrences",
            "occurrence delete failed",
            () => aborted = true);

        Assert.True(aborted);
        Assert.False(result.Ok);
        Assert.Equal(InventorErrorCodes.API_ERROR, result.Error!.Code);
        Assert.Contains("(rolled back)", result.Error.Message);
        Assert.Contains("occurrence delete failed", result.Error.Message);

        var data = Assert.IsType<JObject>(result.Data);
        Assert.True((bool)data["rolled_back"]!);
        Assert.False((bool)data["mutation_applied"]!);
        Assert.False((bool)data["rollback_failed"]!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransactionRollback_reports_rollback_failed_without_claiming_rolled_back_when_abort_throws(bool continueOnError)
    {
        var result = TransactionRollback.Fail(
            new InventorCommandContext(),
            "build_solids",
            "extrude threw COM E_FAIL",
            () => throw new InvalidOperationException(@"Abort failed on C:\Users\alice\secret.ipt"));

        Assert.False(result.Ok);
        Assert.Equal(InventorErrorCodes.API_ERROR, result.Error!.Code);
        Assert.Contains("transaction rollback failed:", result.Error.Message);
        Assert.DoesNotContain("(rolled back)", result.Error.Message);
        Assert.DoesNotContain("was rolled back", result.Error.Message);
        Assert.DoesNotContain(@"C:\Users\alice\secret.ipt", result.Error.Message);

        var data = Assert.IsType<JObject>(result.Data);
        Assert.False((bool)data["rolled_back"]!);
        Assert.Equal("unknown", (string?)data["mutation_applied"]);
        Assert.True((bool)data["rollback_failed"]!);

        // Feeding this receipt into BatchExecutor must halt the batch even with continue_on_error=true.
        var laterCalls = 0;
        var outcome = BatchExecutor.Run(
            Cmds(new { command = "build_solids" }, new { command = "extrude" }),
            continueOnError,
            (cmd, _) =>
            {
                if (cmd != "build_solids")
                {
                    laterCalls++;
                    return BatchExecutor.StepResult.Success(null);
                }
                return BatchExecutor.StepResult.Failure(
                    $"{result.Error.Code}: {result.Error.Message}",
                    (bool?)(result.Data as JObject)?["rollback_failed"] == true);
            });

        Assert.True(outcome.AnyFailed);
        Assert.True(outcome.RequiresRollback);
        Assert.Equal(0, laterCalls);
        Assert.Single(outcome.Results);
    }

    [Fact]
    public void TransactionRollback_without_active_transaction_never_claims_rolled_back()
    {
        var result = TransactionRollback.Fail(
            new InventorCommandContext(),
            "set_occurrence_state",
            "StartTransaction failed",
            abort: null);

        Assert.False(result.Ok);
        Assert.Equal(InventorErrorCodes.API_ERROR, result.Error!.Code);
        Assert.DoesNotContain("(rolled back)", result.Error.Message);
        Assert.DoesNotContain("was rolled back", result.Error.Message);

        var data = Assert.IsType<JObject>(result.Data);
        Assert.False((bool)data["rolled_back"]!);
        Assert.False((bool)data["mutation_applied"]!);
        Assert.False((bool)data["rollback_failed"]!);
    }

    [Fact]
    public void TransactionRollback_TryAbort_returns_true_on_success_and_sanitized_error_on_throw()
    {
        Assert.True(TransactionRollback.TryAbort(() => { }, out var okErr));
        Assert.Null(okErr);

        Assert.False(TransactionRollback.TryAbort(
            () => throw new InvalidOperationException(@"COM abort error in C:\secret\part.ipt"),
            out var failErr));
        Assert.NotNull(failErr);
        Assert.Contains("COM abort error", failErr);
        Assert.DoesNotContain(@"C:\secret\part.ipt", failErr);
    }
}
