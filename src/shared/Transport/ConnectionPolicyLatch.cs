using System;
using System.Collections.Generic;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Transport;

/// <summary>
/// Monotonic per-connection runtime policy latch. Once an authenticated frame on a connection
/// tightens <c>read_only</c> (true), <c>enable_send_code</c> (false), or <c>enable_toolbaker</c>
/// (false), every subsequent frame on that connection inherits the tightened policy and cannot
/// relax it back. Host startup options remain an upper bound that envelopes can never loosen.
/// </summary>
public sealed class ConnectionPolicyLatch
{
    private bool _readOnly;
    private bool _sendCodeDisabled;
    private bool _toolBakerDisabled;

    public bool ReadOnly => _readOnly;
    public bool EnableSendCode => !_sendCodeDisabled;
    public bool EnableToolBaker => !_toolBakerDisabled;

    /// <summary>
    /// Updates the latch from a parsed wire request object (loaded with <see cref="WireJson"/>
    /// so date strings stay verbatim) and stamps any latched restrictions onto the frame whenever
    /// it omits, relaxes, or duplicates policy keys with differing casing.
    /// </summary>
    public string LatchLine(string rawLine, JObject request)
    {
        var (readOnlyCount, anyReadOnlyTrue, exactReadOnlyTrue) = InspectFlag(request, "read_only", targetValue: true);
        var (sendCodeCount, anySendCodeFalse, exactSendCodeFalse) = InspectFlag(request, "enable_send_code", targetValue: false);
        var (toolBakerCount, anyToolBakerFalse, exactToolBakerFalse) = InspectFlag(request, "enable_toolbaker", targetValue: false);

        if (anyReadOnlyTrue) _readOnly = true;
        if (anySendCodeFalse) _sendCodeDisabled = true;
        if (anyToolBakerFalse) _toolBakerDisabled = true;

        var changed = false;
        if (_readOnly && (!exactReadOnlyTrue || readOnlyCount > 1))
        {
            ReplaceCaseInsensitive(request, "read_only", true);
            changed = true;
        }
        if (_sendCodeDisabled && (!exactSendCodeFalse || sendCodeCount > 1))
        {
            ReplaceCaseInsensitive(request, "enable_send_code", false);
            changed = true;
        }
        if (_toolBakerDisabled && (!exactToolBakerFalse || toolBakerCount > 1))
        {
            ReplaceCaseInsensitive(request, "enable_toolbaker", false);
            changed = true;
        }
        return changed ? request.ToString(Formatting.None) : rawLine;
    }

    /// <summary>Combines host startup policy with a (latched) envelope: envelopes can only tighten host defaults.</summary>
    public static (bool ReadOnly, bool EnableSendCode, bool EnableToolBaker) ResolveEffective(
        bool hostReadOnly, bool hostEnableSendCode, bool hostEnableToolBaker,
        InventorCommandEnvelope env)
        => (hostReadOnly || env.ReadOnly,
            hostEnableSendCode && (env.EnableSendCode ?? true),
            hostEnableToolBaker && (env.EnableToolBaker ?? true));

    private static (int Count, bool AnyMatch, bool ExactCanonicalMatch) InspectFlag(
        JObject request, string canonicalName, bool targetValue)
    {
        var count = 0;
        var anyMatch = false;
        var exactMatch = false;
        foreach (var prop in request.Properties())
        {
            if (!string.Equals(prop.Name, canonicalName, StringComparison.OrdinalIgnoreCase))
                continue;
            count++;
            var value = ReadNullableBool(prop.Value);
            if (value == targetValue)
            {
                anyMatch = true;
                if (string.Equals(prop.Name, canonicalName, StringComparison.Ordinal) &&
                    prop.Value.Type == JTokenType.Boolean)
                {
                    exactMatch = true;
                }
            }
        }
        return (count, anyMatch, exactMatch);
    }

    private static void ReplaceCaseInsensitive(JObject request, string canonicalName, bool value)
    {
        List<JProperty>? matching = null;
        foreach (var prop in request.Properties())
        {
            if (string.Equals(prop.Name, canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                matching ??= new List<JProperty>();
                matching.Add(prop);
            }
        }
        if (matching != null)
        {
            foreach (var prop in matching)
                prop.Remove();
        }
        request[canonicalName] = value;
    }

    private static bool? ReadNullableBool(JToken? token)
    {
        if (token == null || token.Type == JTokenType.Null) return null;
        if (token.Type == JTokenType.Boolean) return token.Value<bool>();
        if (token.Type == JTokenType.String && bool.TryParse(token.Value<string>(), out var parsed)) return parsed;
        if (token.Type == JTokenType.Integer) return token.Value<long>() != 0;
        return null;
    }
}
