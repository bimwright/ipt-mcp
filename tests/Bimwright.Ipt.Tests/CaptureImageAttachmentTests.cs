using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

[Collection("CallLog")]
public sealed class CaptureImageAttachmentTests
{
    private static readonly byte[] TinyPng =
    {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
        0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82,
    };

    private static readonly byte[] TinyJpeg =
    {
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46,
        0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01,
        0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9,
    };

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static CallToolResult JsonResult(JObject payload, bool isError = false) => new()
    {
        IsError = isError,
        Content = new ContentBlock[] { new TextContentBlock { Text = payload.ToString(Formatting.None) } },
    };

    private static JObject ParseFirstText(CallToolResult result)
        => JObject.Parse(result.Content!.OfType<TextContentBlock>().First().Text);

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ipt-capture-attach-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Attaches_png_from_default_path_with_matching_sha256()
    {
        var dir = TempDir();
        try
        {
            var png = Path.Combine(dir, "capture-001.png");
            File.WriteAllBytes(png, TinyPng);
            var result = JsonResult(new JObject
            {
                ["path"] = png,
                ["width"] = 1280,
                ["height"] = 720,
                ["bytes"] = TinyPng.Length,
                ["sha256"] = Sha256Hex(TinyPng),
            });

            CaptureImageAttachment.Attach("inventor_capture_view", result, limit: 1_000_000, includeImage: true);

            Assert.Equal(2, result.Content!.Count);
            var img = Assert.IsType<ImageContentBlock>(result.Content[1]);
            Assert.Equal("image/png", img.MimeType);
            Assert.Equal(TinyPng, img.DecodedData.ToArray());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Attaches_jpeg_from_explicit_output_path_with_uppercase_sha256()
    {
        var dir = TempDir();
        try
        {
            var jpg = Path.Combine(dir, "view.jpg");
            File.WriteAllBytes(jpg, TinyJpeg);
            var result = JsonResult(new JObject
            {
                ["saved"] = true,
                ["output_path"] = jpg,
                ["format"] = "jpg",
                ["width"] = 800,
                ["height"] = 600,
                ["sha256"] = Sha256Hex(TinyJpeg).ToUpperInvariant(),
            });

            CaptureImageAttachment.Attach("inventor_capture_view", result, limit: 1_000_000, includeImage: true);

            Assert.Equal(2, result.Content!.Count);
            var img = Assert.IsType<ImageContentBlock>(result.Content[1]);
            Assert.Equal("image/jpeg", img.MimeType);
            Assert.Equal(TinyJpeg, img.DecodedData.ToArray());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Attaches_png_for_capture_sheet_and_for_v252_addin_without_sha256()
    {
        var dir = TempDir();
        try
        {
            var png = Path.Combine(dir, "sheet-001.png");
            File.WriteAllBytes(png, TinyPng);

            // v2.5.3+ capture_sheet with sha256
            var withSha = JsonResult(new JObject
            {
                ["ok"] = true,
                ["path"] = png,
                ["width"] = 1600,
                ["height"] = 1100,
                ["bytes"] = TinyPng.Length,
                ["sha256"] = Sha256Hex(TinyPng),
            });
            CaptureImageAttachment.Attach("inventor_capture_sheet", withSha, limit: 1_000_000, includeImage: true);
            Assert.Equal(2, withSha.Content!.Count);
            Assert.Equal("image/png", Assert.IsType<ImageContentBlock>(withSha.Content[1]).MimeType);

            // v2.5.2 add-in compatibility: no sha256 field
            var legacyAddin = JsonResult(new JObject
            {
                ["path"] = png,
                ["width"] = 1280,
                ["height"] = 720,
                ["bytes"] = TinyPng.Length,
            });
            CaptureImageAttachment.Attach("inventor_capture_view", legacyAddin, limit: 1_000_000, includeImage: true);
            Assert.Equal(2, legacyAddin.Content!.Count);
            Assert.Equal(TinyPng, Assert.IsType<ImageContentBlock>(legacyAddin.Content[1]).DecodedData.ToArray());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Skips_attachment_when_include_image_is_false_or_legacy_inline_true()
    {
        var dir = TempDir();
        try
        {
            var png = Path.Combine(dir, "capture.png");
            File.WriteAllBytes(png, TinyPng);

            // include_image=false via CallToolRequestParams (boolean and string)
            var cfg = new InventorMcpConfig { MaxResponseBytes = 1_000_000 };
            var falseBool = new CallToolRequestParams
            {
                Name = "inventor_capture_view",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["include_image"] = JsonDocument.Parse("false").RootElement.Clone(),
                },
            };
            var r1 = JsonResult(new JObject { ["path"] = png, ["sha256"] = Sha256Hex(TinyPng) });
            CaptureImageAttachment.Attach(falseBool, r1, cfg);
            Assert.Single(r1.Content!);
            Assert.Null(ParseFirstText(r1)["image"]);

            var falseStr = new CallToolRequestParams
            {
                Name = "inventor_capture_view",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["include_image"] = JsonDocument.Parse("\"false\"").RootElement.Clone(),
                },
            };
            var r2 = JsonResult(new JObject { ["path"] = png, ["sha256"] = Sha256Hex(TinyPng) });
            CaptureImageAttachment.Attach(falseStr, r2, cfg);
            Assert.Single(r2.Content!);

            // Legacy inline=true payload already contains base64 -> never duplicate
            var r3 = JsonResult(new JObject
            {
                ["mime_type"] = "image/png",
                ["path"] = png,
                ["base64"] = Convert.ToBase64String(TinyPng),
            });
            CaptureImageAttachment.Attach("inventor_capture_view", r3, limit: 1_000_000, includeImage: true);
            Assert.Single(r3.Content!);
            Assert.Null(ParseFirstText(r3)["image"]);

            // Legacy capture_sheet inline=true >256 KiB sets inline_omitted=true -> still skip ImageContentBlock
            var r4 = JsonResult(new JObject
            {
                ["ok"] = true,
                ["path"] = png,
                ["sha256"] = Sha256Hex(TinyPng),
                ["inline_omitted"] = true,
                ["warning"] = "over 256 KiB",
            });
            CaptureImageAttachment.Attach("inventor_capture_sheet", r4, limit: 1_000_000, includeImage: true);
            Assert.Single(r4.Content!);
            Assert.Null(ParseFirstText(r4)["image"]);

            // Request with inline=true also suppresses ImageContentBlock directly
            var inlineReq = new CallToolRequestParams
            {
                Name = "inventor_capture_sheet",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["inline"] = JsonDocument.Parse("true").RootElement.Clone(),
                },
            };
            var r5 = JsonResult(new JObject { ["ok"] = true, ["path"] = png, ["sha256"] = Sha256Hex(TinyPng) });
            CaptureImageAttachment.Attach(inlineReq, r5, cfg);
            Assert.Single(r5.Content!);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Skips_multi_shot_captures_and_bmp_with_informative_image_note()
    {
        var dir = TempDir();
        try
        {
            var png = Path.Combine(dir, "shot1.png");
            File.WriteAllBytes(png, TinyPng);
            var shotsResult = JsonResult(new JObject
            {
                ["captures"] = new JArray { new JObject { ["path"] = png, ["orientation"] = "front" } },
                ["count"] = 1,
            });
            CaptureImageAttachment.Attach("inventor_capture_view", shotsResult, limit: 1_000_000, includeImage: true);
            Assert.Single(shotsResult.Content!);
            Assert.Contains("multi-shot", (string?)ParseFirstText(shotsResult)["image"]);

            var bmp = Path.Combine(dir, "view.bmp");
            File.WriteAllBytes(bmp, new byte[] { 0x42, 0x4D, 0x00, 0x00 });
            var bmpResult = JsonResult(new JObject { ["saved"] = true, ["output_path"] = bmp });
            CaptureImageAttachment.Attach("inventor_capture_view", bmpResult, limit: 1_000_000, includeImage: true);
            Assert.Single(bmpResult.Content!);
            Assert.Contains(".bmp", (string?)ParseFirstText(bmpResult)["image"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Refuses_attachment_on_sha256_mismatch()
    {
        var dir = TempDir();
        try
        {
            var png = Path.Combine(dir, "tampered.png");
            File.WriteAllBytes(png, TinyPng);
            var wrongSha = new string('0', 64);
            var result = JsonResult(new JObject
            {
                ["path"] = png,
                ["sha256"] = wrongSha,
            });

            CaptureImageAttachment.Attach("inventor_capture_view", result, limit: 1_000_000, includeImage: true);

            Assert.Single(result.Content!);
            Assert.Contains("checksum mismatch", (string?)ParseFirstText(result)["image"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Refuses_attachment_when_image_exceeds_cap_or_file_is_empty_or_missing()
    {
        var dir = TempDir();
        try
        {
            var large = Path.Combine(dir, "large.png");
            var payload = new byte[4096];
            Array.Fill(payload, (byte)0x55);
            File.WriteAllBytes(large, payload);
            var overCap = JsonResult(new JObject { ["path"] = large, ["sha256"] = Sha256Hex(payload) });
            CaptureImageAttachment.Attach("inventor_capture_view", overCap, limit: 1024, includeImage: true);
            Assert.Single(overCap.Content!);
            Assert.Contains("exceeds the response cap", (string?)ParseFirstText(overCap)["image"]);

            var empty = Path.Combine(dir, "empty.png");
            File.WriteAllBytes(empty, Array.Empty<byte>());
            var emptyResult = JsonResult(new JObject { ["path"] = empty });
            CaptureImageAttachment.Attach("inventor_capture_view", emptyResult, limit: 1_000_000, includeImage: true);
            Assert.Single(emptyResult.Content!);
            Assert.Contains("empty", (string?)ParseFirstText(emptyResult)["image"]);

            var missing = Path.Combine(dir, "missing.png");
            var missingResult = JsonResult(new JObject { ["path"] = missing });
            CaptureImageAttachment.Attach("inventor_capture_view", missingResult, limit: 1_000_000, includeImage: true);
            Assert.Single(missingResult.Content!);
            Assert.Contains("could not be read", (string?)ParseFirstText(missingResult)["image"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Refuses_attachment_for_blocked_root_or_directory_junction()
    {
        var outside = JsonResult(new JObject { ["path"] = @"C:\Windows\System32\not-allowed.png" });
        CaptureImageAttachment.Attach("inventor_capture_view", outside, limit: 1_000_000, includeImage: true);
        Assert.Single(outside.Content!);
        Assert.Contains("outside allowed capture folders", (string?)ParseFirstText(outside)["image"]);

        if (!OperatingSystem.IsWindows()) return;

        var dir = TempDir();
        var junction = Path.Combine(dir, "link");
        try
        {
            var realTarget = Path.Combine(dir, "real");
            Directory.CreateDirectory(realTarget);
            var realPng = Path.Combine(realTarget, "cap.png");
            File.WriteAllBytes(realPng, TinyPng);

            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{realTarget}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using (var proc = Process.Start(psi)!)
            {
                proc.WaitForExit(5000);
                Assert.Equal(0, proc.ExitCode);
            }

            var viaLink = JsonResult(new JObject
            {
                ["path"] = Path.Combine(junction, "cap.png"),
                ["sha256"] = Sha256Hex(TinyPng),
            });
            CaptureImageAttachment.Attach("inventor_capture_view", viaLink, limit: 1_000_000, includeImage: true);
            Assert.Single(viaLink.Content!);
            Assert.Contains("outside allowed capture folders or uses a link", (string?)ParseFirstText(viaLink)["image"]);
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction, recursive: false);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Ignores_error_results_and_other_tools()
    {
        var dir = TempDir();
        try
        {
            var png = Path.Combine(dir, "c.png");
            File.WriteAllBytes(png, TinyPng);

            var err = JsonResult(new JObject { ["path"] = png }, isError: true);
            CaptureImageAttachment.Attach("inventor_capture_view", err, limit: 1_000_000, includeImage: true);
            Assert.Single(err.Content!);

            var okFalse = JsonResult(new JObject { ["ok"] = false, ["path"] = png }, isError: false);
            CaptureImageAttachment.Attach("inventor_capture_sheet", okFalse, limit: 1_000_000, includeImage: true);
            Assert.Single(okFalse.Content!);

            var other = JsonResult(new JObject { ["path"] = png });
            CaptureImageAttachment.Attach("inventor_get_document_info", other, limit: 1_000_000, includeImage: true);
            Assert.Single(other.Content!);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task End_to_end_mcp_call_attaches_image_without_forwarding_include_image_on_wire()
    {
        var root = TempDir();
        var pipeName = "ipt-capture-e2e-" + Guid.NewGuid().ToString("N");
        var pngPath = Path.Combine(root, "sheet-e2e.png");
        File.WriteAllBytes(pngPath, TinyPng);
        var pngSha = Sha256Hex(TinyPng);
        var capturedWireParams = new List<(string Command, JObject Params)>();

        using var pipeServer = new PipeTransportServer(pipeName, "e2e-token");
        pipeServer.Start((line, tcs) =>
        {
            var req = JObject.Parse(line);
            var id = req.Value<string>("id") ?? Guid.NewGuid().ToString();
            var cmd = req.Value<string>("command") ?? "";
            var p = req["params"] as JObject ?? new JObject();
            capturedWireParams.Add((cmd, (JObject)p.DeepClone()));

            JObject data = cmd switch
            {
                "document_target" => new JObject
                {
                    ["document_id"] = "doc-e2e-1",
                    ["document_title"] = "D.idw",
                },
                "health" => new JObject
                {
                    ["ok"] = true,
                    ["inventor_year"] = 2027,
                    ["capabilities"] = new JArray(DocumentTargetFixture.Capabilities),
                },
                "capture_sheet" => new JObject
                {
                    ["ok"] = true,
                    ["path"] = pngPath,
                    ["width"] = 1600,
                    ["height"] = 1100,
                    ["bytes"] = TinyPng.Length,
                    ["sha256"] = pngSha,
                },
                "capture_view" => new JObject
                {
                    ["path"] = pngPath,
                    ["width"] = 1280,
                    ["height"] = 720,
                    ["bytes"] = TinyPng.Length,
                    ["sha256"] = pngSha,
                },
                _ => new JObject { ["ok"] = true },
            };

            var resp = new JObject
            {
                ["id"] = id,
                ["ok"] = true,
                ["data"] = data,
            };
            tcs.TrySetResult(resp.ToString(Formatting.None));
        });

        File.WriteAllText(Path.Combine(root, "target.json"), JsonConvert.SerializeObject(new TargetDescriptor
        {
            TargetId = "inventor-2027-" + Environment.ProcessId,
            ProcessId = Environment.ProcessId,
            InventorYear = 2027,
            HostApp = "Inventor",
            Transport = "pipe",
            PipeName = pipeName,
            AuthToken = "e2e-token",
            Capabilities = DocumentTargetFixture.Capabilities,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        }));

        var c2s = new Pipe();
        var s2c = new Pipe();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var cfg = new InventorMcpConfig
        {
            DescriptorDirectory = root,
            BakeDirectory = Path.Combine(root, "baked"),
            EnableSendCode = true,
            EnableToolBaker = true,
            EnableCallLog = false,
            TimeoutMs = 5000,
            MaxResponseBytes = 2_000_000,
        };
        var pluginClient = new PluginClient(cfg);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(cfg);
        builder.Services.AddSingleton<ServerState>();
        builder.Services.AddSingleton(pluginClient);
        builder.Services.AddSingleton(_ => new CodeModuleStore(Path.Combine(root, "modules")));

        var mcp = builder.Services
            .AddMcpServer()
            .WithStreamServerTransport(c2s.Reader.AsStream(), s2c.Writer.AsStream());
        mcp = Program.RegisterCallToolFilter(mcp, cfg);
        Program.RegisterToolsets(mcp, Program.ResolveToolTypesForRegistration(cfg), readOnly: false, pluginClient.GatewayIdentity);

        using var host = builder.Build();
        await host.StartAsync(deadline.Token);

        try
        {
            using var writer = new StreamWriter(c2s.Writer.AsStream(), new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(s2c.Reader.AsStream(), Encoding.UTF8, leaveOpen: true);

            async Task<JObject> CallRawAsync(int id, string json)
            {
                await writer.WriteLineAsync(json);
                while (true)
                {
                    var line = await reader.ReadLineAsync().WaitAsync(deadline.Token);
                    Assert.NotNull(line);
                    var msg = JObject.Parse(line!);
                    if (msg["id"]?.Type == JTokenType.Integer && msg.Value<int>("id") == id)
                        return msg;
                }
            }

            await CallRawAsync(1, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"capture-e2e","version":"1.0"}}}""");
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");

            // Confirm target for writes
            var switched = await CallRawAsync(2, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"inventor_switch_target\",\"arguments\":{\"target\":\"pid:" + Environment.ProcessId + "\",\"verify\":true}}}");
            Assert.NotEqual(true, switched["result"]?["isError"]?.Value<bool?>());

            // 1) inventor_capture_sheet with include_image=true -> attaches ImageContentBlock AND does NOT send include_image on wire
            var sheetCall = await CallRawAsync(3, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"inventor_capture_sheet","arguments":{"document":"D.idw","sheet":"Sheet:1","include_image":true}}}""");
            var sheetResult = (JObject)sheetCall["result"]!;
            Assert.NotEqual(true, sheetResult["isError"]?.Value<bool?>());
            var sheetContent = (JArray)sheetResult["content"]!;
            Assert.Equal(2, sheetContent.Count);
            Assert.Equal("text", (string?)sheetContent[0]["type"]);
            Assert.Equal("image", (string?)sheetContent[1]["type"]);
            Assert.Equal("image/png", (string?)sheetContent[1]["mimeType"]);
            Assert.Equal(Convert.ToBase64String(TinyPng), (string?)sheetContent[1]["data"]);

            var sheetWire = capturedWireParams.Single(x => x.Command == "capture_sheet");
            Assert.Null(sheetWire.Params["include_image"]);

            // 2) inventor_capture_view with include_image=false -> file-only text block AND does NOT send include_image on wire
            var viewCall = await CallRawAsync(4, """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"inventor_capture_view","arguments":{"include_image":false}}}""");
            var viewResult = (JObject)viewCall["result"]!;
            Assert.NotEqual(true, viewResult["isError"]?.Value<bool?>());
            var viewContent = (JArray)viewResult["content"]!;
            Assert.Single(viewContent);
            Assert.Equal("text", (string?)viewContent[0]["type"]);

            var viewWire = capturedWireParams.Single(x => x.Command == "capture_view");
            Assert.Null(viewWire.Params["include_image"]);
        }
        finally
        {
            c2s.Writer.Complete();
            s2c.Reader.Complete();
            await host.StopAsync(TimeSpan.FromSeconds(5));
            pipeServer.Stop();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
