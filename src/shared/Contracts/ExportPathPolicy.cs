using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Bimwright.Ipt.Shared.Contracts;

/// <summary>
/// Centralized, host-free filesystem path policy for export, save-as, read, and caller-supplied
/// file-path handlers. Enforces drive-rooted paths (rejecting literal UNC, extended/device,
/// wildcard, control-char, trailing dot/space, DOS reserved device name, and NTFS ADS paths),
/// blocks symlink/junction traversal (including dangling links) while exempting Windows Cloud
/// Files placeholders (OneDrive), resolves canonical paths via GetFinalPathNameByHandleW
/// (expanding subst drives, 8.3 short names, and loopback admin shares) before checking
/// allowed output roots and protected system / Inventor / Startup / MCP-client / Bimwright
/// directories, and enforces expected file extensions.
/// </summary>
public static class ExportPathPolicy
{
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const uint IoReparseTagSymlink = 0xA000000C;
    private const uint IoReparseTagCloud = 0x9000001A;
    private const uint IoReparseTagCloudSubtypeMask = 0x0000F000;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorInvalidDrive = 15;
    private const int ErrorNotReady = 21;

    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint VolumeNameDos = 0x0;

    private static readonly char[] DisallowedPathChars = { '*', '?', '"', '<', '>', '|' };
    private static readonly string[] CaptureImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp" };

    /// <summary>
    /// Legacy boolean entry point preserved for export handlers and server pre-checks.
    /// Returns true and sets <paramref name="rejection"/> when <paramref name="outputPath"/> is not allowed.
    /// </summary>
    public static bool TryRejectPath(string? outputPath, out string rejection)
    {
        var error = ValidateWriteFilePath(
            outputPath,
            "output_path",
            allowedExtensions: null,
            requireParentExists: false,
            requireAllowedRoot: true);
        if (error != null)
        {
            rejection = error;
            return true;
        }

        rejection = "";
        return false;
    }

    /// <summary>
    /// Capture-only write-path check that opts into the raster-only exemption under the default
    /// <c>captures\</c> folder while keeping all other protected Bimwright roots blocked.
    /// </summary>
    public static bool TryRejectCapturePath(string? outputPath, out string rejection)
    {
        var error = ValidateWriteFilePath(
            outputPath,
            "output_path",
            allowedExtensions: null,
            requireParentExists: false,
            requireAllowedRoot: true,
            DefaultBlockedWriteRoots(),
            DefaultAllowedCaptureSubtrees());
        if (error != null)
        {
            rejection = error;
            return true;
        }

        rejection = "";
        return false;
    }

    /// <summary>
    /// Validates a caller-supplied destination file path for writing.
    /// Returns null when allowed, or a concise error message when rejected.
    /// </summary>
    public static string? ValidateWriteFilePath(
        string? path,
        string parameterName,
        IReadOnlyList<string>? allowedExtensions = null,
        bool requireParentExists = false,
        bool requireAllowedRoot = true)
        => ValidateWriteFilePath(
            path,
            parameterName,
            allowedExtensions,
            requireParentExists,
            requireAllowedRoot,
            DefaultBlockedWriteRoots(),
            allowedCaptureSubtrees: null);

    internal static string? ValidateWriteFilePath(
        string? path,
        string parameterName,
        IReadOnlyList<string>? allowedExtensions,
        bool requireParentExists,
        bool requireAllowedRoot,
        IReadOnlyList<string> blockedRoots,
        IReadOnlyList<string>? allowedCaptureSubtrees = null)
    {
        var name = NormalizeParameterName(parameterName);
        var baseError = ValidateBasePath(path, name, isFile: true, reparseCheck: null, out var canonical);
        if (baseError != null)
            return baseError;

        var extError = ValidateExtension(canonical!, name, allowedExtensions);
        if (extError != null)
            return extError;

        var isExemptCapture = IsExemptCaptureImage(canonical!, allowedCaptureSubtrees);
        var blockedError = ValidateNotInBlockedRoots(canonical!, name, blockedRoots, isExemptCapture);
        if (blockedError != null)
            return blockedError;

        if (requireAllowedRoot && !isExemptCapture && !IsUnderAllowedRoot(canonical!, allowExactMatch: false))
        {
            return $"{name} must be under an allowed output root (user profile, temp directory, or BIMWRIGHT_INVENTOR_EXPORT_ROOT — set it on the Inventor machine and restart Inventor + the MCP client).";
        }

        var parentDir = Path.GetDirectoryName(canonical!);
        if (string.IsNullOrEmpty(parentDir))
            return $"{name} must include a parent directory.";

        if (requireParentExists && !Directory.Exists(parentDir))
            return $"{name} parent directory does not exist.";

        if (Directory.Exists(canonical!))
            return $"{name} points to an existing directory, not a file.";

        return null;
    }

    /// <summary>
    /// Validates a caller-supplied destination folder path for exporting files.
    /// Returns null when allowed, or a concise error message when rejected.
    /// </summary>
    public static string? ValidateWriteFolderPath(
        string? folderPath,
        string parameterName,
        bool requireExists = false,
        bool requireAllowedRoot = true)
        => ValidateWriteFolderPath(folderPath, parameterName, requireExists, requireAllowedRoot, DefaultBlockedWriteRoots());

    internal static string? ValidateWriteFolderPath(
        string? folderPath,
        string parameterName,
        bool requireExists,
        bool requireAllowedRoot,
        IReadOnlyList<string> blockedRoots)
    {
        var name = NormalizeParameterName(parameterName);
        var baseError = ValidateBasePath(folderPath, name, isFile: false, reparseCheck: null, out var canonical);
        if (baseError != null)
            return baseError;

        var blockedError = ValidateNotInBlockedRoots(canonical!, name, blockedRoots, isExemptCapture: false);
        if (blockedError != null)
            return blockedError;

        if (requireAllowedRoot && !IsUnderAllowedRoot(canonical!, allowExactMatch: true))
        {
            return $"{name} must be under an allowed output root (user profile, temp directory, or BIMWRIGHT_INVENTOR_EXPORT_ROOT — set it on the Inventor machine and restart Inventor + the MCP client).";
        }

        if (File.Exists(canonical!))
            return $"{name} points to an existing file, not a directory.";

        if (requireExists && !Directory.Exists(canonical!))
            return $"{name} directory does not exist.";

        return null;
    }

    /// <summary>
    /// Validates a caller-supplied file path for reading (open_document, templates, occurrences,
    /// derive_envelope source_path, Excel workbooks). Enforces drive-rooted paths (mapped drives
    /// remain allowed because CAD models live on project drives), rejects literal UNC/device/ADS/
    /// wildcard/control-char/symlink/junction paths, and enforces optional extensions.
    /// </summary>
    public static string? ValidateReadFilePath(
        string? path,
        string parameterName,
        IReadOnlyList<string>? allowedExtensions = null,
        bool requireExists = false)
    {
        var name = NormalizeParameterName(parameterName);
        var baseError = ValidateBasePath(path, name, isFile: true, reparseCheck: null, out var canonical);
        if (baseError != null)
            return baseError;

        var extError = ValidateExtension(canonical!, name, allowedExtensions);
        if (extError != null)
            return extError;

        if (requireExists && !File.Exists(canonical!))
            return $"{name} file does not exist.";

        return null;
    }

    /// <summary>
    /// Checks that a drive-rooted write target does not contain ADS/wildcards/control chars,
    /// does not traverse a symbolic link / directory junction, and does not land inside a
    /// protected system, Inventor, Startup, MCP client, or Bimwright directory.
    /// Used by <c>DocumentSavePolicy</c> and iPart factory creation.
    /// </summary>
    public static string? ValidateNotBlockedWriteTarget(
        string path,
        string parameterName,
        Func<string, string?>? reparseCheck = null)
        => ValidateNotBlockedWriteTarget(path, parameterName, DefaultBlockedWriteRoots(), reparseCheck);

    internal static string? ValidateNotBlockedWriteTarget(
        string path,
        string parameterName,
        IReadOnlyList<string> blockedRoots,
        Func<string, string?>? reparseCheck = null)
    {
        var name = NormalizeParameterName(parameterName);
        var baseError = ValidateBasePath(path, name, isFile: true, reparseCheck, out var canonical);
        if (baseError != null)
            return baseError;

        return ValidateNotInBlockedRoots(canonical!, name, blockedRoots, isExemptCapture: false);
    }

    /// <summary>
    /// Checks wildcard/invalid chars, ADS syntax, and symlink/junction traversal for callers
    /// that enforce their own root/allowlist policy (e.g. iPart paths and member cache dirs).
    /// </summary>
    public static string? ValidateNoAdsOrReparsePoint(string? path, string parameterName)
    {
        var name = NormalizeParameterName(parameterName);
        if (string.IsNullOrWhiteSpace(path))
            return $"{name} is required.";
        if (ContainsDisallowedPathChars(path!))
            return $"{name} contains invalid path characters.";
        if (path!.Length > 2 && path.IndexOf(':', 2) >= 0)
            return $"{name} cannot contain alternate data stream syntax (':').";

        string canonical;
        try { canonical = Path.GetFullPath(path); }
        catch { return $"{name} is not a valid file system path."; }

        return CheckReparsePoints(canonical, name);
    }

    /// <summary>
    /// Validates an <c>ilogic_run_external_rule</c> rule name or local rule path:
    /// allows plain rule names (e.g. <c>MyRule</c> or <c>Folder\MyRule</c>) and safe
    /// drive-absolute local rule paths while rejecting UNC, device paths, ADS, <c>..</c>
    /// traversal segments, disallowed/control characters, and symlinks/junctions.
    /// </summary>
    public static string? ValidateExternalRuleName(string? name, string parameterName = "name")
    {
        var param = NormalizeParameterName(parameterName);
        if (string.IsNullOrWhiteSpace(name))
            return $"{param} is required.";

        var value = name!;
        if (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[value.Length - 1]))
            return $"{param} must not have leading or trailing whitespace.";

        if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal))
            return $"{param} cannot use network (UNC) or device paths.";

        if (ContainsDisallowedPathChars(value))
            return $"{param} contains invalid path characters.";

        var isDriveAbsolute = IsDriveAbsolute(value);
        if (value.IndexOf(':') >= 0)
        {
            if (!isDriveAbsolute || value.IndexOf(':', 2) >= 0)
                return $"{param} cannot contain drive-relative, URI, or alternate data stream syntax (':').";
        }

        if (value.StartsWith("\\", StringComparison.Ordinal) || value.StartsWith("/", StringComparison.Ordinal))
            return $"{param} cannot be a root-relative path.";

        var segments = value.Split(new[] { '\\', '/' }, StringSplitOptions.None);
        for (int i = 0; i < segments.Length; i++)
        {
            if (string.Equals(segments[i].Trim(), "..", StringComparison.Ordinal))
                return $"{param} cannot contain parent-directory ('..') traversal segments.";
        }

        if (isDriveAbsolute)
        {
            var reparseError = ValidateNoAdsOrReparsePoint(value, param);
            if (reparseError != null)
                return reparseError;
        }

        return null;
    }

    /// <summary>
    /// Checks that <paramref name="path"/> has one of <paramref name="allowedExtensions"/>.
    /// Returns null when allowed, or a concise error message when rejected.
    /// </summary>
    public static string? TryRejectExtension(string? path, string parameterName, params string[] allowedExtensions)
    {
        var name = NormalizeParameterName(parameterName);
        if (string.IsNullOrWhiteSpace(path))
            return $"{name} is required.";
        return ValidateExtension(path!, name, allowedExtensions);
    }

    /// <summary>
    /// Boolean overload matching <see cref="TryRejectPath"/>: returns true and populates
    /// <paramref name="rejection"/> when <paramref name="path"/> does not end with one of
    /// <paramref name="allowedExtensions"/>.
    /// </summary>
    public static bool TryRejectExtension(string? path, string parameterName, out string rejection, params string[] allowedExtensions)
    {
        var error = TryRejectExtension(path, parameterName, allowedExtensions);
        if (error != null)
        {
            rejection = error;
            return true;
        }

        rejection = "";
        return false;
    }

    /// <summary>
    /// Returns true only for Windows Cloud Files placeholder tags (IO_REPARSE_TAG_CLOUD..CLOUD_F:
    /// 0x9000001A..0x9000F01A), excluding other 0x9000xxxx tags such as WCI or ProjFS.
    /// </summary>
    public static bool IsCloudPlaceholderReparseTag(uint tag)
        => (tag & ~IoReparseTagCloudSubtypeMask) == IoReparseTagCloud;

    /// <summary>
    /// Returns true when <paramref name="path"/> is a reparse point whose tag is NOT a Windows
    /// Cloud Files placeholder (so symlinks and directory junctions — including dangling ones —
    /// return true, while OneDrive cloud-placeholder folders and regular or non-existent paths
    /// return false). Fails closed (returns true) on access-denied or invalid paths.
    /// </summary>
    public static bool IsNonCloudReparsePoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string full;
        try { full = Path.GetFullPath(path!); }
        catch { return true; }

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try { return (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch { return true; }
        }

        var driveRoot = TrimTrailingSeparators(Path.GetPathRoot(full) ?? string.Empty);
        var target = TrimTrailingSeparators(full);
        if (string.IsNullOrEmpty(target)
            || string.Equals(target, driveRoot, StringComparison.OrdinalIgnoreCase)
            || target.Length <= driveRoot.Length)
            return false;

        var handle = FindFirstFileW(target, out var data);
        if (handle == InvalidHandleValue)
        {
            var err = Marshal.GetLastWin32Error();
            if (IsNotFoundOrMissingDriveError(err))
                return false;
            return true;
        }

        FindClose(handle);
        if ((data.dwFileAttributes & FileAttributeReparsePoint) == 0)
            return false;

        return !IsCloudPlaceholderReparseTag(data.dwReserved0);
    }

    /// <summary>
    /// Returns true when <paramref name="fileNameWithoutExtension"/> (or its leading dot-delimited
    /// stem, matching Win32 device name resolution) is a Windows DOS reserved device name
    /// (<c>CON</c>, <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM1</c>..<c>COM9</c>, <c>LPT1</c>..<c>LPT9</c>).
    /// </summary>
    public static bool IsDosReservedName(string? fileNameWithoutExtension)
    {
        if (string.IsNullOrWhiteSpace(fileNameWithoutExtension))
            return false;

        var stem = fileNameWithoutExtension!.Trim();
        var dot = stem.IndexOf('.');
        if (dot >= 0)
            stem = stem.Substring(0, dot);
        stem = stem.TrimEnd(' ');

        switch (stem.ToUpperInvariant())
        {
            case "CON":
            case "CONIN$":
            case "CONOUT$":
            case "PRN":
            case "AUX":
            case "NUL":
            case "COM1":
            case "COM2":
            case "COM3":
            case "COM4":
            case "COM5":
            case "COM6":
            case "COM7":
            case "COM8":
            case "COM9":
            case "LPT1":
            case "LPT2":
            case "LPT3":
            case "LPT4":
            case "LPT5":
            case "LPT6":
            case "LPT7":
            case "LPT8":
            case "LPT9":
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Returns canonicalized sensitive directories that export/write tools must never write into.
    /// </summary>
    public static IReadOnlyList<string> DefaultBlockedWriteRoots()
    {
        var roots = new List<string>();
        var localAppData = SafeFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = SafeFolderPath(Environment.SpecialFolder.ApplicationData);
        var commonAppData = SafeFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var userProfile = SafeFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrEmpty(localAppData))
        {
            AddRoot(roots, Path.Combine(localAppData!, "Bimwright"));
            AddRoot(roots, Path.Combine(localAppData!, "Claude-Data"));
        }

        if (!string.IsNullOrEmpty(appData))
        {
            AddAutodeskInventorRoots(roots, appData!);
            AddRoot(roots, Path.Combine(appData!, "Claude"));
            AddRoot(roots, Path.Combine(appData!, "Code", "User"));
        }

        if (!string.IsNullOrEmpty(commonAppData))
        {
            AddAutodeskInventorRoots(roots, commonAppData!);
        }

        if (!string.IsNullOrEmpty(userProfile))
        {
            AddRoot(roots, Path.Combine(userProfile!, ".claude"));
            AddRoot(roots, Path.Combine(userProfile!, ".cursor"));
            AddRoot(roots, Path.Combine(userProfile!, ".codex"));
            AddRoot(roots, Path.Combine(userProfile!, ".gemini"));
            AddRoot(roots, Path.Combine(userProfile!, ".ssh"));
        }

        AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.Startup));
        AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.CommonStartup));
        AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.Windows));
        AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.ProgramFiles));
        AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.ProgramFilesX86));

        return roots;
    }

    internal static IReadOnlyList<string> DefaultAllowedCaptureSubtrees()
    {
        var subtrees = new List<string>();
        var localAppData = SafeFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            AddRoot(subtrees, Path.Combine(localAppData!, "Bimwright", "ipt-mcp", "captures"));
        }

        try
        {
            var dataRoot = Bimwright.Setup.RuntimeLayout.ForCurrentUser("ipt-mcp").DataRoot;
            if (!string.IsNullOrEmpty(dataRoot))
                AddRoot(subtrees, Path.Combine(dataRoot, "captures"));
        }
        catch { /* fallback to legacy path above when setup receipt/platform is unavailable */ }

        return subtrees;
    }

    private static void AddAutodeskInventorRoots(List<string> roots, string baseAppData)
    {
        var autodesk = Path.Combine(baseAppData, "Autodesk");
        AddRoot(roots, Path.Combine(autodesk, "Inventor"));
        AddRoot(roots, Path.Combine(autodesk, "Inventor Addins"));
        for (int year = 2022; year <= 2027; year++)
            AddRoot(roots, Path.Combine(autodesk, "Inventor " + year.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        AddRoot(roots, Path.Combine(autodesk, "ApplicationPlugins"));
    }

    private static string? ValidateBasePath(
        string? path,
        string name,
        bool isFile,
        Func<string, string?>? reparseCheck,
        out string? canonical)
    {
        canonical = null;

        if (string.IsNullOrWhiteSpace(path))
            return $"{name} is required.";

        var raw = path!;
        if (raw.IndexOf('\0') >= 0)
            return $"{name} contains invalid path characters.";

        // Reject leading/trailing whitespace so the validated path matches what handlers pass to OS APIs.
        if (char.IsWhiteSpace(raw[0]) || char.IsWhiteSpace(raw[raw.Length - 1]))
            return $"{name} must not have leading or trailing whitespace.";

        if (raw.StartsWith(@"\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal))
            return $"{name} must be on a local drive; network (UNC) and device paths are not allowed.";

        if (ContainsDisallowedPathChars(raw))
            return $"{name} contains invalid path characters.";

        if (!IsDriveAbsolute(raw))
            return $"{name} must be an absolute drive-rooted local path.";

        if (raw.Length > 2 && raw.IndexOf(':', 2) >= 0)
            return $"{name} cannot contain alternate data stream syntax (':').";

        if (isFile && (raw.EndsWith(".", StringComparison.Ordinal)
            || raw.EndsWith("\\", StringComparison.Ordinal)
            || raw.EndsWith("/", StringComparison.Ordinal)))
        {
            return $"{name} must name a valid file (cannot end with a dot or path separator).";
        }

        if (HasTrailingDotOrSpaceSegment(raw))
            return $"{name} contains a path segment ending with a dot or space.";

        string full;
        try
        {
            full = Path.GetFullPath(raw);
        }
        catch (Exception)
        {
            return $"{name} is not a valid file system path.";
        }

        if (full.Length < 3 || !char.IsLetter(full[0]) || full[1] != ':' || full[2] != '\\')
            return $"{name} must resolve to an absolute local drive path.";

        if (isFile)
        {
            var fileName = Path.GetFileName(full);
            if (string.IsNullOrWhiteSpace(fileName) || fileName == "." || fileName == "..")
                return $"{name} must include a valid file name.";
            if (fileName.EndsWith(".", StringComparison.Ordinal) || fileName.EndsWith(" ", StringComparison.Ordinal))
                return $"{name} must name a valid file (cannot end with a dot or space).";
            if (IsDosReservedName(fileName))
                return $"{name} cannot use a Windows reserved device name.";
        }

        var reparseError = reparseCheck != null
            ? reparseCheck(full)
            : CheckReparsePoints(full, name);
        if (reparseError != null)
            return reparseError;

        // If full sits on a subst drive (e.g. X:\ -> C:\temp\junction\sub), CheckReparsePoints
        // stops at X: and would miss junctions inside the subst target. Expand via QueryDosDeviceW
        // and check the raw target segments before GetFinalPathNameByHandleW follows them.
        if (reparseCheck == null && TryExpandSubstDrive(full) is { } substExpanded)
        {
            var substReparseError = CheckReparsePoints(substExpanded, name);
            if (substReparseError != null)
                return substReparseError;
        }

        // Resolve subst drives, loopback admin shares, and Windows 8.3 short names on the
        // longest existing ancestor before comparing against allowed or protected directories.
        canonical = ResolveCanonicalPathBestEffort(full);
        return null;
    }

    private static bool IsDriveAbsolute(string path)
        => path.Length >= 3
            && char.IsLetter(path[0])
            && path[1] == ':'
            && (path[2] == '\\' || path[2] == '/');

    private static bool HasTrailingDotOrSpaceSegment(string driveAbsolutePath)
    {
        if (driveAbsolutePath.Length <= 3)
            return false;

        var remainder = driveAbsolutePath.Substring(3);
        var segments = remainder.Split(new[] { '\\', '/' }, StringSplitOptions.None);
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Length == 0 || seg == "." || seg == "..")
                continue;
            var last = seg[seg.Length - 1];
            if (last == '.' || last == ' ')
                return true;
        }
        return false;
    }

    internal static bool ContainsDisallowedPathChars(string path)
    {
        for (int i = 0; i < path.Length; i++)
        {
            var ch = path[i];
            if (ch < 0x20)
                return true;
            for (int j = 0; j < DisallowedPathChars.Length; j++)
            {
                if (ch == DisallowedPathChars[j])
                    return true;
            }
        }
        return false;
    }

    private static string? ValidateExtension(string path, string name, IReadOnlyList<string>? allowedExtensions)
    {
        if (allowedExtensions == null || allowedExtensions.Count == 0)
            return null;

        string ext;
        try { ext = Path.GetExtension(path) ?? string.Empty; }
        catch { return $"{name} is not a valid file system path."; }

        if (string.IsNullOrEmpty(ext))
            return $"{name} must include a valid file extension ({FormatExtensionsForMessage(allowedExtensions)}).";

        for (int i = 0; i < allowedExtensions.Count; i++)
        {
            if (string.Equals(ext, allowedExtensions[i], StringComparison.OrdinalIgnoreCase))
                return null;
        }

        return $"{name} must have {FormatExtensionsForMessage(allowedExtensions)} extension.";
    }

    /// <summary>
    /// Formats extensions without a leading dot (e.g. "ipt", "stp or step") so BakeRedactor
    /// does not mistake ".ipt"/".iam" in refusal messages for an Inventor file name.
    /// </summary>
    private static string FormatExtensionsForMessage(IReadOnlyList<string> allowedExtensions)
    {
        var labels = new string[allowedExtensions.Count];
        for (int i = 0; i < allowedExtensions.Count; i++)
            labels[i] = (allowedExtensions[i] ?? string.Empty).TrimStart('.');
        return string.Join(" or ", labels);
    }

    private static bool IsExemptCaptureImage(string canonical, IReadOnlyList<string>? allowedCaptureSubtrees)
    {
        if (allowedCaptureSubtrees == null || allowedCaptureSubtrees.Count == 0)
            return false;

        string ext;
        try { ext = Path.GetExtension(canonical) ?? string.Empty; }
        catch { return false; }

        var isImage = false;
        for (int i = 0; i < CaptureImageExtensions.Length; i++)
        {
            if (string.Equals(ext, CaptureImageExtensions[i], StringComparison.OrdinalIgnoreCase))
            {
                isImage = true;
                break;
            }
        }
        if (!isImage)
            return false;

        for (int i = 0; i < allowedCaptureSubtrees.Count; i++)
        {
            var subtree = allowedCaptureSubtrees[i];
            if (string.IsNullOrWhiteSpace(subtree))
                continue;
            if (IsUnderRoot(canonical, subtree))
                return true;
        }

        return false;
    }

    private static string? ValidateNotInBlockedRoots(
        string canonical,
        string name,
        IReadOnlyList<string>? blockedRoots,
        bool isExemptCapture)
    {
        if (blockedRoots == null || blockedRoots.Count == 0)
            return null;

        string? bimwrightRoot = null;
        if (isExemptCapture)
        {
            var localAppData = SafeFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                try
                {
                    bimwrightRoot = TrimTrailingSeparators(
                        ResolveCanonicalPathBestEffort(Path.GetFullPath(Path.Combine(localAppData!, "Bimwright"))));
                }
                catch { }
            }
        }

        for (int i = 0; i < blockedRoots.Count; i++)
        {
            var root = blockedRoots[i];
            if (string.IsNullOrWhiteSpace(root))
                continue;

            string normalizedRoot;
            try
            {
                normalizedRoot = TrimTrailingSeparators(ResolveCanonicalPathBestEffort(Path.GetFullPath(root)));
            }
            catch
            {
                continue;
            }

            if (isExemptCapture
                && bimwrightRoot != null
                && string.Equals(normalizedRoot, bimwrightRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsSameOrUnderRoot(canonical, normalizedRoot))
            {
                return $"{name} cannot write inside a protected system, Inventor add-in, Startup, MCP client, or Bimwright configuration directory.";
            }
        }

        return null;
    }

    private static bool IsUnderAllowedRoot(string canonical, bool allowExactMatch)
    {
        var rawRoots = new[]
        {
            SafeFolderPath(Environment.SpecialFolder.UserProfile),
            SafeTempPath(),
            Environment.GetEnvironmentVariable("BIMWRIGHT_INVENTOR_EXPORT_ROOT"),
        };

        for (int i = 0; i < rawRoots.Length; i++)
        {
            var root = rawRoots[i];
            if (string.IsNullOrWhiteSpace(root))
                continue;

            // Ignore malformed, relative, UNC, or device values from BIMWRIGHT_INVENTOR_EXPORT_ROOT.
            if (!IsDriveAbsolute(root!) || ContainsDisallowedPathChars(root!) || (root!.Length > 2 && root.IndexOf(':', 2) >= 0))
                continue;

            string normalizedRoot;
            try
            {
                normalizedRoot = ResolveCanonicalPathBestEffort(Path.GetFullPath(root));
            }
            catch
            {
                continue;
            }

            if (allowExactMatch ? IsSameOrUnderRoot(canonical, normalizedRoot) : IsUnderRoot(canonical, normalizedRoot))
                return true;
        }

        return false;
    }

    internal static bool IsUnderRoot(string fullPath, string rootPath)
    {
        var normalizedRoot = TrimTrailingSeparators(rootPath);
        var normalizedCandidate = TrimTrailingSeparators(fullPath);
        if (string.IsNullOrEmpty(normalizedRoot) || string.IsNullOrEmpty(normalizedCandidate))
            return false;

        if (normalizedCandidate.Length <= normalizedRoot.Length)
            return false;

        var prefix = normalizedRoot.EndsWith("\\", StringComparison.Ordinal)
            ? normalizedRoot
            : normalizedRoot + "\\";
        return normalizedCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSameOrUnderRoot(string fullPath, string rootPath)
    {
        var normalizedRoot = TrimTrailingSeparators(rootPath);
        var normalizedCandidate = TrimTrailingSeparators(fullPath);
        if (string.IsNullOrEmpty(normalizedRoot) || string.IsNullOrEmpty(normalizedCandidate))
            return false;

        return string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || IsUnderRoot(normalizedCandidate, normalizedRoot);
    }

    private static string TrimTrailingSeparators(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var trimmed = fullPath.TrimEnd('\\', '/');
        if (trimmed.Length < root.Length)
            return root;
        return trimmed;
    }

    private static string NormalizeParameterName(string? parameterName)
        => string.IsNullOrWhiteSpace(parameterName) ? "path" : parameterName!;

    private static bool IsNotFoundOrMissingDriveError(int err)
        => err == ErrorFileNotFound
            || err == ErrorPathNotFound
            || err == ErrorInvalidDrive
            || err == ErrorNotReady;

    /// <summary>
    /// Walks every segment from <paramref name="canonical"/> up to (excluding) the drive root
    /// using FindFirstFileW directly. Calling FindFirstFileW without File.Exists/Directory.Exists
    /// catches dangling symlinks/junctions and fails closed on access-denied segments while
    /// treating missing leaves and missing drives as non-reparse.
    /// </summary>
    private static string? CheckReparsePoints(string canonical, string name)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return null;

        var driveRoot = TrimTrailingSeparators(Path.GetPathRoot(canonical) ?? string.Empty);
        var current = TrimTrailingSeparators(canonical);

        while (!string.IsNullOrEmpty(current)
            && !string.Equals(current, driveRoot, StringComparison.OrdinalIgnoreCase)
            && current.Length > driveRoot.Length)
        {
            var handle = FindFirstFileW(current, out var data);
            if (handle == InvalidHandleValue)
            {
                var err = Marshal.GetLastWin32Error();
                if (!IsNotFoundOrMissingDriveError(err))
                    return $"{name} could not be verified because access to a parent directory was denied or failed.";
            }
            else
            {
                FindClose(handle);
                if ((data.dwFileAttributes & FileAttributeReparsePoint) != 0)
                {
                    var tag = data.dwReserved0;
                    if (tag == IoReparseTagSymlink || tag == IoReparseTagMountPoint)
                        return $"{name} cannot target or traverse a symbolic link or directory junction.";

                    if (!IsCloudPlaceholderReparseTag(tag))
                        return $"{name} cannot target or traverse an unsupported reparse point.";
                }
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = TrimTrailingSeparators(parent);
        }

        return null;
    }

    /// <summary>
    /// Resolves subst drives, Windows 8.3 short names, and loopback admin shares on the
    /// longest existing prefix of <paramref name="fullPath"/> using GetFinalPathNameByHandleW
    /// (with GetLongPathNameW as fallback), then re-appends any non-existing trailing segments.
    /// </summary>
    private static string ResolveCanonicalPathBestEffort(string fullPath)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || string.IsNullOrWhiteSpace(fullPath))
            return fullPath;

        var driveRoot = TrimTrailingSeparators(Path.GetPathRoot(fullPath) ?? string.Empty);
        var current = TrimTrailingSeparators(fullPath);
        var tail = new Stack<string>();

        while (!string.IsNullOrEmpty(current))
        {
            var resolved = TryGetFinalPathName(current) ?? TryGetLongPathName(current);
            if (resolved != null)
            {
                var result = resolved;
                while (tail.Count > 0)
                    result = Path.Combine(result, tail.Pop());
                return result;
            }

            if (string.Equals(current, driveRoot, StringComparison.OrdinalIgnoreCase) || current.Length <= driveRoot.Length)
                break;

            tail.Push(Path.GetFileName(current));
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = TrimTrailingSeparators(parent);
        }

        return fullPath;
    }

    private static string? TryGetFinalPathName(string existingPath)
    {
        // Ensure drive roots like "X:" have a trailing backslash for CreateFileW.
        var openPath = existingPath.Length == 2 && existingPath[1] == ':' ? existingPath + "\\" : existingPath;
        var handle = CreateFileW(
            openPath,
            0,
            FileShareRead | FileShareWrite | FileShareDelete,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);

        if (handle == InvalidHandleValue)
            return null;

        try
        {
            return TryGetFinalPathNameFromRawHandle(handle, openPath.Length);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    internal static string? TryGetFinalPathName(SafeHandle handle)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || handle == null || handle.IsInvalid || handle.IsClosed)
            return null;

        var addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            return TryGetFinalPathNameFromRawHandle(handle.DangerousGetHandle(), 260);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (addedRef)
                handle.DangerousRelease();
        }
    }

    private static string? TryGetFinalPathNameFromRawHandle(IntPtr rawHandle, int hintLength)
    {
        var sb = new StringBuilder(Math.Max(260, hintLength + 64));
        var len = GetFinalPathNameByHandleW(rawHandle, sb, (uint)sb.Capacity, VolumeNameDos);
        if (len == 0)
            return null;

        if (len >= sb.Capacity)
        {
            sb.EnsureCapacity((int)len + 1);
            len = GetFinalPathNameByHandleW(rawHandle, sb, (uint)sb.Capacity, VolumeNameDos);
            if (len == 0 || len >= sb.Capacity)
                return null;
        }

        return NormalizeFinalPathPrefix(sb.ToString());
    }

    private static string? TryExpandSubstDrive(string fullPath)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || !IsDriveAbsolute(fullPath))
            return null;

        var drive = fullPath.Substring(0, 2); // e.g. "X:"
        var sb = new StringBuilder(512);
        var len = QueryDosDeviceW(drive, sb, (uint)sb.Capacity);
        if (len == 0)
            return null;

        var target = sb.ToString();
        var nul = target.IndexOf('\0');
        if (nul >= 0)
            target = target.Substring(0, nul);

        if (!target.StartsWith(@"\??\", StringComparison.Ordinal))
            return null;

        var mapped = target.Substring(4);
        if (!IsDriveAbsolute(mapped))
            return null;

        var remainder = fullPath.Length > 3 ? fullPath.Substring(3) : string.Empty;
        return string.IsNullOrEmpty(remainder) ? mapped : Path.Combine(mapped, remainder);
    }

    internal static IReadOnlyList<string> DefaultAllowedCaptureSubtreesWith(string? extraCaptureDir)
    {
        var list = new List<string>(DefaultAllowedCaptureSubtrees());
        AddRoot(list, extraCaptureDir);
        return list;
    }

    internal static string NormalizeFinalPathPrefix(string finalPath)
    {
        if (string.IsNullOrEmpty(finalPath))
            return finalPath;

        // Translate loopback / local-host administrative shares (e.g. \\?\UNC\localhost\C$\...,
        // \\?\UNC\127.x.y.z\C$\..., \\?\UNC\<MachineName>\C$\...) back to local C:\...
        // so a drive mapped to an admin share cannot bypass protected-directory checks.
        if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            var uncRest = finalPath.Substring(8); // "<host>\<share>\..."
            var firstSlash = uncRest.IndexOf('\\');
            if (firstSlash > 0)
            {
                var host = uncRest.Substring(0, firstSlash);
                var afterHost = uncRest.Substring(firstSlash + 1);
                if (IsLocalAdminShareHost(host)
                    && afterHost.Length >= 2
                    && char.IsLetter(afterHost[0])
                    && afterHost[1] == '$'
                    && (afterHost.Length == 2 || afterHost[2] == '\\'))
                {
                    var drive = char.ToUpperInvariant(afterHost[0]);
                    var remainder = afterHost.Length > 2 ? afterHost.Substring(2) : "\\";
                    return drive + ":" + remainder;
                }
            }
            return @"\\" + uncRest;
        }

        if (finalPath.StartsWith(@"\\?\", StringComparison.Ordinal))
            return finalPath.Substring(4);

        return finalPath;
    }

    private static bool IsLocalAdminShareHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
            return true;

        var machineName = Environment.MachineName;
        if (!string.IsNullOrEmpty(machineName)
            && string.Equals(host, machineName, StringComparison.OrdinalIgnoreCase))
            return true;

        // IPv4 127.0.0.0/8 loopback block (e.g. 127.0.0.2)
        if (host.StartsWith("127.", StringComparison.Ordinal))
        {
            var parts = host.Split('.');
            if (parts.Length == 4
                && byte.TryParse(parts[1], out _)
                && byte.TryParse(parts[2], out _)
                && byte.TryParse(parts[3], out _))
                return true;
        }

        return false;
    }

    private static string? TryGetLongPathName(string existingPath)
    {
        var sb = new StringBuilder(Math.Max(260, existingPath.Length + 64));
        var len = GetLongPathNameW(existingPath, sb, (uint)sb.Capacity);
        if (len == 0)
            return null;

        if (len >= sb.Capacity)
        {
            sb.EnsureCapacity((int)len + 1);
            len = GetLongPathNameW(existingPath, sb, (uint)sb.Capacity);
            if (len == 0 || len >= sb.Capacity)
                return null;
        }

        return sb.ToString();
    }

    private static string? SafeFolderPath(Environment.SpecialFolder folder)
    {
        try
        {
            var p = Environment.GetFolderPath(folder);
            return string.IsNullOrWhiteSpace(p) ? null : p;
        }
        catch
        {
            return null;
        }
    }

    private static string? SafeTempPath()
    {
        try
        {
            var p = Path.GetTempPath();
            return string.IsNullOrWhiteSpace(p) ? null : p;
        }
        catch
        {
            return null;
        }
    }

    private static void AddRoot(List<string> roots, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            var full = ResolveCanonicalPathBestEffort(Path.GetFullPath(path!));
            for (int i = 0; i < roots.Count; i++)
            {
                if (string.Equals(roots[i], full, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            roots.Add(full);
        }
        catch { }
    }

    private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr hFindFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        IntPtr hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string lpszShortPath, StringBuilder lpszLongPath, uint cchBuffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string lpDeviceName, StringBuilder lpTargetPath, uint ucchMax);
}
