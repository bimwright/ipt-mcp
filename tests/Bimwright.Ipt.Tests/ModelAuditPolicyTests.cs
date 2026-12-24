using System;
using System.Collections.Generic;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Ipt.Tests;

public sealed class ModelAuditPolicyTests
{
    [Theory]
    [InlineData("kUpToDateHealth", 11778, AuditSeverity.Ignore, "up_to_date")]
    [InlineData("kSuppressedHealth", 11784, AuditSeverity.Ignore, "suppressed")]
    [InlineData("kBeyondStopNodeHealth", 11785, AuditSeverity.Ignore, "beyond_stop_node")]
    [InlineData("kDriverLostHealth", 11780, AuditSeverity.Error, "driver_lost")]
    [InlineData("kInErrorHealth", 11781, AuditSeverity.Error, "in_error")]
    [InlineData("kInconsistentHealth", 11786, AuditSeverity.Error, "inconsistent")]
    [InlineData("kInvalidLimitsHealth", 11789, AuditSeverity.Error, "invalid_limits")]
    [InlineData("kCannotComputeHealth", 11783, AuditSeverity.Error, "cannot_compute")]
    [InlineData("kDeletedHealth", 11782, AuditSeverity.Error, "deleted")]
    [InlineData("kOutOfDateHealth", 11779, AuditSeverity.Warning, "out_of_date")]
    [InlineData("kRedundantHealth", 11787, AuditSeverity.Warning, "redundant")]
    [InlineData("kJointDOFLockedHealth", 11790, AuditSeverity.Warning, "joint_dof_locked")]
    [InlineData("kNewlyAddedHealth", 11788, AuditSeverity.Warning, "newly_added")]
    [InlineData("kUnknownHealth", 11777, AuditSeverity.Warning, "unknown")]
    [InlineData("kFutureStatusHealth", 99999, AuditSeverity.Warning, "unknown_99999")]
    public void ClassifyHealth_handles_all_14_inventor_values_and_unknown_values(
        string enumName, int rawValue, AuditSeverity expectedSeverity, string expectedLabel)
    {
        var byName = ModelAuditPolicy.ClassifyHealth(enumName, rawValue);
        Assert.Equal(expectedSeverity, byName.Severity);
        Assert.Equal(expectedLabel, byName.Label);

        var byRawOnly = ModelAuditPolicy.ClassifyHealth(null, rawValue);
        Assert.Equal(expectedSeverity, byRawOnly.Severity);
        Assert.Equal(expectedLabel, byRawOnly.Label);
    }

    [Theory]
    [InlineData("kFullyConstrainedConstraintStatus", 51713, AuditSeverity.Ignore, "fully_constrained")]
    [InlineData("kUnderConstrainedConstraintStatus", 51714, AuditSeverity.Warning, "under_constrained")]
    [InlineData("kOverConstrainedConstraintStatus", 51715, AuditSeverity.Warning, "over_constrained")]
    [InlineData("kUnknownConstraintStatus", 51716, AuditSeverity.Warning, "unknown")]
    [InlineData("kFutureConstraintStatus", 88888, AuditSeverity.Warning, "unknown_88888")]
    public void ClassifySketchConstraintStatus_handles_all_values_and_unknown(
        string enumName, int rawValue, AuditSeverity expectedSeverity, string expectedLabel)
    {
        var byName = ModelAuditPolicy.ClassifySketchConstraintStatus(enumName, rawValue);
        Assert.Equal(expectedSeverity, byName.Severity);
        Assert.Equal(expectedLabel, byName.Label);

        var byRaw = ModelAuditPolicy.ClassifySketchConstraintStatus(null, rawValue);
        Assert.Equal(expectedSeverity, byRaw.Severity);
        Assert.Equal(expectedLabel, byRaw.Label);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "clean", true)]
    [InlineData(0, 2, 0, 0, "warnings", true)]
    [InlineData(0, 0, 1, 0, "incomplete", false)]
    [InlineData(0, 3, 1, 0, "incomplete", false)]
    [InlineData(0, 0, 0, 1, "incomplete", false)]
    [InlineData(0, 2, 0, 2, "incomplete", false)]
    [InlineData(1, 0, 0, 0, "errors", true)]
    [InlineData(1, 2, 0, 0, "errors", true)]
    [InlineData(1, 0, 1, 0, "errors", false)]
    [InlineData(1, 0, 0, 1, "errors", false)]
    public void ComputeStatus_enforces_priority_and_never_returns_clean_when_incomplete_or_unreadable(
        int errors, int warnings, int unreadable, int notFinished, string expectedStatus, bool expectedComplete)
    {
        var (status, complete) = ModelAuditPolicy.ComputeStatus(errors, warnings, unreadable, notFinished);
        Assert.Equal(expectedStatus, status);
        Assert.Equal(expectedComplete, complete);
        if (unreadable > 0 || notFinished > 0)
        {
            Assert.NotEqual("clean", status);
            Assert.False(complete);
        }
    }

    [Fact]
    public void TryParse_defaults_to_five_checks_in_cheap_to_expensive_order_without_sketches()
    {
        Assert.True(ModelAuditPolicy.TryParse(new JObject(), out var opt, out var err));
        Assert.Null(err);
        Assert.Null(opt.Document);
        Assert.Null(opt.RootDir);
        Assert.False(opt.IncludeMass);
        Assert.Equal(50, opt.MaxItems);
        Assert.Equal(new[] { "documents", "references", "constraints", "dof", "features" }, opt.Checks);
        Assert.DoesNotContain("sketches", opt.Checks);
    }

    [Fact]
    public void TryParse_deduplicates_and_reorders_checks_and_accepts_sketches_and_bounds()
    {
        var p = JObject.Parse("""
        {
          "document": "VALVE.iam",
          "checks": ["SKETCHES", "features", "references", "features"],
          "root_dir": "D:\\Work\\ProjectA",
          "include_mass": true,
          "max_items": 500
        }
        """);
        Assert.True(ModelAuditPolicy.TryParse(p, out var opt, out var err));
        Assert.Null(err);
        Assert.Equal("VALVE.iam", opt.Document);
        Assert.Equal(new[] { "references", "features", "sketches" }, opt.Checks);
        Assert.Equal(@"D:\Work\ProjectA", opt.RootDir);
        Assert.True(opt.IncludeMass);
        Assert.Equal(500, opt.MaxItems);

        Assert.True(ModelAuditPolicy.TryParse(new JObject { ["max_items"] = 1 }, out var minOpt, out _));
        Assert.Equal(1, minOpt.MaxItems);

        Assert.True(ModelAuditPolicy.TryParse(new JObject { ["root_dir"] = @"\\fileserver\cad\proj" }, out var uncOpt, out _));
        Assert.Equal(@"\\fileserver\cad\proj", uncOpt.RootDir);
    }

    [Theory]
    [InlineData("{\"checks\":[]}", "non-empty")]
    [InlineData("{\"checks\":[\"bogus\"]}", "unknown check")]
    [InlineData("{\"checks\":[123]}", "only strings")]
    [InlineData("{\"checks\":\"references\"}", "array")]
    [InlineData("{\"root_dir\":\"relative\\\\path\"}", "absolute")]
    [InlineData("{\"root_dir\":\"C:relative\"}", "absolute")]
    [InlineData("{\"root_dir\":\"\\\\rooted\"}", "absolute")]
    [InlineData("{\"root_dir\":\"\\\\\\\\onlyserver\"}", "absolute")]
    [InlineData("{\"root_dir\":\"\"}", "absolute")]
    [InlineData("{\"root_dir\":\"D:\\\\work\",\"checks\":[\"constraints\"]}", "references")]
    [InlineData("{\"max_items\":0}", "between 1 and 500")]
    [InlineData("{\"max_items\":-5}", "between 1 and 500")]
    [InlineData("{\"max_items\":501}", "between 1 and 500")]
    [InlineData("{\"max_items\":12.5}", "integer")]
    [InlineData("{\"include_mass\":\"yes\"}", "boolean")]
    [InlineData("{\"document\":42}", "string")]
    public void TryParse_rejects_invalid_arguments_with_actionable_errors(string json, string expectedSnippet)
    {
        Assert.False(ModelAuditPolicy.TryParse(JObject.Parse(json), out _, out var error));
        Assert.NotNull(error);
        Assert.Contains(expectedSnippet, error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PartitionApplicableChecks_marks_constraints_and_dof_not_applicable_for_parts()
    {
        ModelAuditPolicy.PartitionApplicableChecks(ModelAuditPolicy.AllChecks, isAssembly: false,
            out var partApplicable, out var partNotApplicable);
        Assert.Equal(new[] { "documents", "references", "features", "sketches" }, partApplicable);
        Assert.Equal(new[] { "constraints", "dof" }, partNotApplicable);

        ModelAuditPolicy.PartitionApplicableChecks(ModelAuditPolicy.AllChecks, isAssembly: true,
            out var asmApplicable, out var asmNotApplicable);
        Assert.Equal(ModelAuditPolicy.AllChecks, asmApplicable);
        Assert.Empty(asmNotApplicable);
    }

    [Fact]
    public void AuditCheckAccumulator_caps_items_marks_truncated_and_preserves_full_counts()
    {
        var acc = new AuditCheckAccumulator(maxItems: 2);
        acc.AddError(new JObject { ["name"] = "E1" });
        acc.AddWarning(new JObject { ["name"] = "W1" });
        Assert.False(acc.Truncated);
        Assert.Null(acc.ToJson()["truncated"]);

        acc.AddError(new JObject { ["name"] = "E2" });
        acc.RecordUnreadable();
        var json = acc.ToJson();
        Assert.True(acc.Truncated);
        Assert.True(json.Value<bool>("truncated"));
        Assert.Equal(2, json.Value<int>("errors"));
        Assert.Equal(1, json.Value<int>("warnings"));
        Assert.Equal(1, json.Value<int>("unreadable"));
        Assert.Equal(2, ((JArray)json["items"]!).Count);
    }

    [Fact]
    public void ComputeStopDeadline_reserves_headroom_and_stops_immediately_on_tiny_budgets()
    {
        var start = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
        Assert.Null(ModelAuditPolicy.ComputeStopDeadline(null, start));

        // 30 s budget reserves 1.5 s cap
        var stop30 = ModelAuditPolicy.ComputeStopDeadline(start.AddSeconds(30), start);
        Assert.Equal(start.AddMilliseconds(28500), stop30);
        Assert.False(ModelAuditPolicy.IsPastDeadline(stop30, start.AddSeconds(28)));
        Assert.True(ModelAuditPolicy.IsPastDeadline(stop30, start.AddMilliseconds(28500)));

        // 2 s budget reserves 15% = 300 ms
        var stop2 = ModelAuditPolicy.ComputeStopDeadline(start.AddSeconds(2), start);
        Assert.Equal(start.AddMilliseconds(1700), stop2);

        // 100 ms budget stops immediately
        var stopTiny = ModelAuditPolicy.ComputeStopDeadline(start.AddMilliseconds(100), start);
        Assert.Equal(start, stopTiny);
        Assert.True(ModelAuditPolicy.IsPastDeadline(stopTiny, start));
    }

    [Fact]
    public void BuildSummary_describes_clean_issues_incomplete_and_requires_update()
    {
        var clean = new Dictionary<string, AuditCheckAccumulator>
        {
            [ModelAuditPolicy.CheckDocuments] = new(50),
        };
        Assert.Equal("Clean: no errors or warnings",
            ModelAuditPolicy.BuildSummary("clean", clean, Array.Empty<string>(), requiresUpdate: false));

        var withIssues = new Dictionary<string, AuditCheckAccumulator>
        {
            [ModelAuditPolicy.CheckConstraints] = new(50),
            [ModelAuditPolicy.CheckDof] = new(50),
            [ModelAuditPolicy.CheckDocuments] = new(50),
        };
        withIssues[ModelAuditPolicy.CheckConstraints].AddError(new JObject { ["name"] = "Mate:1" });
        withIssues[ModelAuditPolicy.CheckDof].AddWarning(new JObject { ["occurrence"] = "PIN:1" });
        withIssues[ModelAuditPolicy.CheckDocuments].AddWarning(new JObject { ["issue"] = "requires_update" });

        var summary = ModelAuditPolicy.BuildSummary("errors", withIssues, new[] { "features" }, requiresUpdate: true);
        Assert.Contains("1 error", summary);
        Assert.Contains("2 warnings", summary);
        Assert.Contains("1 sick constraint", summary);
        Assert.Contains("1 free occurrence", summary);
        Assert.Contains("not finished: features", summary);
        Assert.Contains("requires update", summary);
    }

    [Fact]
    public void ResponseSizePolicyCatalog_provides_narrowing_hint_for_audit_model()
    {
        var hint = ResponseSizePolicyCatalog.GetNarrowingHint("audit_model");
        Assert.Contains("max_items", hint);
        Assert.Contains("checks", hint);
    }
}
