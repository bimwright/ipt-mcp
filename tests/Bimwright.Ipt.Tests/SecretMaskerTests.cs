using System;
using System.IO;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Security;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Ipt.Tests;

[Collection("CallLog")]
public sealed class SecretMaskerTests : IDisposable
{
    private readonly bool _previousMaskLongTokens = SecretMasker.MaskLongTokens;

    public SecretMaskerTests()
    {
        SecretMasker.MaskLongTokens = false;
    }

    public void Dispose()
    {
        SecretMasker.MaskLongTokens = _previousMaskLongTokens;
    }

    [Theory]
    [InlineData("PRIVATE KEY")]
    [InlineData("RSA PRIVATE KEY")]
    [InlineData("EC PRIVATE KEY")]
    [InlineData("OPENSSH PRIVATE KEY")]
    [InlineData("ENCRYPTED PRIVATE KEY")]
    public void Mask_and_MaskStructured_and_BakeRedactor_mask_entire_multiline_pem_block(string label)
    {
        var input =
            $"prefix\n-----BEGIN {label}-----\n" +
            "MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQC7synthetic1\n" +
            "SecondBase64BodyLineOfPrivateKeyData+/==\n" +
            $"-----END {label}-----\nsuffix";

        Assert.Equal("prefix\n***\nsuffix", SecretMasker.Mask(input));
        Assert.Equal("prefix\n[REDACTED]\nsuffix", SecretMasker.MaskStructured(input));

        var baked = BakeRedactor.RedactForBake(input);
        Assert.DoesNotContain("MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQC7synthetic1", baked);
        Assert.DoesNotContain("SecondBase64BodyLineOfPrivateKeyData", baked);
        Assert.Contains("<secret>", baked);
    }

    [Fact]
    public void Mask_masks_escaped_json_and_truncated_pem_and_unquoted_passwords()
    {
        var jsonPem = JsonConvert.SerializeObject(new
        {
            key = "-----BEGIN RSA PRIVATE KEY-----\nMIIEpAIBAAKCAQEA0Z3VS5synthetic\n-----END RSA PRIVATE KEY-----",
            ok = true
        });
        var maskedJson = SecretMasker.Mask(jsonPem);
        Assert.DoesNotContain("MIIEpAIBAAKCAQEA0Z3VS5synthetic", maskedJson);
        var parsed = JObject.Parse(maskedJson);
        Assert.Equal("***", parsed.Value<string>("key"));
        Assert.True(parsed.Value<bool>("ok"));

        var truncated =
            "Error reading key:\n-----BEGIN RSA PRIVATE KEY-----\n" +
            "Proc-Type: 4,ENCRYPTED\n" +
            "MIIEpAIBAAKCAQEA0Z3VS5syntheticLine1\n" +
            "SecondSyntheticBase64Line+/==\n" +
            "Next normal diagnostic line";
        var maskedTruncated = SecretMasker.Mask(truncated);
        Assert.DoesNotContain("MIIEpAIBAAKCAQEA0Z3VS5syntheticLine1", maskedTruncated);
        Assert.DoesNotContain("SecondSyntheticBase64Line", maskedTruncated);
        Assert.Contains("Error reading key:\n***\nNext normal diagnostic line", maskedTruncated);

        Assert.Equal("{\\\"password\\\":\\\"***\\\"}", SecretMasker.Mask("{\\\"password\\\":\\\"abc123def456\\\"}"));
        Assert.Equal("password=***", SecretMasker.Mask("password=synthetic-pass-123"));
        Assert.Equal("password: ***", SecretMasker.Mask("password: synthetic-pass-123"));
        Assert.Equal("https://example.test/v1?password=***&format=json",
            SecretMasker.Mask("https://example.test/v1?password=synthetic123&format=json"));
        Assert.Equal("var password = GetPassword();", SecretMasker.Mask("var password = GetPassword();"));
        Assert.Equal("if (password == expected) return;", SecretMasker.Mask("if (password == expected) return;"));
    }

    [Fact]
    public void McpFeatureLogging_sanitizes_paths_and_pem_and_passwords_while_keeping_task_id()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ipt-feature-redact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var logPath = Path.Combine(dir, McpFeatureLogging.LogFileName);
        var prevOverride = McpFeatureLogging.LogPathOverride;
        try
        {
            McpFeatureLogging.LogPathOverride = logPath;
            const string taskId = "0123456789abcdef0123456789abcdef";
            McpFeatureLogging.Write(
                "Tasks",
                @"task=" + taskId + @" path=C:\Users\alice\Parts\Valve.ipt /Users/alice/id_rsa password=topsecret" +
                "\n-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFsynthetic\n-----END PRIVATE KEY-----");

            var log = File.ReadAllText(logPath);
            Assert.Contains("task=" + taskId, log);
            Assert.DoesNotContain(@"C:\Users\alice", log);
            Assert.DoesNotContain("/Users/alice", log);
            Assert.DoesNotContain("Valve.ipt", log);
            Assert.DoesNotContain("topsecret", log);
            Assert.DoesNotContain("MIIEvQIBADANBgkqhkiG9w0BAQEFsynthetic", log);
        }
        finally
        {
            McpFeatureLogging.LogPathOverride = prevOverride;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
