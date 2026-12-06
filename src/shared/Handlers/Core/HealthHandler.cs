#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using Inventor;

namespace Bimwright.Ipt.Shared.Handlers.Core;

/// <summary>
/// <c>health</c> — read-only liveness probe. Reports the add-in year, process id, and whether an
/// active document is open (with its document type). STA-bound: casts <see cref="InventorCommandContext.Application"/>
/// to <c>Inventor.Application</c>.
/// </summary>
public sealed class HealthHandler : IInventorCommand
{
    public string Name => "health";
    public bool IsReadOnly => true;

    public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
    {
        var meta = new InventorResponseMeta { TargetId = ctx.TargetId, InventorYear = ctx.InventorYear == 0 ? null : ctx.InventorYear };
        var app = (Application)ctx.Application!;

        global::Inventor.Document? doc;
        try { doc = app.ActiveDocument; }
        catch { doc = null; }

        string? lengthUnitsEnum = null;
        if (doc != null)
        {
            try { lengthUnitsEnum = doc.UnitsOfMeasure?.LengthUnits.ToString(); }
            catch { lengthUnitsEnum = null; }
        }

        // This health call itself occupies one queue slot while it executes — subtract it so
        // `pending_commands`/`sta_busy` describe *other* work on the STA thread (spec F2-b).
        var pendingOthers = Math.Max(0, (ctx.StaQueue?.PendingCommands ?? 0) - 1);

        var data = new JObject
        {
            ["inventor_year"] = ctx.InventorYear,
            ["process_id"] = System.Diagnostics.Process.GetCurrentProcess().Id,
            ["has_active_document"] = doc != null,
            ["document_type"] = doc != null ? doc.DocumentType.ToString() : null,
            ["display_unit_system"] = DocumentUnitsInfo.ClassifySystem(lengthUnitsEnum) is { } unitSys ? (JToken)unitSys : JValue.CreateNull(),
            ["sta_busy"] = pendingOthers > 0,
            ["pending_commands"] = pendingOthers,
            ["modal_dialog"] = Bimwright.Ipt.Shared.Plugin.ModalDialogProbe.Probe(),
        }.WithHostBusy(staBusy: pendingOthers > 0);
        return InventorCommandResult.Success(Guid.Empty, data, meta);
    }
}
#endif
