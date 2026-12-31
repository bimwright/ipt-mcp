using System;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Security;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Handlers;

/// <summary>
/// Shared transaction-abort and rollback-honesty helper for write handlers.
/// Matches <see cref="PartMutation"/>'s failure receipt (<c>rolled_back</c>,
/// <c>mutation_applied</c>, <c>rollback_failed</c>) so <c>batch_execute</c>
/// detects failed aborts and halts even under <c>continue_on_error: true</c>.
/// </summary>
internal static class TransactionRollback
{
    /// <summary>
    /// Attempts <paramref name="abort"/>. Returns <c>true</c> on success;
    /// returns <c>false</c> with a sanitized <paramref name="rollbackError"/> when it throws.
    /// </summary>
    internal static bool TryAbort(Action abort, out string? rollbackError)
    {
        if (abort is null) throw new ArgumentNullException(nameof(abort));
        try
        {
            abort();
            rollbackError = null;
            return true;
        }
        catch (Exception ex)
        {
            var sanitized = ErrorSanitizer.Sanitize(ex);
            rollbackError = string.IsNullOrEmpty(sanitized) ? ex.GetType().Name : sanitized;
            return false;
        }
    }

    /// <summary>
    /// Aborts an open transaction (when <paramref name="abort"/> is non-null) and builds an honest
    /// failure result. Never claims the operation was rolled back when no transaction was active
    /// or when <paramref name="abort"/> threw.
    /// </summary>
    internal static InventorCommandResult Fail(
        InventorCommandContext ctx,
        string command,
        string? primaryError,
        Action? abort,
        string errorCodeIfRolledBack = InventorErrorCodes.API_ERROR)
    {
        var rolledBack = false;
        string? rollbackError = null;
        if (abort is not null)
            rolledBack = TryAbort(abort, out rollbackError);

        var cleanPrimary = ErrorSanitizer.Sanitize(primaryError);
        if (string.IsNullOrEmpty(cleanPrimary)) cleanPrimary = "unknown error";

        if (rollbackError is not null)
            return FailAfterAbortFailure(ctx, command, cleanPrimary, rollbackError);

        var message = rolledBack
            ? $"{command} failed (rolled back): {cleanPrimary}"
            : $"{command} failed: {cleanPrimary}";
        var result = HandlerBase.FailForSupport(ctx, errorCodeIfRolledBack, message);
        result.Data = BuildReceipt(rolledBack: rolledBack, rollbackFailed: false);
        return result;
    }

    /// <summary>
    /// Builds an honest failure result when a transaction abort was already attempted and threw
    /// (for example, an explicit abort after a validation or item failure inside the try block).
    /// </summary>
    internal static InventorCommandResult FailAfterAbortFailure(
        InventorCommandContext ctx,
        string command,
        string? primaryError,
        string rollbackError)
    {
        var cleanPrimary = ErrorSanitizer.Sanitize(primaryError);
        if (string.IsNullOrEmpty(cleanPrimary)) cleanPrimary = "unknown error";
        var cleanRollback = ErrorSanitizer.Sanitize(rollbackError);
        if (string.IsNullOrEmpty(cleanRollback)) cleanRollback = "unknown error";

        var result = HandlerBase.FailForSupport(
            ctx,
            InventorErrorCodes.API_ERROR,
            $"{command} failed: {cleanPrimary}; transaction rollback failed: {cleanRollback}");
        result.Data = BuildReceipt(rolledBack: false, rollbackFailed: true);
        return result;
    }

    internal static JObject BuildReceipt(bool rolledBack, bool rollbackFailed) => new()
    {
        ["rolled_back"] = rolledBack && !rollbackFailed,
        ["mutation_applied"] = rollbackFailed ? new JValue("unknown") : new JValue(false),
        ["rollback_failed"] = rollbackFailed,
    };
}
