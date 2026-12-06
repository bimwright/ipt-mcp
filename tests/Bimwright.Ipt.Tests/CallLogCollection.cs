namespace Bimwright.Ipt.Tests;

/// <summary>
/// The call journals are process-wide statics: <c>ServerLogger.Configure</c> and
/// <c>McpLogger.LocalAppDataOverride</c> redirect every writer in the process. Tests that point a journal
/// at their own file and read it back join this collection, and it runs with no other collection in
/// parallel, because PluginClient and the meta tools also log while other test classes run (a stray
/// line from a parallel test broke <c>JObject.Parse</c> of a one-record journal on CI).
/// </summary>
[CollectionDefinition("CallLog", DisableParallelization = true)]
public sealed class CallLogCollection
{
}
