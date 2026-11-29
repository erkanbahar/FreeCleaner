using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using FreeCleaner.Models;
using FreeCleaner.Services;
using FreeCleaner.ViewModels;
using Xunit;

namespace FreeCleaner.Tests;

public class V53UpgradesTests
{
    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "FreeCleaner.slnx")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Repository root (FreeCleaner.slnx) not found.");
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"FreeCleanerV53_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void AppUpdateServiceV53_SelectPortableReleaseAsset_RespectsArm64AndX64Architectures()
    {
        const string releaseJson = """
        {
          "assets": [
            { "name": "FreeCleaner-Setup-win-x64-v5.3.0.exe", "browser_download_url": "https://github.com/erkanbahar/FreeCleaner/releases/download/v5.3.0/FreeCleaner-Setup-win-x64-v5.3.0.exe" },
            { "name": "FreeCleaner-Portable-win-arm64-v5.3.0.zip", "browser_download_url": "https://github.com/erkanbahar/FreeCleaner/releases/download/v5.3.0/FreeCleaner-Portable-win-arm64-v5.3.0.zip", "digest": "sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" },
            { "name": "FreeCleaner-Portable-win-x64-v5.3.0.zip", "browser_download_url": "https://github.com/erkanbahar/FreeCleaner/releases/download/v5.3.0/FreeCleaner-Portable-win-x64-v5.3.0.zip", "digest": "sha256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB" },
            { "name": "FreeCleaner.exe", "browser_download_url": "https://github.com/erkanbahar/FreeCleaner/releases/download/v5.3.0/FreeCleaner.exe", "digest": "sha256:CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC" },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/erkanbahar/FreeCleaner/releases/download/v5.3.0/SHA256SUMS.txt" }
          ]
        }
        """;

        using JsonDocument doc = JsonDocument.Parse(releaseJson);

        var arm64 = AppUpdateService.SelectPortableReleaseAsset(
            doc.RootElement,
            preferUsbPortable: false,
            targetArchitecture: Architecture.Arm64);
        Assert.Equal("FreeCleaner-Portable-win-arm64-v5.3.0.zip", arm64.AssetName);
        Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", arm64.ExpectedSha);
        Assert.EndsWith("SHA256SUMS.txt", arm64.ChecksumsUrl, StringComparison.Ordinal);

        var x64 = AppUpdateService.SelectPortableReleaseAsset(
            doc.RootElement,
            preferUsbPortable: false,
            targetArchitecture: Architecture.X64);
        Assert.Equal("FreeCleaner.exe", x64.AssetName);
        Assert.Equal("cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc", x64.ExpectedSha);

        const string sumsText =
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  FreeCleaner-Portable-win-arm64-v5.3.0.zip\n" +
            "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc  FreeCleaner.exe\n";
        Assert.Equal(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            AppUpdateService.ParseSha256SumsText(sumsText, "FreeCleaner-Portable-win-arm64-v5.3.0.zip"));
        Assert.Equal(
            "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
            AppUpdateService.ParseSha256SumsText(sumsText, "FreeCleaner.exe"));
    }

    [Theory]
    [InlineData(32, DeleteFailureKind.InUse)]
    [InlineData(33, DeleteFailureKind.InUse)]
    [InlineData(5, DeleteFailureKind.AccessDenied)]
    [InlineData(120, DeleteFailureKind.AccessDenied)]
    [InlineData(1223, DeleteFailureKind.Other)]
    [InlineData(-1, DeleteFailureKind.Other)]
    public void CleanerEngineV53_ClassifyShellDeleteError_MapsExpectedKinds(int errorCode, DeleteFailureKind expected)
    {
        Assert.Equal(expected, CleanerEngine.ClassifyShellDeleteError(errorCode));
    }

    [Fact]
    public void CleanerEngineV53_IsSafeEmptySubdirectoryToDelete_AndDynamicCommonAppDataRule()
    {
        string root = NewTempDir();
        try
        {
            string oldEmpty = Path.Combine(root, "OldEmpty");
            string freshEmpty = Path.Combine(root, "FreshEmpty");
            string withFile = Path.Combine(root, "NonEmpty");
            Directory.CreateDirectory(oldEmpty);
            Directory.CreateDirectory(freshEmpty);
            Directory.CreateDirectory(withFile);
            File.WriteAllText(Path.Combine(withFile, "keep.txt"), "data");

            DateTime now = DateTime.Now;
            Directory.SetLastWriteTime(oldEmpty, now.AddDays(-2));
            Directory.SetLastWriteTime(freshEmpty, now.AddMinutes(-5));

            Assert.True(CleanerEngine.IsSafeEmptySubdirectoryToDelete(oldEmpty, TimeSpan.FromHours(24), now));
            Assert.False(CleanerEngine.IsSafeEmptySubdirectoryToDelete(freshEmpty, TimeSpan.FromHours(24), now));
            Assert.True(CleanerEngine.IsSafeEmptySubdirectoryToDelete(freshEmpty, TimeSpan.Zero, now));
            Assert.False(CleanerEngine.IsSafeEmptySubdirectoryToDelete(withFile, TimeSpan.Zero, now));
            Assert.False(CleanerEngine.IsSafeEmptySubdirectoryToDelete(Path.Combine(root, "Missing"), TimeSpan.Zero, now));

            var werRule = CleanerEngine.GetDefaultRules().Single(r => r.Id == "sys_crash_dumps");
            string expectedWer = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Microsoft",
                "Windows",
                "WER");
            Assert.Contains(werRule.Targets, t => string.Equals(t.BasePath, expectedWer, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CleanupPlanSummaryV53_UsesProperEnglishSingularAndPlural()
    {
        var singleItem = new[]
        {
            new ScannedFileItem
            {
                RuleId = "r1",
                RuleName = "SingleRule",
                Category = "Test",
                FullPath = @"C:\x\one.tmp",
                FileName = "one.tmp",
                SizeBytes = 1024,
                LastModified = DateTime.Now
            }
        };

        string plan = CleanupPlanSummary.Describe(singleItem, useRecycleBin: true, language: "en-US");
        Assert.Contains("(1 file)", plan, StringComparison.Ordinal);

        string skipped = CleanupPlanSummary.DescribeSkipped(
            new CleanSummaryResult { SkippedFilesCount = 3, InUseCount = 1, AccessDeniedCount = 1 },
            "en-US");
        Assert.Equal("1 file in use • 1 file needs administrator rights • 1 file skipped", skipped);

        var notes = new AnalysisNotes { SkippedRecentTempFiles = 1, SkippedRecentTempBytes = 512 };
        notes.SkippedAdminOnlyPaths.Add(@"C:\Windows\Temp");
        string notesText = CleanupPlanSummary.DescribeAnalysisNotes(notes, "en-US");
        Assert.Contains("1 temp file written in the last 24 hours", notesText, StringComparison.Ordinal);
        Assert.Contains("1 system folder was not scanned", notesText, StringComparison.Ordinal);
    }

    [Fact]
    public void MainViewModelV53_RememberLastSection_RestoresOnStartup_AndObserveBackgroundTaskLogsFaults()
    {
        string tempDataRoot = NewTempDir();
        Exception? threadException = null;
        var staThread = new Thread(() =>
        {
            try
            {
                using (LocalizationService.BeginScopedLanguage("tr-TR"))
                using (AppStoragePathsService.BeginScopedDataDirectory(tempDataRoot))
                {
                    using (var vm1 = new MainViewModel(new UnattendedDialogService()))
                    {
                        Assert.False(vm1.RememberLastSection);
                        vm1.RememberLastSection = true;
                        vm1.ActiveSection = "Shredder";

                        CleanerConfigData persisted = ExclusionAndSettingsService.Load();
                        Assert.True(persisted.RememberLastSection);
                        Assert.Equal("Shredder", persisted.LastActiveSection);
                    }

                    using (var vm2 = new MainViewModel(new UnattendedDialogService()))
                    {
                        Assert.True(vm2.RememberLastSection);
                        Assert.Equal("Shredder", vm2.ActiveSection);

                        vm2.ObserveBackgroundTask(
                            Task.FromException(new InvalidOperationException("Simulated background failure")),
                            "V53Test");
                        vm2.ObserveBackgroundTask(
                            Task.FromCanceled(new CancellationToken(canceled: true)),
                            "V53CanceledTest");
                    }

                    // Allow ContinueWith(OnlyOnFaulted) on TaskScheduler.Default to flush.
                    Thread.Sleep(250);
                    IReadOnlyList<string> logEntries = ErrorLogService.ReadRecentEntries(50);
                    Assert.Contains(logEntries, line => line.Contains("NavLazyLoad:V53Test", StringComparison.Ordinal));
                    Assert.DoesNotContain(logEntries, line => line.Contains("NavLazyLoad:V53CanceledTest", StringComparison.Ordinal));
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });

        try
        {
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            Assert.True(staThread.Join(TimeSpan.FromSeconds(20)), "STA ViewModel test timed out.");
            if (threadException is not null)
                throw new Xunit.Sdk.XunitException($"STA ViewModel test threw exception: {threadException}");
        }
        finally
        {
            try
            {
                Directory.Delete(tempDataRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best effort cleanup.
            }
        }
    }

    [Fact]
    public void SmokeTestRunnerV53_PrepareIsolatedDataDirectory_DisablesOnboardingAndStartupUpdateCheck()
    {
        string prevOverride = Path.Combine(NewTempDir(), "prev");
        string reportDir = NewTempDir();
        try
        {
            var opts = new SmokeTestOptions(true, reportDir, Screenshots: false);
            string isolated = SmokeTestRunner.PrepareIsolatedDataDirectory(opts);
            Assert.True(Directory.Exists(isolated));

            using (AppStoragePathsService.BeginScopedDataDirectory(isolated))
            {
                CleanerConfigData cfg = ExclusionAndSettingsService.Load();
                Assert.True(cfg.HasCompletedOnboarding);
                Assert.False(cfg.AutoCheckUpdatesOnStartup);
            }
        }
        finally
        {
            AppStoragePathsService.SetProcessDataDirectoryOverride(null);
            Directory.Delete(reportDir, recursive: true);
            string? parent = Directory.GetParent(prevOverride)?.FullName;
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void SystemBoosterAndReportV53_ExportDiagnosticReports_WritesJsonAndHtml_AndReadsTopProcesses()
    {
        string tempDataRoot = NewTempDir();
        try
        {
            using (AppStoragePathsService.BeginScopedDataDirectory(tempDataRoot))
            {
                var metrics = new SystemMetricsSnapshot(
                    OsName: "Windows 11",
                    CpuArchitecture: "X64",
                    DotNetVersion: ".NET 10",
                    DriveName: "C:\\",
                    DriveTotalBytes: 500_000_000_000,
                    DriveFreeBytes: 200_000_000_000,
                    DriveUsedPercent: 60.0,
                    RamTotalBytes: 32_000_000_000,
                    RamAvailableBytes: 16_000_000_000,
                    RamUsedPercent: 50.0);

                var rules = new[]
                {
                    new CleanerRule
                    {
                        Id = "sys_user_temp",
                        Name = "User Temp",
                        Category = "System",
                        Description = "Temp files",
                        IconGlyph = "\uE74D",
                        Group = RuleGroup.System,
                        DetectedFileCount = 4,
                        DetectedSizeBytes = 2048
                    }
                };

                var (htmlPath, jsonPath) = SystemBoosterAndReportService.ExportDiagnosticReports(
                    metrics,
                    rules,
                    totalFreedBytes: 2048,
                    totalDeletedFiles: 4,
                    logs: ["[TAMAMLANDI] Test"],
                    healthScore: 92,
                    healthBadge: "A+");

                Assert.True(File.Exists(htmlPath));
                Assert.True(File.Exists(jsonPath));

                string html = File.ReadAllText(htmlPath, Encoding.UTF8);
                string json = File.ReadAllText(jsonPath, Encoding.UTF8);
                Assert.Contains("<svg", html, StringComparison.Ordinal);
                Assert.Contains("5.3.0", json, StringComparison.Ordinal);

                var topProcs = SystemBoosterAndReportService.GetTopMemoryProcesses(5);
                Assert.NotNull(topProcs);
                Assert.True(topProcs.Count <= 5);
                for (int i = 1; i < topProcs.Count; i++)
                    Assert.True(topProcs[i - 1].WorkingSetBytes >= topProcs[i].WorkingSetBytes);
            }
        }
        finally
        {
            Directory.Delete(tempDataRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PrivacyAndNetworkShieldV53_FolderSpaceBreakdown_AndPrivacyCategories_WorkAccurately()
    {
        var categories = PrivacyAndNetworkShieldService.GetPrivacyCategories();
        Assert.NotEmpty(categories);
        Assert.Equal(categories.Count, categories.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());

        string tempRoot = NewTempDir();
        try
        {
            string largeSub = Path.Combine(tempRoot, "LargeFolder");
            string smallSub = Path.Combine(tempRoot, "SmallFolder");
            Directory.CreateDirectory(largeSub);
            Directory.CreateDirectory(smallSub);
            await File.WriteAllBytesAsync(Path.Combine(tempRoot, "root.bin"), new byte[1000]);
            await File.WriteAllBytesAsync(Path.Combine(largeSub, "big.bin"), new byte[6000]);
            await File.WriteAllBytesAsync(Path.Combine(smallSub, "tiny.bin"), new byte[3000]);

            var breakdown = await PrivacyAndNetworkShieldService.AnalyzeFolderSpaceBreakdownAsync(tempRoot);
            Assert.Equal(3, breakdown.Count);
            Assert.Equal("LargeFolder", breakdown[0].FolderName);
            double sumPct = breakdown.Sum(b => b.PercentageOfParent);
            Assert.InRange(sumPct, 99.5, 100.5);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void RegistryCleanerV53_ExportBackupFile_CreatesValidReg5Backup_AndUpdatesLatestBackup()
    {
        string tempDataRoot = NewTempDir();
        try
        {
            using (AppStoragePathsService.BeginScopedDataDirectory(tempDataRoot))
            {
                Assert.Throws<InvalidOperationException>(() => RegistryCleanerService.ExportBackupFile([]));

                var issue = new RegistryIssueItem
                {
                    Category = "Environment",
                    KeyPath = @"HKEY_CURRENT_USER\Environment",
                    ValueName = "TEMP",
                    ProblemDescription = "Read-only backup test",
                    MissingTarget = string.Empty,
                    IsCurrentUser = true,
                    SubKeyPath = "Environment"
                };

                string backupPath = RegistryCleanerService.ExportBackupFile([issue]);
                Assert.True(File.Exists(backupPath));
                string content = File.ReadAllText(backupPath, Encoding.Unicode);
                Assert.Contains("Windows Registry Editor Version 5.00", content, StringComparison.Ordinal);
                Assert.Contains("[HKEY_CURRENT_USER\\Environment]", content, StringComparison.Ordinal);
                Assert.Equal(backupPath, RegistryCleanerService.GetLatestBackupFile());
            }
        }
        finally
        {
            Directory.Delete(tempDataRoot, recursive: true);
        }
    }

    [Fact]
    public void Architecture_V53_ReleaseWorkflow_WingetArm64_TopBarBackForward_ActiveDot_ObserveBackgroundTask_AndBlockingSmokeTest()
    {
        string repoRoot = FindRepoRoot();
        Assert.Equal("5.3.0", AppUpdateService.CurrentVersion);

        string releaseYml = File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "release.yml"), Encoding.UTF8);
        Assert.Contains("Resolve-IsccPath", releaseYml, StringComparison.Ordinal);
        Assert.DoesNotContain("/O..\\", releaseYml, StringComparison.Ordinal);
        Assert.Contains("REPLACE_WITH_ARM64_ZIP_SHA256", releaseYml, StringComparison.Ordinal);

        string installerYaml = File.ReadAllText(
            Path.Combine(repoRoot, "installer", "winget", "ErkanBahar.FreeCleanerPro.installer.yaml"),
            Encoding.UTF8);
        Assert.Contains("Architecture: arm64", installerYaml, StringComparison.Ordinal);
        Assert.Contains("NestedInstallerType: portable", installerYaml, StringComparison.Ordinal);
        Assert.Contains("REPLACE_WITH_ARM64_ZIP_SHA256", installerYaml, StringComparison.Ordinal);

        string privacyTxtPath = Path.Combine(repoRoot, "installer", "PRIVACY.txt");
        Assert.True(File.Exists(privacyTxtPath));
        string iss = File.ReadAllText(Path.Combine(repoRoot, "installer", "FreeCleaner.iss"), Encoding.UTF8);
        Assert.Contains("InfoBeforeFile=PRIVACY.txt", iss, StringComparison.Ordinal);

        string mainXaml = File.ReadAllText(Path.Combine(repoRoot, "FreeCleaner", "MainWindow.xaml"), Encoding.UTF8);
        Assert.Contains("NavigateBackCommand", mainXaml, StringComparison.Ordinal);
        Assert.Contains("NavigateForwardCommand", mainXaml, StringComparison.Ordinal);

        string appXaml = File.ReadAllText(Path.Combine(repoRoot, "FreeCleaner", "App.xaml"), Encoding.UTF8);
        Assert.Contains("ActiveSectionDot", appXaml, StringComparison.Ordinal);

        string navVm = File.ReadAllText(
            Path.Combine(repoRoot, "FreeCleaner", "ViewModels", "MainViewModel.Navigation.cs"),
            Encoding.UTF8);
        Assert.Contains("ObserveBackgroundTask(", navVm, StringComparison.Ordinal);
        Assert.Equal(0, Regex.Count(navVm, @"_\s*=\s*(?:Load|Run|Tick)[A-Za-z0-9_]*Async\("));

        string settingsXaml = File.ReadAllText(
            Path.Combine(repoRoot, "FreeCleaner", "Views", "SettingsView.xaml"),
            Encoding.UTF8);
        Assert.Contains("RememberLastSection", settingsXaml, StringComparison.Ordinal);

        foreach (string key in new[] { "Loc_NavBackTip", "Loc_NavForwardTip", "Loc_SettingsRememberSectionCheck" })
        {
            string tr = LocalizationService.Get(key, "tr-TR");
            string en = LocalizationService.Get(key, "en-US");
            Assert.False(string.IsNullOrWhiteSpace(tr), key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.NotEqual(key, tr);
            Assert.NotEqual(key, en);
        }

        string ciYml = File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "dotnet-ci.yml"), Encoding.UTF8);
        Assert.DoesNotContain("continue-on-error: true", ciYml, StringComparison.Ordinal);
        Match floorMatch = Regex.Match(ciYml, @"\$minLineCoverage\s*=\s*(\d+(?:\.\d+)?)");
        Assert.True(floorMatch.Success);
        double floor = double.Parse(floorMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(floor >= 40.0, $"Expected CI coverage floor >= 40.0, found {floor}");
    }
}
