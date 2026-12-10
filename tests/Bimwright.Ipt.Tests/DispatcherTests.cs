// These tests exercise WS1-B's CommandDispatcher / IInventorCommand / InventorCommandContext,
// which live in src/shared/Infrastructure (globbed into this test assembly). While WS1-B is
// still in flight those files may be absent; the HAS_INVENTOR_DISPATCHER constant (defined in
// the .csproj only once CommandDispatcher.cs exists) keeps this file compiling to nothing so
// the rest of the suite stays green. It activates automatically at integration.
#if HAS_INVENTOR_DISPATCHER
using System;
using System.Collections.Generic;
using System.Linq;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// CommandDispatcher behavior with a fake in-memory IInventorCommand:
///   unknown command → INVALID_ARGUMENT;
///   write command while read-only → READ_ONLY (handler never runs);
///   send_code without EnableSendCode → SEND_CODE_DISABLED;
///   handler exception → sanitized API_ERROR;
///   successful response preserves the envelope id.
/// </summary>
public sealed class DispatcherTests
{
    private sealed class FakeCmd : IInventorCommand
    {
        public string Name { get; init; } = "";
        public bool IsReadOnly { get; init; }
        public Func<InventorCommandResult>? Body { get; init; }
        public InventorCommandResult Execute(InventorCommandContext ctx, JObject p) => Body!();
    }

    private static CommandDispatcher Make(params IInventorCommand[] cmds)
        => new(cmds.ToDictionary(c => c.Name, StringComparer.Ordinal), 10 * 1024 * 1024);

    [Fact]
    public void UnknownCommandIsInvalidArgument()
    {
        var d = Make();
        var r = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Command = "nope" });
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, r.Error!.Code);
    }

    [Fact]
    public void WriteCommandBlockedInReadOnly()
    {
        var d = Make(new FakeCmd { Name = "extrude", IsReadOnly = false, Body = () => throw new Exception("should not run") });
        var r = d.Dispatch(new InventorCommandContext { ReadOnly = true }, new InventorCommandEnvelope { Command = "extrude" });
        Assert.Equal(InventorErrorCodes.READ_ONLY, r.Error!.Code);
    }

    [Fact]
    public void ReadOnlyCommandAllowedInReadOnly()
    {
        var d = Make(new FakeCmd
        {
            Name = "list_parameters",
            IsReadOnly = true,
            Body = () => InventorCommandResult.Success(Guid.Empty, new JObject { ["ok"] = true }, new InventorResponseMeta()),
        });
        var r = d.Dispatch(new InventorCommandContext { ReadOnly = true }, new InventorCommandEnvelope { Command = "list_parameters" });
        Assert.True(r.Ok);
    }

    [Fact]
    public void SendCodeBlockedUnlessEnabled()
    {
        var d = Make(new FakeCmd { Name = "send_code", IsReadOnly = false, Body = () => throw new Exception("should not run") });
        var r = d.Dispatch(new InventorCommandContext { EnableSendCode = false }, new InventorCommandEnvelope { Command = "send_code" });
        Assert.Equal(InventorErrorCodes.SEND_CODE_DISABLED, r.Error!.Code);
    }

    [Fact]
    public void SendCodeAbsentFromRegistryIsSendCodeDisabledWhenPluginGateIsOff()
    {
        var d = Make();
        var r = d.Dispatch(new InventorCommandContext { EnableSendCode = false }, new InventorCommandEnvelope { Command = "send_code" });
        Assert.Equal(InventorErrorCodes.SEND_CODE_DISABLED, r.Error!.Code);
    }

    [Fact]
    public void HandlerExceptionBecomesSanitizedApiError()
    {
        var d = Make(new FakeCmd
        {
            Name = "boom",
            IsReadOnly = true,
            Body = () => throw new InvalidOperationException(@"fail at C:\secret\path.cs"),
        });
        var r = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Command = "boom" });

        Assert.Equal(InventorErrorCodes.API_ERROR, r.Error!.Code);
        Assert.DoesNotContain(@"C:\secret", r.Error!.Message);   // path stripped by ErrorSanitizer
    }

    [Fact]
    public void HandlerReturnedErrorMessageIsSanitized()
    {
        var d = Make(new FakeCmd
        {
            Name = "open_document",
            IsReadOnly = false,
            Body = () => InventorCommandResult.Fail(Guid.Empty, InventorErrorCodes.API_ERROR,
                @"failed at C:\secret\model.ipt with auth_token=""abcdefghijklmnopqrstuvwxyz012345""",
                new InventorResponseMeta()),
        });

        var r = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Command = "open_document" });

        Assert.Equal(InventorErrorCodes.API_ERROR, r.Error!.Code);
        Assert.DoesNotContain(@"C:\secret", r.Error.Message);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwxyz012345", r.Error.Message);
    }

    [Fact]
    public void SuccessfulHandlerResponseKeepsEnvelopeId()
    {
        var id = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var d = Make(new FakeCmd
        {
            Name = "health",
            IsReadOnly = true,
            Body = () => InventorCommandResult.Success(Guid.Empty, new JObject { ["ok"] = true }, new InventorResponseMeta()),
        });

        var r = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Id = id, Command = "health" });

        Assert.Equal(id, r.Id);
        Assert.True(r.Ok);
    }

    // ---- F3-a: size_warning attach + reject ----------------------------------------------

    [Fact]
    public void Dispatcher_does_not_apply_agent_budget_before_final_serialization()
    {
        var d = Make(new FakeCmd
        {
            Name = "list_parameters",
            IsReadOnly = true,
            Body = () => InventorCommandResult.Success(Guid.Empty,
                new JObject { ["ok"] = true, ["blob"] = new string('x', ResponseSizeGuard.WarningBytes) },
                new InventorResponseMeta()),
        });

        var r = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Command = "list_parameters" });

        Assert.True(r.Ok);
        Assert.Null(r.Data!["size_warning"]);
    }

    [Fact]
    public void Agent_budget_does_not_reject_inside_addin_transport_budget()
    {
        var d = Make(new FakeCmd
        {
            Name = "get_assembly_bom",
            IsReadOnly = true,
            Body = () => InventorCommandResult.Success(Guid.Empty,
                new JObject { ["ok"] = true, ["blob"] = new string('x', ResponseSizeGuard.RejectBytes + 1) },
                new InventorResponseMeta()),
        });

        var r = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Command = "get_assembly_bom" });

        Assert.True(r.Ok);
        Assert.Null(r.Error);
    }

    [Fact]
    public void SmallResponseHasNoSizeWarning()
    {
        var d = Make(new FakeCmd
        {
            Name = "health",
            IsReadOnly = true,
            Body = () => InventorCommandResult.Success(Guid.Empty, new JObject { ["ok"] = true }, new InventorResponseMeta()),
        });

        var r = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Command = "health" });

        Assert.True(r.Ok);
        Assert.Null(r.Data!["size_warning"]);
    }

    [Fact]
    public void Independent_transport_cap_preserves_completed_write_effects()
    {
        var d = new CommandDispatcher(new Dictionary<string, IInventorCommand> { ["create_part"] = new FakeCmd {
            Name = "create_part", IsReadOnly = false, Body = () => InventorCommandResult.Success(Guid.Empty,
                new JObject { ["ok"] = true, ["created"] = true, ["name"] = "Part", ["blob"] = new string('.', 10000) }, new InventorResponseMeta())
        } }, 4096);
        var result = d.Dispatch(new InventorCommandContext(), new InventorCommandEnvelope { Command = "create_part" });
        Assert.True(result.Ok); Assert.True(result.Data!.Value<bool>("created")); Assert.True(result.Data.Value<bool>("response_compacted"));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(Newtonsoft.Json.JsonConvert.SerializeObject(result)) < 4096);
    }

    [Theory]
    [InlineData("SEND_CODE")]
    [InlineData("Send_Code")]
    [InlineData("OPEN_DOCUMENT")]
    [InlineData("HEALTH")]
    [InlineData("Add_Sheet")]
    public void MixedCaseCommandsAreRejectedEvenWhenEnabledAndCannotBypassExactCaseGates(string mixedCase)
    {
        var executed = false;
        var canonical = mixedCase.ToLowerInvariant();
        // Pass an OrdinalIgnoreCase dictionary on purpose to prove CommandDispatcher enforces Ordinal lookup.
        var map = new Dictionary<string, IInventorCommand>(StringComparer.OrdinalIgnoreCase)
        {
            [canonical] = new FakeCmd
            {
                Name = canonical,
                IsReadOnly = canonical == "health",
                Body = () =>
                {
                    executed = true;
                    return InventorCommandResult.Success(Guid.Empty, new JObject { ["ok"] = true }, new InventorResponseMeta());
                },
            },
        };
        var dispatcher = new CommandDispatcher(map, 1024 * 1024);

        var r = dispatcher.Dispatch(
            new InventorCommandContext { EnableSendCode = true, EnableToolBaker = true },
            new InventorCommandEnvelope { Command = mixedCase });

        Assert.False(r.Ok);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, r.Error!.Code);
        Assert.False(executed);
        Assert.False(dispatcher.Commands.ContainsKey(mixedCase));
    }

    [Theory]
    [InlineData("SEND_CODE")]
    [InlineData(" send_code ")]
    [InlineData("ILOGIC_RUN_SNIPPET")]
    [InlineData(" ilogic_upsert_rule ")]
    public void SendCodeGateMatchesTrimmedCaseInsensitivelyBeforeLookup(string command)
    {
        var d = Make(new FakeCmd { Name = "send_code", IsReadOnly = false, Body = () => throw new Exception("should not run") });
        var r = d.Dispatch(new InventorCommandContext { EnableSendCode = false }, new InventorCommandEnvelope { Command = command });
        Assert.Equal(InventorErrorCodes.SEND_CODE_DISABLED, r.Error!.Code);
    }

    [Theory]
    [InlineData(" RUN_BAKED_TOOL ")]
    [InlineData(" Apply_Bake ")]
    public void ToolBakerGateMatchesTrimmedCaseInsensitivelyBeforeLookup(string command)
    {
        var d = Make(new FakeCmd { Name = "run_baked_tool", IsReadOnly = false, Body = () => throw new Exception("should not run") });
        var r = d.Dispatch(new InventorCommandContext { EnableToolBaker = false }, new InventorCommandEnvelope { Command = command });
        Assert.Equal(InventorErrorCodes.TOOLBAKER_DISABLED, r.Error!.Code);
    }

    [Fact]
    public void BatchCommandPolicyBlocksTrimmedMixedCaseCommands()
    {
        Assert.True(BatchCommandPolicy.IsBlocked("  BATCH_EXECUTE  "));
        Assert.True(BatchCommandPolicy.IsBlocked(" SEND_CODE "));
        Assert.True(BatchCommandPolicy.IsBlocked("\tRun_Baked_Tool\n"));
    }
}
#endif
