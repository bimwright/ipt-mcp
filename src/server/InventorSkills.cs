using System;
using System.Collections.Generic;
using System.Linq;
using Bimwright.Ipt.Server.Prompts;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Bimwright.Ipt.Server;

#pragma warning disable MCPEXP005
/// <summary>
/// Bundled MCP Skills (SEP-2640) generated from <see cref="WorkflowCatalog"/>
/// (BW-MCP-UPGRADE-001: SKILL-ROLES, SKILL-BUNDLED, SKILL-FROM-PROMPTS, SKILL-PROMPT-LOG), plus the user skills
/// saved with inventor_save_skill (Q9 9.3): listed after the bundled skills in skills/list and resources/list, served by
/// skills/get and resources/read, read from the <see cref="UserSkillStore"/> on every request. A host that registers no
/// store serves only the bundled skills.
/// </summary>
internal static class InventorSkills
{
    internal static McpServerSkillPackage[] CreatePackages(InventorMcpConfig config)
        => WorkflowCatalog.All
            .Select(def => McpServerSkillPackage.Create(
                new[]
                {
                    McpServerSkillFile.FromText(
                        SkillsProtocol.SkillFileName,
                        WorkflowCatalog.BuildSkillMarkdown(def, config))
                },
                new McpServerSkillPackageCreateOptions
                {
                    Uri = def.SkillUri
                }))
            .ToArray();

    internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, InventorMcpConfig config, McpSessionObserver? sessionObserver = null)
    {
        mcp.WithSkillPackages(CreatePackages(config));
        mcp.WithSkills(options =>
        {
            options.ListSkillsFilters.Add(next => async (request, ct) =>
            {
                sessionObserver?.Observe(request.Server, request.JsonRpcRequest);
                var count = -1;
                try
                {
                    var result = await next(request, ct);
                    // Bundled skills stay first; user skills follow in name order on the first page only.
                    if (result is not null && request.Params?.Cursor is null && UserPackages(request.Services) is { Count: > 0 } users)
                    {
                        result.Skills ??= new List<Skill>();
                        foreach (var package in users)
                            result.Skills.Add(package.Skill.ProtocolSkill!);
                    }
                    count = result?.Skills?.Count ?? 0;
                    return result!;
                }
                finally
                {
                    McpFeatureLogging.LogSkillList(count, request.Server?.SessionId ?? "stdio", request.Server?.ClientInfo?.Name);
                }
            });
            options.GetSkillFilters.Add(next => async (request, ct) =>
            {
                sessionObserver?.Observe(request.Server, request.JsonRpcRequest);
                McpFeatureLogging.LogSkillGet(request.Params?.Uri, request.Server?.SessionId ?? "stdio", request.Server?.ClientInfo?.Name);
                // A user skill is never a registered URI; any other unknown URI keeps the SDK's not-found answer.
                if (request.MatchedPrimitive is null
                    && request.Services?.GetService<UserSkillStore>() is { } store
                    && store.TryFindBySkillUri(request.Params?.Uri, out var record))
                    return new GetSkillResult { Skill = UserSkillStore.BuildPackage(record).Skill.ProtocolSkill! };
                return await next(request, ct);
            });
        });
        mcp.WithRequestFilters(filters =>
        {
            filters.AddListResourcesFilter(next => async (request, ct) =>
            {
                var result = await next(request, ct);
                if (result is not null && request.Params?.Cursor is null && UserPackages(request.Services) is { Count: > 0 } users)
                {
                    result.Resources ??= new List<Resource>();
                    foreach (var resource in users.SelectMany(p => p.Resources))
                        result.Resources.Add(resource.ProtocolResource!);
                }
                return result!;
            });
            filters.AddReadResourceFilter(next => async (request, ct) =>
            {
                sessionObserver?.Observe(request.Server, request.JsonRpcRequest);
                var uri = request.Params?.Uri;
                McpFeatureLogging.LogSkillRead(uri, request.Server?.SessionId ?? "stdio", request.Server?.ClientInfo?.Name);
                // Same bytes as the package skills/get describes, so the client's digest check passes (rvt-mcp parity).
                if (request.Services?.GetService<UserSkillStore>() is { } store && store.TryFindBySkillUri(uri, out var record))
                    return new ReadResourceResult
                    {
                        Contents = new List<ResourceContents>
                        {
                            new TextResourceContents
                            {
                                Uri = record.SkillUri,
                                MimeType = "text/markdown",
                                Text = UserSkillStore.BuildServedSkillMarkdown(record),
                            },
                        },
                    };
                return await next(request, ct);
            });
        });
        return mcp;
    }

    // Packages for the saved user skills; a skill the MCP Skills parser refuses is left out rather than failing the list.
    private static List<McpServerSkillPackage> UserPackages(IServiceProvider? services)
    {
        var packages = new List<McpServerSkillPackage>();
        if (services?.GetService<UserSkillStore>() is not { } store) return packages;
        foreach (var record in store.ListAll())
        {
            try { packages.Add(UserSkillStore.BuildPackage(record)); }
            catch (Exception) { /* not served */ }
        }
        return packages;
    }
}
#pragma warning restore MCPEXP005
