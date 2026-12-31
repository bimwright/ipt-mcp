using System;
using System.Collections.Generic;
using System.Linq;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Handlers;

/// <summary>
/// F4-P1 batch iteration logic, factored out of <c>BatchExecuteHandler</c> so it can be
/// unit-tested without a live Inventor document or transaction. The handler owns the
/// <c>TransactionManager.StartTransaction</c> lifecycle and decides End/Abort from
/// <see cref="Outcome.AnyFailed"/>. Ported from rvt-mcp's BatchExecutor (spec: "mirror rvt").
/// </summary>
public static class BatchExecutor
{
    public const int MaxCommands = BatchCommandPolicy.MaxCommands;

    /// <summary>
    /// Commands that must never run inside a batch. OrdinalIgnoreCase: the command registry
    /// compares case-insensitively, so a case-sensitive list here would be bypassable.
    /// </summary>
    public static readonly IReadOnlyCollection<string> BlockedCommands = BatchCommandPolicy.BlockedCommands;

    public sealed class Outcome
    {
        public JArray Results { get; } = new();
        public bool AnyFailed { get; set; }
        public bool RequiresRollback { get; set; }
    }

    public sealed class StepResult
    {
        public bool Ok { get; init; }
        public JToken? Data { get; init; }
        public string? Error { get; init; }
        public bool RequiresRollback { get; init; }

        public static StepResult Success(JToken? data) => new() { Ok = true, Data = data };
        public static StepResult Failure(string error, bool requiresRollback = false)
            => new() { Error = error, RequiresRollback = requiresRollback };
    }

    public static string TooManyCommandsMessage(int count)
        => BatchCommandPolicy.TooManyCommandsMessage(count);

    public static string BlockedCommandMessage(string name)
        => BatchCommandPolicy.BlockedCommandMessage(name);

    /// <param name="commands">The <c>commands</c> JArray: items are {command, params}.</param>
    /// <param name="continueOnError">If false, stops at the first failure.</param>
    /// <param name="invoke">Runs one already-validated sub-command; wraps the real dispatcher in the handler.</param>
    public static Outcome Run(JArray commands, bool continueOnError, Func<string, JObject, StepResult> invoke)
    {
        if (commands is null) throw new ArgumentNullException(nameof(commands));   // net48: no ThrowIfNull
        if (invoke is null) throw new ArgumentNullException(nameof(invoke));

        var outcome = new Outcome();

        if (commands.Count > MaxCommands)
        {
            outcome.AnyFailed = true;
            outcome.Results.Add(new JObject
            {
                ["index"] = -1,
                ["ok"] = false,
                ["error"] = TooManyCommandsMessage(commands.Count),
            });
            return outcome;
        }

        for (var i = 0; i < commands.Count; i++)
        {
            var cmd = commands[i] as JObject;
            var cmdToken = cmd?["command"];
            if (cmdToken is not null && cmdToken.Type != JTokenType.Null && cmdToken.Type != JTokenType.String)
            {
                if (!AddFailure(outcome, i, "command must be a string", continueOnError)) return outcome;
                continue;
            }
            var cmdName = cmdToken is { Type: JTokenType.String } ? ((string)cmdToken!).Trim() : null;

            if (string.IsNullOrWhiteSpace(cmdName))
            {
                if (!AddFailure(outcome, i, "missing 'command' field", continueOnError)) return outcome;
                continue;
            }

            if (BatchCommandPolicy.IsBlocked(cmdName))
            {
                if (!AddFailure(outcome, i, BlockedCommandMessage(cmdName!), continueOnError)) return outcome;
                continue;
            }

            var paramsToken = cmd!["params"];
            if (paramsToken is not null && paramsToken.Type != JTokenType.Null && paramsToken is not JObject)
            {
                if (!AddFailure(outcome, i, "'params' must be an object", continueOnError)) return outcome;
                continue;
            }
            var subParams = paramsToken as JObject ?? new JObject();
            if (BatchCommandPolicy.HasCrossDocumentTarget(subParams))
            {
                if (!AddFailure(outcome, i, BatchCommandPolicy.CrossDocumentNotAllowedMessage(cmdName!), continueOnError)) return outcome;
                continue;
            }
            StepResult r;
            try
            {
                r = invoke(cmdName!, subParams);
            }
            catch (Exception ex)
            {
                if (!AddFailure(outcome, i, ex.Message, continueOnError)) return outcome;
                continue;
            }

            if (r.RequiresRollback)
            {
                // An uncertain step must not be followed by more writes or committed by continue_on_error.
                outcome.RequiresRollback = true;
                AddFailure(outcome, i, r.Error ?? "step rollback failed", false);
                return outcome;
            }
            if (r.Ok)
            {
                outcome.Results.Add(new JObject
                {
                    ["index"] = i,
                    ["ok"] = true,
                    ["data"] = r.Data ?? JValue.CreateNull(),
                });
            }
            else if (!AddFailure(outcome, i, r.Error ?? "unknown error", continueOnError))
            {
                return outcome;
            }
        }

        return outcome;
    }

    private static bool AddFailure(Outcome outcome, int index, string error, bool continueOnError)
    {
        outcome.Results.Add(new JObject
        {
            ["index"] = index,
            ["ok"] = false,
            ["error"] = error,
        });
        outcome.AnyFailed = true;
        return continueOnError;
    }
}
