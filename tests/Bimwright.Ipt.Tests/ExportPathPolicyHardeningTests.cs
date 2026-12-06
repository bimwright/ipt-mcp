using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers.Export;
using Bimwright.Ipt.Shared.Handlers.IPart;
using Bimwright.Ipt.Shared.Handlers.Parameters;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Security;

namespace Bimwright.Ipt.Tests;

// Reads/mutates BIMWRIGHT_INVENTOR_EXPORT_ROOT alongside CaptureImagePolicyTests.
[Collection("Process-wide privacy state")]
public sealed class ExportPathPolicyHardeningTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "ipt-path-hardening-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _junctions = new();

    public ExportPathPolicyHardeningTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        foreach (var junction in _junctions)
        {
            try { Directory.Delete(junction, recursive: false); } catch { }
        }
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private string CreateTempJunction(string linkName, string targetDir)
    {
        var linkPath = Path.Combine(_tempRoot, linkName);
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetDir}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        })!;
        proc.WaitForExit(10_000);
        Assert.Equal(0, proc.ExitCode);
        _junctions.Add(linkPath);
        return linkPath;
    }

    // ---- UNC, device paths, ADS, wildcards, control chars, trailing dot/space, DOS names ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\server\share\out.stp")]
    [InlineData("//server/share/out.stp")]
    [InlineData(@"\\?\C:\Users\Public\out.stp")]
    [InlineData(@"\\.\C:\Users\Public\out.stp")]
    [InlineData(@"\\?\UNC\localhost\C$\Temp\out.stp")]
    [InlineData(@"\\.\pipe\something")]
    [InlineData("relative.stp")]
    [InlineData(@"C:relative.stp")]
    [InlineData(@"\root-relative.stp")]
    public void TryRejectPath_RejectsNullRelativeUncAndDevicePaths(string? path)
    {
        Assert.True(ExportPathPolicy.TryRejectPath(path, out var rejection));
        Assert.False(string.IsNullOrWhiteSpace(rejection));
    }

    [Theory]
    [InlineData("out.stp:hidden")]
    [InlineData("bad:stream.stp")]
    [InlineData("out*.stp")]
    [InlineData("out?.stp")]
    [InlineData("out\"q.stp")]
    [InlineData("out<1>.stp")]
    [InlineData("out|pipe.stp")]
    [InlineData("out\0nul.stp")]
    [InlineData("out\nline.stp")]
    [InlineData("out\t.stp")]
    [InlineData("out.stp.")]
    [InlineData("out.stp ")]
    [InlineData("CON.stp")]
    [InlineData("nul.stl")]
    [InlineData("com1.dxf")]
    [InlineData("LPT9.sat")]
    public void TryRejectPath_RejectsAdsWildcardsControlCharsTrailingDotSpaceAndDosNames(string leaf)
    {
        var candidate = Path.Combine(_tempRoot, leaf);
        Assert.True(ExportPathPolicy.TryRejectPath(candidate, out var rejection), $"expected rejection for '{leaf}'");
        Assert.False(string.IsNullOrWhiteSpace(rejection));
    }

    [Fact]
    public void TryRejectPath_RejectsLeadingWhitespaceAndTrailingDotSegment()
    {
        var valid = Path.Combine(_tempRoot, "model.stp");
        Assert.False(ExportPathPolicy.TryRejectPath(valid, out var okErr), okErr);
        Assert.True(ExportPathPolicy.TryRejectPath(" " + valid, out _));
        Assert.True(ExportPathPolicy.TryRejectPath(Path.Combine(_tempRoot, "dir.", "model.stp"), out _));
        Assert.True(ExportPathPolicy.TryRejectPath(Path.Combine(_tempRoot, "dir ", "model.stp"), out _));
    }

    [Theory]
    [InlineData("CON", true)]
    [InlineData("con", true)]
    [InlineData("PRN", true)]
    [InlineData("AUX", true)]
    [InlineData("NUL", true)]
    [InlineData("COM1", true)]
    [InlineData("com9", true)]
    [InlineData("LPT1", true)]
    [InlineData("lpt9", true)]
    [InlineData("CON.stp", true)]
    [InlineData("COM1.part", true)]
    [InlineData("console", false)]
    [InlineData("config", false)]
    [InlineData("COM10", false)]
    [InlineData("LPT0", false)]
    [InlineData("bracket", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDosReservedName_ClassifiesWindowsDeviceNames(string? name, bool expected)
        => Assert.Equal(expected, ExportPathPolicy.IsDosReservedName(name));

    // ---- Cloud placeholder reparse tags ----

    [Theory]
    [InlineData(0x9000001Au, true)]  // IO_REPARSE_TAG_CLOUD
    [InlineData(0x9000101Au, true)]  // IO_REPARSE_TAG_CLOUD_1
    [InlineData(0x9000501Au, true)]  // IO_REPARSE_TAG_CLOUD_5
    [InlineData(0x9000F01Au, true)]  // IO_REPARSE_TAG_CLOUD_F
    [InlineData(0xA000000Cu, false)] // IO_REPARSE_TAG_SYMLINK
    [InlineData(0xA0000003u, false)] // IO_REPARSE_TAG_MOUNT_POINT (junction)
    [InlineData(0x80000018u, false)] // IO_REPARSE_TAG_WCI
    [InlineData(0x90001018u, false)] // IO_REPARSE_TAG_WCI_1
    [InlineData(0x9000001Cu, false)] // IO_REPARSE_TAG_PROJFS
    [InlineData(0x00000000u, false)]
    public void IsCloudPlaceholderReparseTag_ExemptsOnlyCloudTags(uint tag, bool expected)
        => Assert.Equal(expected, ExportPathPolicy.IsCloudPlaceholderReparseTag(tag));

    // ---- Loopback admin share normalization ----

    [Theory]
    [InlineData(@"\\?\UNC\localhost\C$\Windows\evil.stp", @"C:\Windows\evil.stp")]
    [InlineData(@"\\?\UNC\127.0.0.1\d$\work\part.ipt", @"D:\work\part.ipt")]
    [InlineData(@"\\?\UNC\localhost\c$", @"C:\")]
    [InlineData(@"\\?\C:\Users\me\out.stp", @"C:\Users\me\out.stp")]
    [InlineData(@"\\?\UNC\fileserver\cad\part.ipt", @"\\fileserver\cad\part.ipt")]
    public void NormalizeFinalPathPrefix_NormalizesLoopbackAdminSharesAndExtendedPrefix(string input, string expected)
        => Assert.Equal(expected, ExportPathPolicy.NormalizeFinalPathPrefix(input));

    // ---- Real directory junctions (active & dangling) and symlinks ----

    [Fact]
    public void JunctionAndDanglingJunction_AreRejectedAcrossWriteReadSaveAndCheckpointApis()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return;

        var targetDir = Path.Combine(_tempRoot, "real-target");
        Directory.CreateDirectory(targetDir);
        var junctionDir = CreateTempJunction("link-dir", targetDir);

        var viaJunctionFile = Path.Combine(junctionDir, "part.stp");
        var viaJunctionIpt = Path.Combine(junctionDir, "part.ipt");
        var viaJunctionXlsx = Path.Combine(junctionDir, "params.xlsx");

        // Active junction
        Assert.True(ExportPathPolicy.TryRejectPath(viaJunctionFile, out _));
        Assert.NotNull(ExportPathPolicy.ValidateWriteFolderPath(junctionDir, "out_dir", requireExists: false));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(viaJunctionIpt, "path", new[] { ".ipt" }));
        Assert.NotNull(ExportPathPolicy.ValidateNotBlockedWriteTarget(viaJunctionIpt, "path"));
        Assert.NotNull(ExportPathPolicy.ValidateNoAdsOrReparsePoint(viaJunctionIpt, "path"));
        Assert.True(ExportPathPolicy.IsNonCloudReparsePoint(junctionDir));
        Assert.False(ExportPathPolicy.IsNonCloudReparsePoint(targetDir));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", DocumentSavePolicy.CheckSaveAsPath(
            viaJunctionIpt, new[] { ".ipt" }, _ => false, _ => true, _ => false));
        Assert.Throws<ArgumentException>(() => ExcelParameterSource.NormalizePath(viaJunctionXlsx));
        Assert.Throws<ArgumentException>(() => IPartInput.LocalPath(viaJunctionIpt, ".ipt"));
        Assert.NotNull(ExportPathPolicy.ValidateExternalRuleName(Path.Combine(junctionDir, "Rule.iLogicVb")));

        // CheckpointPlanner rejects a junction .checkpoints directory
        var fakePart = Path.Combine(_tempRoot, "Widget.ipt");
        File.WriteAllText(fakePart, "v1");
        var ckptJunction = CreateTempJunction("Widget.checkpoints", targetDir);
        Assert.Throws<InvalidDataException>(() => CheckpointPlanner.Plan(ckptJunction, Array.Empty<CheckpointEntry>(), 5));

        // Dangling junction (target deleted after creation)
        var danglingTarget = Path.Combine(_tempRoot, "ephemeral-target");
        Directory.CreateDirectory(danglingTarget);
        var danglingJunction = CreateTempJunction("dangling-link", danglingTarget);
        Directory.Delete(danglingTarget);

        var viaDangling = Path.Combine(danglingJunction, "nested", "out.stp");
        Assert.True(ExportPathPolicy.TryRejectPath(viaDangling, out _));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(viaDangling, "path"));
        Assert.True(ExportPathPolicy.IsNonCloudReparsePoint(danglingJunction));
    }

    [Fact]
    public void DirectorySymbolicLink_IsRejectedWhenPrivilegeAvailable()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return;

        var targetDir = Path.Combine(_tempRoot, "sym-target");
        Directory.CreateDirectory(targetDir);
        var symPath = Path.Combine(_tempRoot, "sym-link");
        try
        {
            Directory.CreateSymbolicLink(symPath, targetDir);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
        {
            // Non-elevated runner without Developer Mode: junction coverage above exercises the same Win32 walk.
            return;
        }

        _junctions.Add(symPath);
        Assert.True(ExportPathPolicy.TryRejectPath(Path.Combine(symPath, "out.stp"), out _));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(Path.Combine(symPath, "in.ipt"), "path"));
        Assert.True(ExportPathPolicy.IsNonCloudReparsePoint(symPath));
    }

    // ---- Protected write roots & captures exemption ----

    [Fact]
    public void ProtectedWriteRoots_AreStrictlyBlocked()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        var blockedCandidates = new[]
        {
            Path.Combine(localAppData, "Bimwright", "iptmcp.config.json"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "iptmcp.config.json"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "server", "Bimwright.Ipt.Server.dll"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "server", "evil.png"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "baked", "tool.dll"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "modules", "helper.csx"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "reports", "r.json"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "captures", "evil.json"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "captures", "evil.stp"),
            Path.Combine(localAppData, "Bimwright", "ipt-mcp", "captures", "..", "iptmcp.config.json"),
            Path.Combine(startup, "evil.lnk"),
            Path.Combine(appData, "Autodesk", "ApplicationPlugins", "evil.bundle", "PackageContents.xml"),
            Path.Combine(appData, "Autodesk", "Inventor 2027", "Addins", "evil.addin"),
            Path.Combine(appData, "Autodesk", "Inventor Addins", "evil.addin"),
            Path.Combine(commonAppData, "Autodesk", "ApplicationPlugins", "evil.bundle", "x.xml"),
            Path.Combine(userProfile, ".claude", "settings.json"),
            Path.Combine(userProfile, ".cursor", "mcp.json"),
            Path.Combine(userProfile, ".codex", "config.toml"),
            Path.Combine(userProfile, ".gemini", "settings.json"),
            Path.Combine(appData, "Claude", "claude_desktop_config.json"),
            Path.Combine(appData, "Code", "User", "settings.json"),
            Path.Combine(userProfile, ".ssh", "authorized_keys"),
            Path.Combine(windows, "Temp", "evil.stp"),
            Path.Combine(programFiles, "Autodesk", "evil.stp"),
            string.IsNullOrEmpty(programFilesX86) ? "" : Path.Combine(programFilesX86, "evil.stp"),
        };

        foreach (var path in blockedCandidates)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            Assert.True(ExportPathPolicy.TryRejectPath(path, out var rejection), $"expected TryRejectPath to block '{path}'");
            Assert.False(string.IsNullOrWhiteSpace(rejection));
            Assert.NotNull(ExportPathPolicy.ValidateNotBlockedWriteTarget(path, "path"));
        }
    }

    [Theory]
    [InlineData("capture-20261206-120000-001.png")]
    [InlineData("view.jpg")]
    [InlineData("view.jpeg")]
    [InlineData("view.bmp")]
    public void DefaultCapturesDirectory_AllowsRasterCaptureImagesOnly(string fileName)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var captureFile = Path.Combine(localAppData, "Bimwright", "ipt-mcp", "captures", fileName);
        Assert.False(ExportPathPolicy.TryRejectPath(captureFile, out var rejection), rejection);

        // Folder writes (e.g. export_bodies_sat) must still refuse the captures dir under Bimwright.
        var capturesDir = Path.Combine(localAppData, "Bimwright", "ipt-mcp", "captures");
        Assert.NotNull(ExportPathPolicy.ValidateWriteFolderPath(capturesDir, "out_dir", requireExists: false));
    }

    // ---- Extension checks ----

    [Theory]
    [InlineData(@"C:\Temp\part.stp", true)]
    [InlineData(@"C:\Temp\part.STEP", true)]
    [InlineData(@"C:\Temp\part.stl", false)]
    [InlineData(@"C:\Temp\part", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryRejectExtension_EnforcesAllowedExtensions(string? path, bool expectedAllowed)
    {
        var err = ExportPathPolicy.TryRejectExtension(path, "output_path", ".stp", ".step");
        var rejected = ExportPathPolicy.TryRejectExtension(path, "output_path", out var msg, ".stp", ".step");
        Assert.Equal(!expectedAllowed, err != null);
        Assert.Equal(!expectedAllowed, rejected);
        if (rejected)
        {
            Assert.Equal(err, msg);
            Assert.Equal(msg, BakeRedactor.RedactForBake(msg));
        }
    }

    // ---- DocumentSavePolicy.CheckSaveAsPath ----

    [Fact]
    public void DocumentSavePolicy_RejectsBlockedRootsAdsWildcardsAndInjectableReparse()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        string? Check(string target, Func<string, string?>? validate = null)
            => DocumentSavePolicy.CheckSaveAsPath(target, new[] { ".ipt" }, _ => false, _ => true, _ => false, validate);

        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(Path.Combine(localAppData, "Bimwright", "ipt-mcp", "evil.ipt")));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(Path.Combine(windows, "System32", "evil.ipt")));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(Path.Combine(userProfile, ".ssh", "evil.ipt")));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(@"D:\Work\New.ipt:stream"));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(@"D:\Work\foo:bar.ipt"));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(@"D:\Work\New*.ipt"));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(@"D:\Work\CON.ipt"));
        Assert.Equal("SAVE_AS_PATH_BLOCKED", Check(@"D:\Work\New.ipt", _ => "simulated reparse"));

        // Non-existent / fake drive must remain allowed when folderExists callback says true.
        Assert.Null(Check(@"Q:\Work\New.ipt"));

        // ValidateNotBlockedWriteTarget injectable reparse check.
        Assert.Equal("mock reparse", ExportPathPolicy.ValidateNotBlockedWriteTarget(
            @"Q:\Work\New.ipt", "path", _ => "mock reparse"));
    }

    // ---- ValidateReadFilePath allows project/mapped drives but blocks UNC/ADS/wildcards ----

    [Fact]
    public void ValidateReadFilePath_AllowsNonProfileProjectDriveAndRejectsDangerousSyntax()
    {
        Assert.Null(ExportPathPolicy.ValidateReadFilePath(@"Q:\Projects\Bracket.ipt", "path", new[] { ".ipt", ".iam" }));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(@"Q:\Projects\Bracket.txt", "path", new[] { ".ipt", ".iam" }));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(@"\\server\share\Bracket.ipt", "path"));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(@"\\?\Q:\Projects\Bracket.ipt", "path"));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(@"Q:\Projects\Bracket.ipt:ads", "path"));
        Assert.NotNull(ExportPathPolicy.ValidateReadFilePath(@"Q:\Projects\Bracket*.ipt", "path"));
    }

    // ---- ExcelParameterSource & IPartInput hardening ----

    [Theory]
    [InlineData(@"C:\Work\book.xlsx:ads")]
    [InlineData(@"C:\Work\bad:name.xlsx")]
    [InlineData(@"C:\Work\book*.xlsx")]
    [InlineData(@"C:\Work\book?.xlsx")]
    [InlineData(@"\\?\C:\Work\book.xlsx")]
    [InlineData(@"C:\Work\CON.xlsx")]
    public void ExcelParameterSource_NormalizePath_RejectsAdsWildcardsDeviceAndReservedNames(string path)
        => Assert.Throws<ArgumentException>(() => ExcelParameterSource.NormalizePath(path));

    [Theory]
    [InlineData(@"C:\Work\part.ipt:ads")]
    [InlineData(@"C:\Work\bad:name.ipt")]
    [InlineData(@"C:\Work\part*.ipt")]
    [InlineData(@"C:\Work\part?.ipt")]
    [InlineData("C:\\Work\\part\0.ipt")]
    [InlineData(@"C:\Work\part.ipt.")]
    [InlineData(@"C:\Work\CON.ipt")]
    [InlineData(@"\\server\share\part.ipt")]
    public void IPartInput_LocalPath_RejectsAdsWildcardsControlCharsAndReservedNames(string path)
        => Assert.Throws<ArgumentException>(() => IPartInput.LocalPath(path, ".ipt"));

    // ---- SendCodeSource & CodeModuleStore ----

    [Theory]
    [InlineData("kit\n")]
    [InlineData("kit\r\n")]
    [InlineData("con")]
    [InlineData("prn")]
    [InlineData("aux")]
    [InlineData("nul")]
    [InlineData("com1")]
    [InlineData("com9")]
    [InlineData("lpt1")]
    [InlineData("lpt9")]
    public void SendCodeSource_And_CodeModuleStore_RejectTrailingNewlineAndDosReservedNames(string name)
    {
        Assert.False(SendCodeSource.IsValidModuleName(name));
        Assert.NotNull(CodeModuleStore.ValidateName(name));

        var store = new CodeModuleStore(Path.Combine(_tempRoot, "modules"));
        Assert.Throws<ArgumentException>(() => store.Save(name, "static int F() => 1;", null, Array.Empty<string>(), null));
    }

    [Fact]
    public void SendCodeSource_ModuleNamePattern_RejectsTrailingNewline()
    {
        Assert.DoesNotMatch(SendCodeSource.ModuleNamePattern, "kit\n");
        Assert.Matches(SendCodeSource.ModuleNamePattern, "kit");
        Assert.True(SendCodeSource.IsValidModuleName("console"));
        Assert.True(SendCodeSource.IsValidModuleName("config"));
        Assert.True(SendCodeSource.IsValidModuleName("com10"));
    }

    // ---- CaptureImagePolicy env fallback ----

    [Theory]
    [InlineData(@"\\server\share\exports")]
    [InlineData("//server/share/exports")]
    [InlineData(@"\\?\C:\exports")]
    [InlineData(@"\\.\C:\exports")]
    [InlineData(@"C:\exports:ads")]
    [InlineData(@"C:\exports*")]
    public void CaptureImagePolicy_ResolveCaptureRoot_RejectsUncDeviceAndMalformedEnvRoot(string envValue)
    {
        var prev = Environment.GetEnvironmentVariable("BIMWRIGHT_INVENTOR_EXPORT_ROOT");
        var expectedFallback = Bimwright.Setup.RuntimeLayout.ForCurrentUser("ipt-mcp").DataRoot;
        try
        {
            Environment.SetEnvironmentVariable("BIMWRIGHT_INVENTOR_EXPORT_ROOT", envValue);
            var root = CaptureImagePolicy.ResolveCaptureRoot();
            Assert.Equal(expectedFallback, root);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BIMWRIGHT_INVENTOR_EXPORT_ROOT", prev);
        }
    }

    [Fact]
    public void CaptureImagePolicy_ResolveCaptureRoot_RejectsBlockedRootsAndJunctions()
    {
        var prev = Environment.GetEnvironmentVariable("BIMWRIGHT_INVENTOR_EXPORT_ROOT");
        var expectedFallback = Bimwright.Setup.RuntimeLayout.ForCurrentUser("ipt-mcp").DataRoot;
        try
        {
            var blockedDirs = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"),
            };

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var target = Path.Combine(_tempRoot, "cap-target");
                Directory.CreateDirectory(target);
                blockedDirs.Add(CreateTempJunction("cap-junction", target));
            }

            foreach (var dir in blockedDirs)
            {
                Environment.SetEnvironmentVariable("BIMWRIGHT_INVENTOR_EXPORT_ROOT", dir);
                var root = CaptureImagePolicy.ResolveCaptureRoot();
                Assert.Equal(expectedFallback, root);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("BIMWRIGHT_INVENTOR_EXPORT_ROOT", prev);
        }
    }

    // ---- iLogic external rule name validation ----

    [Theory]
    [InlineData("MyRule")]
    [InlineData("MyRule.iLogicVb")]
    [InlineData(@"Folder\MyRule")]
    [InlineData("Folder/Sub/MyRule.vb")]
    [InlineData(@"Q:\Rules\StandardRule.iLogicVb")]
    public void ValidateExternalRuleName_AllowsPlainNamesAndSafeLocalPaths(string name)
        => Assert.Null(ExportPathPolicy.ValidateExternalRuleName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\server\share\rule.vb")]
    [InlineData("//server/share/rule.vb")]
    [InlineData(@"\\.\pipe\rule")]
    [InlineData(@"\\?\C:\Rules\rule.vb")]
    [InlineData(@"C:\Rules\rule.vb:ads")]
    [InlineData("MyRule:ads")]
    [InlineData("C:MyRule.vb")]
    [InlineData(@"..\evil.vb")]
    [InlineData(@"Folder\..\evil.vb")]
    [InlineData("Folder/../evil.vb")]
    [InlineData(@"C:\Rules\..\evil.vb")]
    [InlineData("My*Rule")]
    [InlineData("My?Rule")]
    [InlineData("MyRule\n")]
    [InlineData(@"\RootRelativeRule")]
    public void ValidateExternalRuleName_RejectsUncDeviceAdsTraversalAndInvalidChars(string? name)
        => Assert.NotNull(ExportPathPolicy.ValidateExternalRuleName(name));

    // ---- Export & view-control handlers IsReadOnly alignment ----

    [Theory]
    [InlineData(@"src\shared\Handlers\Export\ExportStepHandler.cs")]
    [InlineData(@"src\shared\Handlers\Export\ExportStlHandler.cs")]
    [InlineData(@"src\shared\Handlers\Export\ExportDxfHandler.cs")]
    [InlineData(@"src\shared\Handlers\Export\ExportSatHandler.cs")]
    [InlineData(@"src\shared\Handlers\Export\ExportBodiesSatHandler.cs")]
    [InlineData(@"src\shared\Handlers\Export\CaptureViewHandler.cs")]
    [InlineData(@"src\shared\Handlers\Export\SetCameraHandler.cs")]
    [InlineData(@"src\shared\Handlers\Export\SetViewOrientationHandler.cs")]
    public void ExportAndViewControlHandlers_AreNotMarkedReadOnly(string relativePath)
    {
        var repoRoot = FindRepoRoot();
        var text = File.ReadAllText(Path.Combine(repoRoot, relativePath));
        Assert.Contains("public bool IsReadOnly => false;", text);
        Assert.DoesNotContain("public bool IsReadOnly => true;", text);
    }

    private static string FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "src")) &&
                Directory.Exists(Path.Combine(d.FullName, "tests")) &&
                File.Exists(Path.Combine(d.FullName, "README.md")))
                return d.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate repo root from " + AppContext.BaseDirectory);
    }
}
