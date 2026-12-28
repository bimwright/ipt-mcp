using System;
using System.Text;
using Bimwright.Ipt.Shared.Localization;

namespace Bimwright.Ipt.Shared.Views.Toast;

public sealed record StatusInfo(
    string TargetId,
    int InventorYear,
    string Transport,
    string? PipeName,
    int Port,
    bool SendCodeEnabled,
    bool ReadOnly,
    ToastSettings Toast,
    bool ToastOnNow,
    string ConfigPath);

/// <summary>Copy for the ribbon Status dialog. Host-free so it is unit-tested.</summary>
public static class StatusText
{
    public static string Build(StatusInfo s)
    {
        var sb = new StringBuilder();
        var fromEnv = s.Toast.EnableSource.StartsWith("env", StringComparison.Ordinal);
        var source = fromEnv ? L.T("status.source.env", ("name", ToastConfigStore.EnableEnv))
            : L.TOr("status.source." + s.Toast.EnableSource, s.Toast.EnableSource);
        sb.AppendLine(L.T("status.target", ("target", s.TargetId), ("year", s.InventorYear)));
        sb.AppendLine(string.Equals(s.Transport, "pipe", StringComparison.OrdinalIgnoreCase)
            ? L.T("status.transport.pipe", ("pipe", s.PipeName ?? ""))
            : L.T("status.transport.tcp", ("port", s.Port)));
        sb.AppendLine(L.T("status.sendCode", ("state", OnOff(s.SendCodeEnabled))));
        sb.AppendLine(L.T("status.readOnly", ("state", OnOff(s.ReadOnly))));
        sb.AppendLine();
        sb.AppendLine(L.T("status.toasts", ("state", OnOff(s.ToastOnNow)), ("source", source)));
        if (fromEnv)
            sb.AppendLine("  " + L.T("status.envOverride", ("name", ToastConfigStore.EnableEnv)));
        sb.AppendLine(L.T("status.configFile", ("path", s.ConfigPath)));
        sb.AppendLine();
        sb.AppendLine(L.T("status.privacy"));
        sb.AppendLine("  " + L.T("status.privacy.toasts"));
        sb.Append("  " + L.T("status.privacy.journal"));
        return sb.ToString();
    }

    private static string OnOff(bool v) => L.T(v ? "status.on" : "status.off");
}
