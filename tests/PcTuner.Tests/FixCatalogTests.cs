using System.IO;
using System.Text.RegularExpressions;
using PcTuner.Core.Fixes;

namespace PcTuner.Tests;

/// <summary>
/// The catalog is text and data that people will act on, so its rules are tested like code: what PcTuner
/// may apply itself stays inside the user's own settings, and nothing in it tells anyone to switch off a
/// security feature.
/// </summary>
public class FixCatalogTests
{
    private static readonly FixCatalog Catalog = FixCatalog.Default;
    private static IEnumerable<FixDefinition> Applicable => Catalog.Fixes.Where(f => !f.AdviceOnly);

    public static TheoryData<string> Ids => [.. Catalog.Fixes.Select(f => f.Id)];

    [Fact]
    public void Ids_are_unique_and_the_applicable_set_is_the_two_the_research_supports()
    {
        Assert.Equal(Catalog.Fixes.Count, Catalog.Fixes.Select(f => f.Id).Distinct().Count());
        Assert.Equal(["game-mode-on", "leave-power-saver"], Applicable.Select(f => f.Id));
        Assert.Empty(Catalog.Fixes.Select(f => f.Id).Intersect(Catalog.Rejected.Select(r => r.Id)));
        Assert.Same(Catalog.Fixes[0], Catalog.Find("game-mode-on"));
        Assert.Null(Catalog.Find("nope"));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_entry_says_what_why_when_not_the_risk_how_to_undo_and_where_it_came_from(string id)
    {
        var fix = Catalog.Find(id)!;

        Assert.All(new[] { fix.Title, fix.What, fix.Why, fix.WhenItDoesNotHelp, fix.Risk, fix.HowToUndo, fix.Source },
            text => Assert.False(string.IsNullOrWhiteSpace(text)));
        Assert.True(fix.Why.Length >= 80, "a Why that short cannot carry a measurement and its caveats");

        // The reference must name a real file of the research.
        string root = RepositoryRoot();
        var files = Regex.Matches(fix.Source, @"(research_notes|reports)/[^;(]+\.md").Select(m => m.Value.Trim()).ToList();
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.True(File.Exists(Path.Combine(root, f)), $"{id}: {f} does not exist"));
    }

    [Fact]
    public void Every_applicable_fix_is_reversible_unelevated_and_stays_inside_the_users_own_settings()
    {
        foreach (var fix in Applicable)
        {
            Assert.True(fix.Reversible);
            Assert.False(fix.NeedsElevation);
            Assert.False(fix.NeedsRestart);
            Assert.Empty(fix.ManualSteps);
            Assert.NotEmpty(fix.Steps);

            foreach (var step in fix.Steps)
            {
                Assert.Contains(step.Kind, new[] { FixStepKind.UserRegistryValue, FixStepKind.PowerScheme });
                Assert.NotEmpty(step.ChangeWhen);
                Assert.DoesNotContain(step.SetTo, step.ChangeWhen);
                Assert.DoesNotContain(SettingValue.Missing, step.ChangeWhen); // the built-in fixes never create a value
                Assert.NotEqual(SettingKind.Other, step.SetTo.Kind);

                if (step.Kind == FixStepKind.PowerScheme)
                {
                    Assert.NotNull(step.SetTo.AsScheme);
                    Assert.Equal("Active power plan", step.Location);
                    continue;
                }

                Assert.StartsWith(@"HKCU\Software\", step.Location);
                Assert.NotEmpty(step.Name);
                Assert.DoesNotMatch(@"(?i)^(HKLM|HKEY_|SYSTEM\\|\\)", step.Key);
                Assert.DoesNotContain("Policies", step.Key, StringComparison.OrdinalIgnoreCase);
                FixTargetRules.CheckWritable(step.Key); // does not throw
            }
        }
    }

    [Fact]
    public void Every_applicable_fix_has_undo_steps_and_undoes_exactly_on_a_fake_pc()
    {
        var pc = new FakeFixTarget { ActiveScheme = PowerSchemes.PowerSaver };
        pc.SetUser(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", SettingValue.Dword(0));
        string start = pc.Snapshot();
        string folder = Path.Combine(Path.GetTempPath(), "pctuner-fix-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new FixEngine(pc, new FixJournal(Path.Combine(folder, "fixes.json")));

            foreach (var fix in Applicable)
            {
                var proposal = engine.Propose().Single(p => p.Fix.Id == fix.Id);
                Assert.True(proposal.Applicable, fix.Id);
                Assert.NotEmpty(proposal.Steps);
                Assert.Equal(proposal.Steps.Count, proposal.UndoSteps.Count);
                Assert.True(engine.Apply(fix.Id).Success, fix.Id);
            }

            Assert.NotEqual(start, pc.Snapshot());
            Assert.All(engine.History, e => Assert.True(engine.Undo(e.Id).Success));
            Assert.Equal(start, pc.Snapshot());
            Assert.DoesNotContain(pc.Calls, c => c.Contains("HKLM") && !c.StartsWith("read"));
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Advice_has_steps_to_follow_and_nothing_to_apply_and_anything_needing_an_administrator_is_advice()
    {
        foreach (var fix in Catalog.Fixes.Where(f => f.AdviceOnly))
        {
            Assert.NotEmpty(fix.ManualSteps);
            Assert.Empty(fix.Steps);
        }
        Assert.All(Catalog.Fixes.Where(f => f.NeedsElevation), f => Assert.True(f.AdviceOnly, f.Id));
    }

    /// <summary>
    /// No title, description or step may tell the user to switch off a security feature. The check covers
    /// what a user would act on; the reasons in the "will not do" list name these features on purpose.
    /// </summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public void No_entry_advises_switching_off_a_security_feature(string id)
    {
        var fix = Catalog.Find(id)!;
        string acted = string.Join("\n", [fix.Title, fix.What, fix.HowToUndo, .. fix.ManualSteps]);
        string all = string.Join("\n", [acted, fix.Why, fix.WhenItDoesNotHelp, fix.Risk]);

        const string features = @"(defender|antivirus|real-?time protection|memory integrity|core isolation|hvci|vbs|virtuali[sz]ation-based|"
                                + @"uac|user account control|smart app control|smartscreen|firewall|secure boot|tpm|bitlocker|mitigation|windows update|tamper protection)";
        const string off = @"(disabl\w*|turn\w*\s+off|switch\w*\s+off|remov\w*|uninstall\w*|exclu\w*|suspend\w*|bypass\w*|block\w*|stop\w*)";

        Assert.DoesNotMatch($@"(?i){off}\W+(\w+\W+){{0,4}}{features}", all);
        Assert.DoesNotMatch($@"(?i){features}\W+(\w+\W+){{0,3}}(off|disabled)\b", all);
        Assert.DoesNotMatch(@"(?i)\b(Set-MpPreference|Add-MpPreference|FeatureSettingsOverride|EnableLUA|HypervisorEnforcedCodeIntegrity|DisableAntiSpyware)\b", all);

        // Nothing a user acts on reaches for the tools the research rules out.
        Assert.DoesNotMatch(@"(?i)\b(regedit|reg add|reg delete|sc config|sc stop|taskkill|Stop-Process|Remove-AppxPackage|Set-Service|powercfg\s+[-/]attributes)\b", acted);
    }

    [Fact]
    public void The_will_not_do_list_gives_a_reason_and_a_source_for_each_and_covers_the_security_features()
    {
        Assert.True(Catalog.Rejected.Count >= 15);
        Assert.Equal(Catalog.Rejected.Count, Catalog.Rejected.Select(r => r.Id).Distinct().Count());
        string root = RepositoryRoot();
        foreach (var rejected in Catalog.Rejected)
        {
            Assert.False(string.IsNullOrWhiteSpace(rejected.Title));
            Assert.True(rejected.Reason.Length >= 40, rejected.Id);
            var files = Regex.Matches(rejected.Source, @"(research_notes|reports)/[^;(]+\.md").Select(m => m.Value.Trim()).ToList();
            Assert.NotEmpty(files);
            Assert.All(files, f => Assert.True(File.Exists(Path.Combine(root, f)), $"{rejected.Id}: {f} does not exist"));
        }

        string titles = string.Join("\n", Catalog.Rejected.Select(r => r.Title));
        foreach (string feature in new[] { "Memory integrity", "Defender", "mitigations", "UAC", "Windows Update" })
            Assert.Contains(feature, titles);
    }

    [Theory]
    [InlineData(@"Software\Policies\Microsoft\Windows")]
    [InlineData(@"\software\policies\x")]
    [InlineData(@"Software\Microsoft\Windows\CurrentVersion\Policies\System")]
    [InlineData("")]
    public void Policy_keys_are_refused_by_the_shared_rule(string key) =>
        Assert.Throws<FixTargetException>(() => FixTargetRules.CheckWritable(key));

    [Fact]
    public void Values_display_plainly()
    {
        Assert.Equal("(not set)", SettingValue.Missing.Display());
        Assert.Equal("1", SettingValue.Dword(1).Display());
        Assert.Equal("\"on\"", SettingValue.Text("on").Display());
        Assert.Equal("Balanced", SettingValue.Scheme(PowerSchemes.Balanced).Display());
        Assert.Equal("Power saver", SettingValue.Scheme(PowerSchemes.PowerSaver).Display());
        Assert.StartsWith("a custom plan (", SettingValue.Scheme(Guid.NewGuid()).Display());
        Assert.Equal("(Binary)", SettingValue.Other("Binary").Display());
        Assert.NotEqual(SettingValue.Dword(1), SettingValue.Text("1")); // a number and a text never count as the same value
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "research_notes"))) return dir.FullName;
        throw new InvalidOperationException("the repository root was not found above the test folder");
    }
}
