using System;
using System.Globalization;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Handlers.Core;

/// <summary>
/// Explicit agent-reported outcome; does not infer completion, inspect or modify any document.
/// The normal post-response notification hook turns the returned DTO into a summary card.
/// STA-independent: the command touches no Inventor API, so the add-in answers it on the listener
/// thread and it still reports while the STA is jammed. A server that saved the report first sends its
/// <c>report_id</c>; it is echoed so the card row can open that report (older servers send none).
/// </summary>
public sealed class ReportTaskResultHandler : IStaIndependentCommand
{
    public string Name => "report_task_result";
    public bool IsReadOnly => true;

    public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
    {
        var meta = new InventorResponseMeta { TargetId = ctx.TargetId, InventorYear = ctx.InventorYear == 0 ? null : ctx.InventorYear };
        var taskId = ReportLimits.SingleLine(p["task_id"], ReportLimits.TaskIdLength);
        var summary = ReportLimits.SingleLine(p["summary"], ReportLimits.SummaryLength);
        var outcome = ReportLimits.SingleLine(p["outcome"], 20);
        if (taskId == null || summary == null || (outcome != "completed" && outcome != "failed" && outcome != "cancelled"))
            return InventorCommandResult.Fail(Guid.Empty, InventorErrorCodes.INVALID_ARGUMENT,
                "task_id (1-80 chars) and summary (1-120 chars) must be nonempty single-line strings; outcome must be completed, failed or cancelled.", meta);
        var data = new JObject
        {
            ["task_id"] = taskId, ["outcome"] = outcome, ["summary"] = summary,
            ["agent_reported"] = true,
        };
        if (p["report_id"] is JValue { Type: JTokenType.String } id && ((string)id!).Length == 32
            && Guid.TryParseExact((string)id!, "N", out _))
            data["report_id"] = ((string)id!).ToLowerInvariant();
        return InventorCommandResult.Success(Guid.Empty, data, meta);
    }

}
