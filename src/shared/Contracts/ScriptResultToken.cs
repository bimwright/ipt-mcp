using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace Bimwright.Ipt.Shared.Contracts;

/// <summary>
/// Converts a <c>send_code</c> script's return value (Roslyn <c>ScriptState.ReturnValue</c>)
/// into a JSON-safe token for <c>data.result</c> (spec F2-a). API-agnostic so the server/test
/// assemblies compile it; <c>SendCodeHandler</c> is the only caller. Serialization and JToken
/// graphs are bounded by <see cref="MaxNodes"/> and <see cref="MaxDepth"/> and refuse nested
/// Inventor API objects before traversal.
/// </summary>
internal static class ScriptResultToken
{
    internal const string ApiObjectError =
        "return a DTO (anonymous object / primitives / arrays), not an Inventor API object";

    internal const string NodeLimitError =
        "return value exceeded the maximum JSON node limit (100,000 nodes); filter, aggregate, or project fewer items before returning";

    internal const string DepthLimitError =
        "return value exceeded the maximum JSON nesting depth (64); flatten or summarize the object graph before returning";

    internal const int MaxDepth = 64;
    internal const int MaxNodes = 100_000;

    private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings
    {
        ContractResolver = new RefuseApiTypes(),
        ReferenceLoopHandling = ReferenceLoopHandling.Error,
        MaxDepth = MaxDepth,
    });

    /// <summary>
    /// Returns the token to store under <c>data.result</c>, or null when <paramref name="value"/>
    /// is null. On failure <paramref name="error"/> carries the agent-facing message and the
    /// handler should mark <c>data.ok = false</c>.
    /// </summary>
    internal static JToken? ToResultToken(object? value, out string? error)
    {
        error = null;
        switch (value)
        {
            case null:
                return null;
            case JToken token:
                if (!CheckJTokenLimits(token, MaxNodes, MaxDepth, out error))
                    return null;
                return token;
        }

        if (IsApiObject(value))
        {
            error = ApiObjectError;
            return null;
        }

        try
        {
            using (var writer = new BoundedJTokenWriter(MaxNodes, MaxDepth))
            {
                Serializer.Serialize(writer, value);
                return writer.Token;
            }
        }
        catch (Exception ex) when (HasInner<ApiTypeException>(ex))
        {
            error = ApiObjectError;
            return null;
        }
        catch (Exception ex) when (HasInner<DepthLimitExceededException>(ex))
        {
            error = DepthLimitError;
            return null;
        }
        catch (Exception ex) when (HasInner<NodeLimitExceededException>(ex))
        {
            error = NodeLimitError;
            return null;
        }
        catch (Exception ex)
        {
            error = $"return value is not JSON-serializable ({ex.GetType().Name}); {ApiObjectError}";
            return null;
        }
    }

    internal static bool IsApiObject(object value) => IsApiType(value.GetType());

    internal static bool IsApiType(Type t)
    {
        if (t.IsEnum) return false;
        // Type.IsCOMObject covers RCWs on every plugin TFM (Marshal.IsComObject is obsolete on
        // net8+); the namespace check also catches non-RCW Inventor interop wrapper types.
        return t.IsCOMObject ||
               (t.Namespace?.StartsWith("Inventor", StringComparison.Ordinal) ?? false);
    }

    private static bool CheckJTokenLimits(JToken root, int maxNodes, int maxDepth, out string? error)
    {
        error = null;
        var count = 0;
        var stack = new Stack<(JToken Token, int Depth)>();
        var rootDepth = IsNestingContainer(root) ? 1 : 0;
        if (rootDepth > maxDepth)
        {
            error = DepthLimitError;
            return false;
        }
        stack.Push((root, rootDepth));
        while (stack.Count > 0)
        {
            var (current, depth) = stack.Pop();
            count++;
            if (count > maxNodes)
            {
                error = NodeLimitError;
                return false;
            }
            if (current is JContainer container)
            {
                for (var child = container.First; child != null; child = child.Next)
                {
                    var childDepth = IsNestingContainer(child) ? depth + 1 : depth;
                    if (childDepth > maxDepth)
                    {
                        error = DepthLimitError;
                        return false;
                    }
                    stack.Push((child, childDepth));
                }
            }
        }
        return true;
    }

    private static bool IsNestingContainer(JToken token)
        => token is JObject || token is JArray || token is JConstructor;

    private static bool HasInner<T>(Exception? ex) where T : Exception
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is T) return true;
        return false;
    }

    private sealed class ApiTypeException : JsonSerializationException
    {
        public ApiTypeException(Type t) : base("Inventor API type " + t.FullName) { }
    }

    private sealed class NodeLimitExceededException : JsonSerializationException
    {
        public NodeLimitExceededException(int maxNodes) : base($"JSON node limit exceeded ({maxNodes}).") { }
    }

    private sealed class DepthLimitExceededException : JsonSerializationException
    {
        public DepthLimitExceededException(int maxDepth) : base($"JSON nesting depth exceeded ({maxDepth}).") { }
    }

    private sealed class RefuseApiTypes : DefaultContractResolver
    {
        protected override JsonContract CreateContract(Type objectType)
        {
            if (IsApiType(objectType)) throw new ApiTypeException(objectType);
            return base.CreateContract(objectType);
        }
    }

    private sealed class BoundedJTokenWriter : JTokenWriter
    {
        private readonly int _maxNodes;
        private readonly int _maxDepth;
        private int _nodes;
        private int _depth;

        public BoundedJTokenWriter(int maxNodes, int maxDepth)
        {
            _maxNodes = maxNodes;
            _maxDepth = maxDepth;
        }

        private void CountNode()
        {
            _nodes++;
            if (_nodes > _maxNodes)
                throw new NodeLimitExceededException(_maxNodes);
        }

        private void EnterContainer()
        {
            _depth++;
            if (_depth > _maxDepth)
                throw new DepthLimitExceededException(_maxDepth);
            CountNode();
        }

        private void LeaveContainer()
        {
            if (_depth > 0) _depth--;
        }

        public override void WriteStartObject() { EnterContainer(); base.WriteStartObject(); }
        public override void WriteEndObject() { LeaveContainer(); base.WriteEndObject(); }
        public override void WriteStartArray() { EnterContainer(); base.WriteStartArray(); }
        public override void WriteEndArray() { LeaveContainer(); base.WriteEndArray(); }
        public override void WriteStartConstructor(string name) { EnterContainer(); base.WriteStartConstructor(name); }
        public override void WriteEndConstructor() { LeaveContainer(); base.WriteEndConstructor(); }
        public override void WritePropertyName(string name) { CountNode(); base.WritePropertyName(name); }
        public override void WriteNull() { CountNode(); base.WriteNull(); }
        public override void WriteUndefined() { CountNode(); base.WriteUndefined(); }
        public override void WriteRaw(string? json) { CountNode(); base.WriteRaw(json); }
        public override void WriteValue(string? value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(int value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(uint value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(long value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(ulong value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(float value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(double value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(bool value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(short value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(ushort value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(char value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(byte value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(sbyte value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(decimal value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(DateTime value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(DateTimeOffset value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(byte[]? value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(TimeSpan value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(Guid value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(Uri? value) { CountNode(); base.WriteValue(value); }
    }
}
