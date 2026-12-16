using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.Application.ImportProfiles;
using YAT.app.ImportProfiles;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class ImportProfileBuilderRedesignTests : IDisposable
{
    private readonly string _tempDir;

    public ImportProfileBuilderRedesignTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ui06-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static ImportProfile CreateExistingProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "UI06_Existing_Profile",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv"],
            Mode = FilenameRuleMode.Structured,
            SegmentDelimiters = ['_'],
            LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
            TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
            Retest = new FilenameRetestRule
            {
                RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                RetestMarker = "R",
                RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 1, Marker = "R" }
            },
            FilePart = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 }
        },
        StructureRules = new DatalogStructureRuleSet
        {
            Delimiter = ",",
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" },
            SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "NO." }]
        },
        BinRules = new BinRuleSet { GoodBins = ["1"], NonRetestFailBins = ["2"] },
        MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
    };

    [Fact]
    public void CreateModeStartsOnStep1WithEmptySampleAndPreservesFiveStepNavigation()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        Assert.Equal(ProfileBuilderStep.SampleFile, vm.CurrentStep);
        Assert.True(string.IsNullOrEmpty(vm.OriginalSampleFilePath));
        Assert.False(vm.IsEditMode);
        Assert.True(vm.IsAutoModeSelected);

        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, CreateExistingProfile()));
        Assert.True(editVm.IsEditMode);
        Assert.True(editVm.CanSave);
        Assert.True(editVm.IsStepAccessible(ProfileBuilderStep.BinRulesAndValidation));
    }

    [Fact]
    public void ManualAiModeAndRetentionConfigurationPreserveSchemaCompatibility()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, CreateExistingProfile()));
        Assert.True(vm.IsAutoModeSelected);
        vm.IsManualModeSelected = true;
        Assert.True(vm.IsManualModeSelected);
        Assert.NotNull(vm.ManualMode.BuildAiPrompt());
        Assert.False(vm.TrySave()); // Manual mode with 0 manual rules must not save

        vm.IsAutoModeSelected = true;
        Assert.True(vm.TrySave());
        Assert.NotNull(vm.SavedProfile);
        Assert.Equal(3, vm.SavedProfile!.SchemaVersion);
        Assert.Equal(["1"], vm.SavedProfile.BinRules.GoodBins);
        Assert.Equal(["2"], vm.SavedProfile.BinRules.NonRetestFailBins);
    }

    [Fact(Explicit = true)]
    public void StepperLabelsAndTechnicalIdentityCollapsedStateRenderOnSta()
    {
        RunOnSta(() =>
        {
            using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
            var win = new ImportProfileBuilderWindow(vm);
            win.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("1. Profile & Samples", FindControl<Button>(win, "Step1Button")?.Content);
            Assert.Equal("2. Filename Rules", FindControl<Button>(win, "Step2Button")?.Content);
            Assert.Equal("3. Datalog Structure", FindControl<Button>(win, "Step3Button")?.Content);
            Assert.Equal("4. Column Mapping", FindControl<Button>(win, "Step4Button")?.Content);
            Assert.Equal("5. Retention & Validation", FindControl<Button>(win, "Step5Button")?.Content);

            var techBody = FindControl<Control>(win, "TechnicalIdentitySectionContent");
            Assert.NotNull(techBody);
            Assert.False(techBody!.IsVisible);

            win.Close();
            Dispatcher.UIThread.RunJobs();
        });
    }

    [Fact(Explicit = true)]
    public void ImportProfileBuilderWindow_CapturesAllFiveStepScreenshots_LightAndDark()
    {
        RunOnSta(() =>
        {
            var app = AvaloniaApplication.Current!;
            var originalTheme = app.RequestedThemeVariant;
            var dir = Path.Combine(FindRepoRoot(), "artifacts", "ui-06");
            Directory.CreateDirectory(dir);

            try
            {
                // 1. Step 1 initial state (Create Mode, Light)
                app.RequestedThemeVariant = ThemeVariant.Light;
                using (var createVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null)))
                {
                    var createWin = new ImportProfileBuilderWindow(createVm);
                    createWin.Show();
                    Dispatcher.UIThread.RunJobs();
                    Capture(createWin, Path.Combine(dir, "01-step1-initial-light.png"));
                    createWin.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                // Prepare sample CSV for Edit-mode steps 2..5
                var samplePath = Path.Combine(_tempDir, "DEMO01_F1_1.csv");
                File.WriteAllLines(samplePath,
                [
                    "NO.,BIN,SITE,Vth_V,Idsat_mA,Reg300",
                    "1,1,1,0.7076,18.578,12.105",
                    "2,1,2,0.7321,18.072,11.547",
                    "3,2,3,0.7510,17.420,12.880"
                ]);

                using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, CreateExistingProfile()));
                editVm.SetOriginalSampleFile(samplePath);

                var editWin = new ImportProfileBuilderWindow(editVm);
                editWin.Show();
                PumpWhile(() => !editVm.Preview.CurrentRefreshTask.IsCompleted);

                // 2. Step 2 Automatic / Visual Rules (Light)
                editVm.GoToStepCommand.Execute(ProfileBuilderStep.FilenameIdentification);
                Dispatcher.UIThread.RunJobs();
                Capture(editWin, Path.Combine(dir, "02-step2-visual-auto-light.png"));

                // 3. Step 2 Advanced Manual / AI Rules (Dark)
                editVm.IsManualModeSelected = true;
                app.RequestedThemeVariant = ThemeVariant.Dark;
                Dispatcher.UIThread.RunJobs();
                Capture(editWin, Path.Combine(dir, "03-step2-manual-ai-dark.png"));

                // 4. Step 3 Datalog Structure (Light)
                editVm.IsAutoModeSelected = true;
                app.RequestedThemeVariant = ThemeVariant.Light;
                editVm.GoToStepCommand.Execute(ProfileBuilderStep.DataStructure);
                Dispatcher.UIThread.RunJobs();
                Capture(editWin, Path.Combine(dir, "04-step3-structure-light.png"));

                // 5. Step 4 Column Mapping (Light)
                editVm.GoToStepCommand.Execute(ProfileBuilderStep.ColumnMapping);
                Dispatcher.UIThread.RunJobs();
                Capture(editWin, Path.Combine(dir, "05-step4-columns-light.png"));

                // 6. Step 5 Retention & Validation (Light)
                editVm.GoToStepCommand.Execute(ProfileBuilderStep.BinRulesAndValidation);
                Dispatcher.UIThread.RunJobs();
                Capture(editWin, Path.Combine(dir, "06-step5-retention-validation-light.png"));

                editWin.Close();
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                app.RequestedThemeVariant = originalTheme;
            }
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new AggregateException(failure);
        }
    }

    private static void PumpWhile(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static T? FindControl<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "YAT.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, ".git")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static void Capture(Window window, string path)
    {
        var pixelSize = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(window.Bounds.Height)));
        using var rtb = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
    }
}
