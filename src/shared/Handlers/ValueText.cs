using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Bimwright.Ipt.Shared.Handlers;

/// <summary>
/// Text of a value exchanged with the agent (iProperty values, iLogic results, messages): numbers always use a dot,
/// whatever the Windows regional format. Dates keep the format they had. API-agnostic.
/// </summary>
internal static class ValueText
{
    /// <summary>Also takes a JSON token: <c>JValue.ToString()</c> follows the regional format too.</summary>
    internal static string? Of(object? value) =>
        value is IFormattable number && value is not DateTime
            ? number.ToString(null, CultureInfo.InvariantCulture)
            : value?.ToString();

    /// <summary>Coordinates as <c>1.5, 2, 3</c>. With a decimal comma the list could not be read back.</summary>
    internal static string Join(IEnumerable<double> values) =>
        string.Join(", ", values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
}
