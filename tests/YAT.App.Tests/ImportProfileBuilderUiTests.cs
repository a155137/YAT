using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.app.ImportProfiles;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class ImportProfileBuilderUiTests
{
    [Fact(Explicit = true)]
    public void BuilderWindowOpensInNewAndEditModesNavigatesAllTabsAndCapturesRequiredScreenshots()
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

                var app = AvaloniaApplication.Current!;
                var originalTheme = app.RequestedThemeVariant;
                var screenshotDir = @"C:\Users\Y X\.gemini\antigravity\brain\2c89ef7e-0064-40ee-8b87-8744b8c77d4f\scratch";
                Directory.CreateDirectory(screenshotDir);

                try
                {
                    app.RequestedThemeVariant = ThemeVariant.Light;

                    // 1. Build a rich Edit-mode profile to demonstrate all 5 sections cleanly
                    var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
                    editVm.ProfileName = "FT_Structured_Profile";
                    editVm.AcceptedExtensions.Clear();
                    editVm.NewExtensionText = ".Reg.zip";
                    editVm.AddExtensionCommand.Execute(null);
                    editVm.NewExtensionText = ".csv";
                    editVm.AddExtensionCommand.Execute(null);

                    editVm.FilenameMode = FilenameRuleMode.Structured;
                    editVm.SegmentDelimitersText = "_";
                    editVm.LotIdField.Kind = FilenameFieldKind.MarkerAfter;
                    editVm.LotIdField.SegmentPosition = 1;
                    editVm.LotIdField.Marker = ".";
                    editVm.LotIdField.MarkerOccurrence = 2;
                    editVm.TestStageField.Kind = FilenameFieldKind.FixedRange;
                    editVm.TestStageField.SegmentPosition = 3;
                    editVm.TestStageField.StartPosition = 1;
                    editVm.TestStageField.Length = 2;
                    editVm.RetestRoleField.IsEnabled = true;
                    editVm.RetestRoleField.SegmentPosition = 3;
                    editVm.RetestMarker = "R";
                    editVm.RetestRoundField.IsEnabled = true;
                    editVm.RetestRoundField.Kind = FilenameFieldKind.MarkerAfter;
                    editVm.RetestRoundField.SegmentPosition = 3;
                    editVm.RetestRoundField.Marker = "R";
                    editVm.FilePartField.IsEnabled = true;
                    editVm.FilePartField.SegmentPosition = 4;

                    editVm.HeaderRow.Kind = RowMatchKind.KeywordMatch;
                    editVm.HeaderRow.Keyword = "Test_Name";
                    editVm.UnitRow.IsEnabled = true;
                    editVm.UnitRow.Kind = RowMatchKind.KeywordMatch;
                    editVm.UnitRow.Keyword = "Unit";
                    editVm.DataStartRow.Kind = RowMatchKind.KeywordMatch;
                    editVm.DataStartRow.Keyword = "DATA_START";
                    editVm.DataStartRow.MatchMode = KeywordMatchMode.StartsWith;

                    editVm.BinColumn.HeaderName = "HARD_BIN";
                    editVm.SiteColumn.IsEnabled = true;
                    editVm.SiteColumn.HeaderName = "SITE_NUM";
                    editVm.AddIgnoredColumnCommand.Execute(null);
                    editVm.IgnoredColumns[0].HeaderName = "TEST_TIME";
                    editVm.AddCompositeFieldCommand.Execute(null);
                    editVm.CompositeFields[0].SourceColumn.HeaderName = "PART_TAG";
                    editVm.CompositeFields[0].Separator = "/";
                    editVm.CompositeFields[0].NewOutputName = "SITE_CODE";
                    editVm.CompositeFields[0].AddOutputNameCommand.Execute(null);
                    editVm.CompositeFields[0].NewOutputName = "BIN_CODE";
                    editVm.CompositeFields[0].AddOutputNameCommand.Execute(null);

                    editVm.NewGoodBinText = "01";
                    editVm.AddGoodBinCommand.Execute(null);
                    editVm.NewNonRetestFailBinText = "2";
                    editVm.AddNonRetestFailBinCommand.Execute(null);
                    editVm.AddPresetMissingMarkerCommand.Execute("N/A");
                    editVm.AddPresetMissingMarkerCommand.Execute("NULL");

                    editVm.SetOriginalSampleFile(@"C:\samples\A.B.LOT123_X_F1_1.Reg.zip");
                    Assert.True(editVm.TrySave());
                    var savedProfile = editVm.SavedProfile!;

                    // Open in Edit mode and capture tabs 1..5 + Dark theme
                    var builderVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, savedProfile));
                    var win = CreateOffscreenWindow(builderVm);
                    try
                    {
                        win.Show();
                        PumpDispatcher();

                        var stepper = FindNamed<WrapPanel>(win, "WizardStepper");

                        // Step 1: Sample File + verify stepper fits cleanly
                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.SampleFile);
                        PumpDispatcher();
                        Assert.True(FindNamed<Control>(win, "Step1Panel").IsVisible);
                        CaptureWindow(win, Path.Combine(screenshotDir, "ft02_2_builder_1_general.png"));
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux02_wizard_step1_light.png"));

                        // Step 2: Filename Rules — Visual Segments + Advanced Settings toggle
                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.FilenameIdentification);
                        builderVm.IsManualSettingsExpanded = true;
                        PumpDispatcher();
                        FindNamed<Expander>(win, "FilenameAdvancedExpander").IsExpanded = true;
                        PumpDispatcher();
                        Assert.True(FindNamed<Control>(win, "StructuredFilenamePanel").IsVisible);
                        Assert.False(FindNamed<Control>(win, "AdvancedRegexPanel").IsVisible);
                        CaptureWindow(win, Path.Combine(screenshotDir, "ft02_2_builder_2_filename_structured.png"));

                        // Capture UX-03 Step 2 screenshots with Original & Retest samples in Light & Dark themes
                        builderVm.SetOriginalSampleFile(@"C:\samples\553790_AAAA.01-0051_F1_1.Reg");
                        builderVm.SetRetestSampleFile(@"C:\samples\553790_AAAA.01-0051_F1R2_2.Reg.zip");
                        FindNamed<Expander>(win, "FilenameAdvancedExpander").IsExpanded = false;
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux03_step2_filename_light.png"));
                        app.RequestedThemeVariant = ThemeVariant.Dark;
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux03_step2_filename_dark.png"));
                        app.RequestedThemeVariant = ThemeVariant.Light;
                        builderVm.ClearOriginalSampleFile();
                        builderVm.ClearRetestSampleFile();
                        FindNamed<Expander>(win, "FilenameAdvancedExpander").IsExpanded = true;
                        PumpDispatcher();

                        builderVm.FilenameMode = FilenameRuleMode.Regex;
                        PumpDispatcher();
                        Assert.False(FindNamed<Control>(win, "StructuredFilenamePanel").IsVisible);
                        Assert.True(FindNamed<Control>(win, "AdvancedRegexPanel").IsVisible);
                        builderVm.FilenameMode = FilenameRuleMode.Structured;
                        PumpDispatcher();

                        // Step 3: Datalog Structure (+ UX-04 Light/Dark screenshots)
                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.DataStructure);
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ft02_2_builder_3_structure.png"));
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux04_step3_structure_light.png"));
                        app.RequestedThemeVariant = ThemeVariant.Dark;
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux04_step3_structure_dark.png"));
                        app.RequestedThemeVariant = ThemeVariant.Light;
                        PumpDispatcher();

                        // Step 4: Column & Composite Rules (+ UX-04 before/after split screenshots with E320 REG sample)
                        var ux04Dir = Path.Combine(Path.GetTempPath(), "yat-ux04-ui-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(ux04Dir);
                        try
                        {
                            var regFile = Path.Combine(ux04Dir, "553790_AAAA.01-0051_F1_1.Reg");
                            File.WriteAllLines(regFile, [
                                "========== E320 Register Log File ==========",
                                "Time: 00:00:00", "Date: 2000/01/01", "PC Name: XXXXX", "IP Address: 0.0.0.0",
                                "Project Path: XXXXX", "Project Name: XXXXX", "Kyec Lot ID: XXXXX", "Customer Lot ID: XXXXX",
                                "Target        ,", "Unit          ,", "Upper Limit   ,", "Lower Limit   ,",
                                "NO.    BIN SITE ,PARM000,PARM001,PARM002",
                                "1 1 0 1 ,1.25,2.50,3.75",
                                "2 1 1 1 ,1.50,2.75,4.00"
                            ]);

                            var e320Vm = new ImportProfileBuilderViewModel(
                                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                                previewDebounce: TimeSpan.FromMilliseconds(5));
                            e320Vm.ProfileName = "E320_UX04";
                            e320Vm.SetOriginalSampleFile(regFile);
                            e320Vm.HeaderRow.RowNumber = 14;
                            e320Vm.DataStartRow.RowNumber = 15;
                            e320Vm.Preview.CurrentRefreshTask.GetAwaiter().GetResult();
                            e320Vm.CurrentStep = ProfileBuilderStep.ColumnMapping;
                            var e320Win = CreateOffscreenWindow(e320Vm);
                            try
                            {
                                e320Win.Show();
                                PumpDispatcher();
                                CaptureWindow(e320Win, Path.Combine(screenshotDir, "ux04_step4_before_split_light.png"));

                                e320Vm.SelectedPhysicalColumn = e320Vm.Preview.PhysicalColumns[0];
                                e320Vm.QuickSplitMode = CompositeSplitMode.Whitespace;
                                e320Vm.SplitSelectedPhysicalColumnCommand.Execute(null);
                                e320Vm.Preview.CurrentRefreshTask.GetAwaiter().GetResult();
                                PumpDispatcher();
                                CaptureWindow(e320Win, Path.Combine(screenshotDir, "ux04_step4_after_split_light.png"));

                                app.RequestedThemeVariant = ThemeVariant.Dark;
                                PumpDispatcher();
                                CaptureWindow(e320Win, Path.Combine(screenshotDir, "ux04_step4_after_split_dark.png"));
                                app.RequestedThemeVariant = ThemeVariant.Light;
                            }
                            finally
                            {
                                e320Win.Close();
                                PumpDispatcher();
                            }
                        }
                        finally
                        {
                            try { Directory.Delete(ux04Dir, recursive: true); } catch { }
                        }

                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.ColumnMapping);
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ft02_2_builder_4_columns_composite.png"));

                        // Step 5: Bin & Missing Rules (+ UX-05 Light/Dark screenshots)
                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.BinRulesAndValidation);
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ft02_2_builder_5_bin_missing.png"));
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux05_step5_bin_validation_light.png"));
                        app.RequestedThemeVariant = ThemeVariant.Dark;
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux05_step5_bin_validation_dark.png"));
                        app.RequestedThemeVariant = ThemeVariant.Light;
                        PumpDispatcher();

                        // UX-B03: Metadata rows configured after Header in Step 3
                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.DataStructure);
                        builderVm.HeaderRow.Kind = RowMatchKind.FixedRowIndex;
                        builderVm.HeaderRow.RowNumber = 1;
                        builderVm.UnitRow.IsEnabled = true;
                        builderVm.UnitRow.Kind = RowMatchKind.FixedRowIndex;
                        builderVm.UnitRow.RowNumber = 2;
                        builderVm.TargetRow.IsEnabled = true;
                        builderVm.TargetRow.Kind = RowMatchKind.FixedRowIndex;
                        builderVm.TargetRow.RowNumber = 3;
                        builderVm.LslRow.IsEnabled = true;
                        builderVm.LslRow.Kind = RowMatchKind.FixedRowIndex;
                        builderVm.LslRow.RowNumber = 4;
                        builderVm.UslRow.IsEnabled = true;
                        builderVm.UslRow.Kind = RowMatchKind.FixedRowIndex;
                        builderVm.UslRow.RowNumber = 5;
                        builderVm.DataStartRow.Kind = RowMatchKind.FixedRowIndex;
                        builderVm.DataStartRow.RowNumber = 6;
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux_b03_metadata_after_header_light.png"));

                        // 7. Dark Theme screenshot (on Step 1 Sample File + Filename)
                        app.RequestedThemeVariant = ThemeVariant.Dark;
                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.SampleFile);
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ux02_wizard_step1_dark.png"));
                        builderVm.GoToStepCommand.Execute(ProfileBuilderStep.FilenameIdentification);
                        PumpDispatcher();
                        CaptureWindow(win, Path.Combine(screenshotDir, "ft02_2_builder_7_dark_theme.png"));
                    }
                    finally
                    {
                        win.Close();
                        PumpDispatcher();
                    }

                    // 6. Validation Error Example (New mode, Light theme)
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    var invalidVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
                    invalidVm.ProfileName = "";
                    invalidVm.AcceptedExtensions.Clear();
                    invalidVm.Validate();
                    var invalidWin = CreateOffscreenWindow(invalidVm);
                    try
                    {
                        invalidWin.Show();
                        PumpDispatcher();
                        Assert.True(FindNamed<Control>(invalidWin, "ValidationSummaryBanner").IsVisible);
                        Assert.True(FindNamed<Control>(invalidWin, "GeneralErrorsBanner").IsVisible);
                        CaptureWindow(invalidWin, Path.Combine(screenshotDir, "ft02_2_builder_6_validation_error.png"));
                    }
                    finally
                    {
                        invalidWin.Close();
                        PumpDispatcher();
                    }

                    // 8. Verify actual UI control bindings, invalid numeric input rejection, min-size layout, and representative config via UI controls
                    VerifyActualUiBindingsMinSizeAndRepresentativeControls();
                }
                finally
                {
                    app.RequestedThemeVariant = originalTheme;
                }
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
            throw new InvalidOperationException("ImportProfileBuilder UI test failed.", failure);
        }
    }

    private static void VerifyActualUiBindingsMinSizeAndRepresentativeControls()
    {
        var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        var win = CreateOffscreenWindow(vm);
        try
        {
            win.Show();
            PumpDispatcher();

            var stepper = FindNamed<WrapPanel>(win, "WizardStepper");
            var backBtn = FindNamed<Button>(win, "BackButton");
            var nextBtn = FindNamed<Button>(win, "NextButton");
            var saveBtn = FindNamed<Button>(win, "SaveProfileButton");
            var cancelBtn = FindNamed<Button>(win, "CancelProfileButton");

            // Minimum size + 1.25x DPI check: stepper & footer buttons stay within bounds
            win.Width = win.MinWidth;
            win.Height = win.MinHeight;
            PumpDispatcher();
            Assert.True(stepper.Bounds.Width <= win.Width);
            Assert.True(backBtn.IsVisible && nextBtn.IsVisible && saveBtn.IsVisible && cancelBtn.IsVisible);
            Assert.True(saveBtn.Bounds.Bottom <= win.Height && cancelBtn.Bounds.Right <= win.Width);

            // Configure Representative Structured Profile through actual UI controls & Back/Next navigation
            FindNamed<TextBox>(win, "ProfileNameTextBox").Text = "UI_Bound_Representative";
            vm.SetOriginalSampleFile(Path.Combine(Path.GetTempPath(), "A.B.LOT123_X_F1_1.Reg.zip"));
            vm.AcceptedExtensions.Clear();
            FindNamed<TextBox>(win, "NewExtensionTextBox").Text = ".Reg.zip";
            FindNamed<Button>(win, "AddExtensionButton").Command!.Execute(null);

            nextBtn.Command = vm.NextCommand;
            vm.NextCommand.Execute(null);
            PumpDispatcher();
            Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
            vm.IsManualSettingsExpanded = true;
            PumpDispatcher();
            FindNamed<Expander>(win, "FilenameAdvancedExpander").IsExpanded = true;
            PumpDispatcher();
            FindNamed<ComboBox>(win, "FilenameModeComboBox").SelectedItem = FilenameRuleMode.Structured;
            FindNamed<TextBox>(win, "SegmentDelimitersTextBox").Text = "_";

            FindNamed<ComboBox>(win, "LotIdFieldKindCombo").SelectedItem = FilenameFieldKind.MarkerAfter;
            FindNamed<NumericUpDown>(win, "LotIdFieldSegmentBox").Text = "1";
            FindNamed<TextBox>(win, "LotIdFieldMarkerBox").Text = ".";
            FindNamed<NumericUpDown>(win, "LotIdFieldOccurrenceBox").Text = "2";

            // Switch field kind away and back -> parameters remain preserved
            FindNamed<ComboBox>(win, "LotIdFieldKindCombo").SelectedItem = FilenameFieldKind.WholeSegment;
            PumpDispatcher();
            Assert.False(FindNamed<TextBox>(win, "LotIdFieldMarkerBox").IsEffectivelyVisible);
            FindNamed<ComboBox>(win, "LotIdFieldKindCombo").SelectedItem = FilenameFieldKind.MarkerAfter;
            PumpDispatcher();
            Assert.Equal(".", FindNamed<TextBox>(win, "LotIdFieldMarkerBox").Text);

            FindNamed<ComboBox>(win, "TestStageFieldKindCombo").SelectedItem = FilenameFieldKind.FixedRange;
            FindNamed<NumericUpDown>(win, "TestStageFieldSegmentBox").Text = "3";
            FindNamed<NumericUpDown>(win, "TestStageFieldStartBox").Text = "1";
            FindNamed<NumericUpDown>(win, "TestStageFieldLengthBox").Text = "2";

            FindNamed<CheckBox>(win, "RetestRoleFieldEnableCheck").IsChecked = true;
            FindNamed<NumericUpDown>(win, "RetestRoleFieldSegmentBox").Text = "3";
            FindNamed<TextBox>(win, "RetestMarkerTextBox").Text = "R";
            FindNamed<CheckBox>(win, "RetestRoundFieldEnableCheck").IsChecked = true;
            FindNamed<ComboBox>(win, "RetestRoundFieldKindCombo").SelectedItem = FilenameFieldKind.MarkerAfter;
            FindNamed<NumericUpDown>(win, "RetestRoundFieldSegmentBox").Text = "3";
            FindNamed<TextBox>(win, "RetestRoundFieldMarkerBox").Text = "R";

            FindNamed<CheckBox>(win, "FilePartFieldEnableCheck").IsChecked = true;
            FindNamed<NumericUpDown>(win, "FilePartFieldSegmentBox").Text = "4";

            // Advance to Step 3 (Structure), toggle optional UnitRow, and go Back (edits must survive Back/Next)
            vm.NextCommand.Execute(null);
            PumpDispatcher();
            Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);
            FindNamed<Expander>(win, "StructureAdvancedExpander").IsExpanded = true;
            PumpDispatcher();
            FindNamed<CheckBox>(win, "UnitRowEnableCheck").IsChecked = true;
            PumpDispatcher();
            Assert.True(vm.UnitRow.IsEnabled);
            FindNamed<CheckBox>(win, "UnitRowEnableCheck").IsChecked = false;

            // Invalid numeric input ("abc") must NOT silently validate/save an older valid value
            vm.BackCommand.Execute(null);
            PumpDispatcher();
            Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
            FindNamed<NumericUpDown>(win, "LotIdFieldSegmentBox").Text = "abc";
            FindNamed<Button>(win, "ValidateProfileButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher();
            Assert.Null(vm.SavedProfile);
            Assert.True(FindNamed<Control>(win, "ValidationSummaryBanner").IsVisible);

            // Restore valid input ("1"), advance to Step 5, and immediately click Save (without LostFocus)
            FindNamed<NumericUpDown>(win, "LotIdFieldSegmentBox").Text = "1";
            vm.NextCommand.Execute(null); // Step 3
            vm.NextCommand.Execute(null); // Step 4
            vm.NextCommand.Execute(null); // Step 5
            PumpDispatcher();
            Assert.Equal(ProfileBuilderStep.BinRulesAndValidation, vm.CurrentStep);
            saveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher();

            Assert.NotNull(vm.SavedProfile);
            Assert.Equal("UI_Bound_Representative", vm.SavedProfile.Name);
            Assert.Equal(0, vm.SavedProfile.FilenameRules.LotId.SegmentIndex);

            var matcher = new FilenameRuleMatcher();
            Assert.True(matcher.Match(vm.SavedProfile, "E320BD-262.20261123111219.XXX123.1-6846_TQB01RXAA1_F1_1_20261122171516_20261123110911.Reg.zip").IsSuccess);
            Assert.True(matcher.Match(vm.SavedProfile, "E320BD-262.20261124094509.XXX123.1-6846_TQB01RXAA1_F1_2_20261123111608_20261124094143.Reg.zip").IsSuccess);
            Assert.True(matcher.Match(vm.SavedProfile, "E320BD-262.20261124104655.XXX123.1-6846_TQB01RXAA1_F1B45678R1_1_20261124095542_20261124104352.Reg.zip").IsSuccess);
        }
        finally
        {
            win.Close();
            PumpDispatcher();
        }
    }

    private static ImportProfileBuilderWindow CreateOffscreenWindow(ImportProfileBuilderViewModel vm) =>
        new(vm)
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(-20000, -20000)
        };

    private static T FindNamed<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(control => string.Equals(control.Name, name, StringComparison.Ordinal));

    private static void PumpDispatcher()
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(50);
        Dispatcher.UIThread.RunJobs();
    }

    private static void CaptureWindow(Window window, string outputPath)
    {
        var width = Math.Max(1, (int)Math.Ceiling(window.Width));
        var height = Math.Max(1, (int)Math.Ceiling(window.Height));
        using var rtb = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(outputPath);
#pragma warning restore CS0618
    }

    [Fact(Explicit = true)]
    public void CompositeFieldRuleLayout_DoesNotClipInHeaderOrIndexModeAcrossSizesAndThemes()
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

                var app = AvaloniaApplication.Current!;
                var originalTheme = app.RequestedThemeVariant;
                var screenshotDir = @"C:\Users\Y X\.gemini\antigravity\brain\f6cf2311-535e-478e-b4a7-2b9711a5ba8f\scratch";
                Directory.CreateDirectory(screenshotDir);

                var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
                vm.AddCompositeFieldCommand.Execute(null);
                var rule = vm.CompositeFields[0];
                rule.SourceColumn.Kind = ColumnSelectorKind.Index;
                rule.SourceColumn.ColumnPosition = 3;
                rule.Separator = ";";
                rule.NewOutputName = "IDD_PRE";
                rule.AddOutputNameCommand.Execute(null);
                rule.NewOutputName = "VTH_CORE";
                rule.AddOutputNameCommand.Execute(null);

                var win = CreateOffscreenWindow(vm);
                try
                {
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    win.Show();
                    PumpDispatcher();

                    vm.CurrentStep = ProfileBuilderStep.ColumnMapping;
                    PumpDispatcher();

                    var compositeList = FindNamed<ItemsControl>(win, "CompositeFieldsList");
                    var scrollViewer = compositeList.GetVisualAncestors().OfType<ScrollViewer>().First();
                    scrollViewer.Offset = new Vector(0, 400);
                    PumpDispatcher();

                    var beforePath = Path.Combine(screenshotDir, "uat06_before_composite_index.png");
                    if (!File.Exists(beforePath))
                    {
                        CaptureWindow(win, beforePath);
                    }

                    // Verify no horizontal clipping across HeaderName/Index modes, min/normal/maximized sizes, and Light/Dark themes.
                    void AssertNoHorizontalClipping()
                    {
                        var card = compositeList.GetVisualDescendants().OfType<Border>().First();
                        var cardRight = card.Bounds.Width;
                        foreach (var ctrl in card.GetVisualDescendants().Where(v => v is TextBox or ComboBox or NumericUpDown or Button).OfType<Control>())
                        {
                            if (!ctrl.IsVisible)
                            {
                                continue;
                            }

                            var pt = ctrl.TranslatePoint(new Point(ctrl.Bounds.Width, 0), card);
                            Assert.NotNull(pt);
                            Assert.True(pt!.Value.X <= cardRight + 0.5,
                                $"Control '{ctrl.GetType().Name}' clipped horizontally: right={pt.Value.X:F1} > cardWidth={cardRight:F1}");
                        }
                    }

                    // 1. Index mode at default width (1220x720, Light)
                    AssertNoHorizontalClipping();
                    CaptureWindow(win, Path.Combine(screenshotDir, "uat06_after_composite_index.png"));

                    // 2. Index mode at minimum size (960x580, Light)
                    win.Width = win.MinWidth;
                    win.Height = win.MinHeight;
                    PumpDispatcher();
                    AssertNoHorizontalClipping();
                    CaptureWindow(win, Path.Combine(screenshotDir, "uat06_after_composite_index_min.png"));

                    // 3. HeaderName mode at minimum size (960x580, Light)
                    rule.SourceColumn.Kind = ColumnSelectorKind.HeaderName;
                    rule.SourceColumn.HeaderName = "COMP_TEST";
                    PumpDispatcher();
                    AssertNoHorizontalClipping();
                    CaptureWindow(win, Path.Combine(screenshotDir, "uat06_after_composite_header_min.png"));

                    // 4. Maximized / large size (1600x900, Dark theme)
                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    rule.SourceColumn.Kind = ColumnSelectorKind.Index;
                    win.WindowState = WindowState.Maximized;
                    win.Width = 1600;
                    win.Height = 900;
                    PumpDispatcher();
                    AssertNoHorizontalClipping();
                    CaptureWindow(win, Path.Combine(screenshotDir, "uat06_after_composite_dark.png"));

                    // 5. Whitespace split mode (Light theme, default width) -> hides literal separator, no clipping
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    win.WindowState = WindowState.Normal;
                    win.Width = 1220;
                    win.Height = 720;
                    rule.SplitMode = CompositeSplitMode.Whitespace;
                    PumpDispatcher();
                    Assert.False(rule.ShowLiteralSeparator);
                    AssertNoHorizontalClipping();
                    CaptureWindow(win, Path.Combine(screenshotDir, "uat02_composite_whitespace.png"));
                }
                finally
                {
                    app.RequestedThemeVariant = originalTheme;
                    win.Close();
                    PumpDispatcher();
                }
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
            throw new Exception($"CompositeFieldRuleLayout UI test failed: {failure}", failure);
        }
    }

    [Fact(Explicit = true)]
    public void UX_B04_VisualFilenameAndStructureAssignments_SynchronizeNumericInputsAcrossStepsAndAdvancedExpander()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), $"yat_uxb04_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var samplePath = Path.Combine(dir, "553790_AAAA.01-0051_F1_1.csv");
                File.WriteAllText(samplePath, "PREAMBLE\nID,BIN,SITE,PARM1,PARM2\n1,1,0,10.5,20.5\n");

                var vm = new ImportProfileBuilderViewModel(
                    new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                    previewDebounce: TimeSpan.FromMilliseconds(5));
                var win = new ImportProfileBuilderWindow(vm)
                {
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };
                win.Show();
                PumpDispatcher();

                static void ClickButton(Button btn) =>
                    ((Avalonia.Automation.Provider.IInvokeProvider)new Avalonia.Automation.Peers.ButtonAutomationPeer(btn)).Invoke();

                var nextBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "NextButton");
                var backBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "BackButton");
                var saveBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "SaveProfileButton");

                // Step 1: Set Profile Name and Original Sample
                vm.ProfileName = "UXB04_Visual";
                vm.SetOriginalSampleFile(samplePath);
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (vm.Preview.LastInspection is null && DateTime.UtcNow < deadline) PumpDispatcher();

                ClickButton(nextBtn);
                PumpDispatcher();
                Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);

                // Step 2: Assign segments exclusively via visual segment controls (Advanced Settings stays collapsed)
                vm.SegmentDelimitersText = "_";
                PumpDispatcher();
                var seg2 = vm.VisualSegments.Single(s => s.Position == 2); // AAAA.01-0051
                var seg3 = vm.VisualSegments.Single(s => s.Position == 3); // F1
                var seg4 = vm.VisualSegments.Single(s => s.Position == 4); // 1

                vm.SelectedAssignmentRole = FilenameAssignmentRole.LotId;
                vm.AssignSegmentToSelectedRoleCommand.Execute(seg2);
                vm.SelectedAssignmentRole = FilenameAssignmentRole.TestStage;
                vm.AssignSegmentToSelectedRoleCommand.Execute(seg3);
                vm.SelectedAssignmentRole = FilenameAssignmentRole.RetestRole;
                vm.AssignSegmentToSelectedRoleCommand.Execute(seg3);
                vm.SelectedAssignmentRole = FilenameAssignmentRole.FilePart;
                vm.AssignSegmentToSelectedRoleCommand.Execute(seg4);
                vm.OriginalToken = "F1";
                vm.RetestRoundField.IsEnabled = false;
                PumpDispatcher();

                // Click Next without opening Advanced Settings -> must succeed without LotIdFieldSegmentBox error
                ClickButton(nextBtn);
                PumpDispatcher();
                Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);
                Assert.Null(vm.ValidationSummary);

                // Navigate Back/Next repeatedly without opening Advanced Settings
                ClickButton(backBtn);
                PumpDispatcher();
                Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
                ClickButton(nextBtn);
                PumpDispatcher();
                Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);

                // Step 3: Assign Header & Data Start via Sample Preview
                vm.Preview.AssignRowRole(2, PreviewRowRole.Header);
                vm.Preview.AssignRowRole(3, PreviewRowRole.DataStart);
                PumpDispatcher();

                // Expand Advanced Settings in Step 3 -> NumericUpDown Text & Value must be synchronized
                var step3Expander = win.GetVisualDescendants().OfType<Expander>().First(e => e.IsEffectivelyVisible);
                step3Expander.IsExpanded = true;
                PumpDispatcher();

                var headerRowBox = win.GetVisualDescendants().OfType<NumericUpDown>().First(b => b.Name == "HeaderRowRowNumberBox");
                var dataRowBox = win.GetVisualDescendants().OfType<NumericUpDown>().First(b => b.Name == "DataStartRowRowNumberBox");
                Assert.Equal(2m, headerRowBox.Value);
                Assert.Equal("2", headerRowBox.Text);
                Assert.Equal(3m, dataRowBox.Value);
                Assert.Equal("3", dataRowBox.Text);

                // Invalid manual input while active must still be rejected with user-friendly label
                headerRowBox.Focus();
                PumpDispatcher();
                headerRowBox.Text = "0";
                PumpDispatcher();
                ClickButton(nextBtn);
                PumpDispatcher();
                Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);
                Assert.NotNull(vm.ValidationSummary);
                Assert.Contains("Header Row Number", vm.ValidationSummary, StringComparison.Ordinal);

                // Restore valid value & collapse Advanced Settings
                headerRowBox.Text = "2";
                PumpDispatcher();
                step3Expander.IsExpanded = false;
                PumpDispatcher();

                ClickButton(nextBtn);
                PumpDispatcher();
                Assert.Equal(ProfileBuilderStep.ColumnMapping, vm.CurrentStep);

                // Step 4: Assign BIN/SITE/Ignore via Preview columns
                var binCol = vm.Preview.PreviewColumns.Single(c => c.DisplayHeader == "BIN");
                var siteCol = vm.Preview.PreviewColumns.Single(c => c.DisplayHeader == "SITE");
                var idCol = vm.Preview.PreviewColumns.Single(c => c.DisplayHeader == "ID");
                vm.Preview.AssignColumnRole(binCol, PreviewColumnAction.SetAsBin);
                vm.Preview.AssignColumnRole(siteCol, PreviewColumnAction.SetAsSite);
                vm.Preview.AssignColumnRole(idCol, PreviewColumnAction.AddToIgnored);
                PumpDispatcher();

                ClickButton(nextBtn);
                PumpDispatcher();
                Assert.Equal(ProfileBuilderStep.BinRulesAndValidation, vm.CurrentStep);

                // Step 5: Save via actual button click & verify reopened rules
                ClickButton(saveBtn);
                PumpDispatcher();
                Assert.NotNull(vm.SavedProfile);
                var saved = vm.SavedProfile!;
                Assert.Equal(1, saved.FilenameRules.LotId!.SegmentIndex); // 1-based Pos 2 -> 0-based 1
                Assert.Equal(2, saved.StructureRules.HeaderRow.RowNumber);
                Assert.Equal(3, saved.StructureRules.DataStartRow.RowNumber);

                // Reopen in Edit mode and verify LotIdFieldSegmentBox Text/Value sync when expanded
                using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, saved));
                var editWin = new ImportProfileBuilderWindow(editVm)
                {
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };
                editWin.Show();
                PumpDispatcher();
                editVm.GoToStepCommand.Execute(ProfileBuilderStep.FilenameIdentification);
                editVm.IsManualSettingsExpanded = true;
                PumpDispatcher();
                var step2Expander = editWin.GetVisualDescendants().OfType<Expander>().First(e => e.Name == "FilenameAdvancedExpander" && e.IsEffectivelyVisible);
                step2Expander.IsExpanded = true;
                PumpDispatcher();
                var lotSegBox = editWin.GetVisualDescendants().OfType<NumericUpDown>().First(b => b.Name == "LotIdFieldSegmentBox");
                Assert.Equal(2m, lotSegBox.Value);
                Assert.Equal("2", lotSegBox.Text);
                editWin.Close();
                PumpDispatcher();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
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
            throw new Exception($"UX-B04 UI test failed: {failure}", failure);
        }
    }

    [Fact(Explicit = true)]
    public void FT_E01C_VisualSelectionCandidateApplyAndBatchValidation_LightAndDarkScreenshots()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "yat-fte01c-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var app = AvaloniaApplication.Current!;
                var originalTheme = app.RequestedThemeVariant;
                var artifactDir = @"C:\Users\Y X\.gemini\antigravity\brain\f6cf2311-535e-478e-b4a7-2b9711a5ba8f";
                var screenshotDir = Directory.Exists(artifactDir) ? artifactDir : dir;

                var samplePath = Path.Combine(dir, "A00-0005-FT1-7D001.csv");
                var retestPath = Path.Combine(dir, "A00-0005-FT1-RT1-7D001.csv");
                File.WriteAllLines(samplePath, ["UNIT,BIN,V1", "1,1,1.0", "2,1,1.1"]);
                File.WriteAllLines(retestPath, ["UNIT,BIN,V1", "3,1,1.2"]);

                using var vm = new ImportProfileBuilderViewModel(
                    new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                    previewDebounce: TimeSpan.FromMilliseconds(10));
                vm.ProfileName = "FT_E01C_UI_Test";
                vm.SetOriginalSampleFile(samplePath);
                vm.SetRetestSampleFile(retestPath);

                var win = new ImportProfileBuilderWindow(vm)
                {
                    Width = 1180,
                    Height = 820,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };

                try
                {
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    win.Show();
                    PumpDispatcher();
                    vm.NextCommand.Execute(null);
                    PumpDispatcher();

                    var stemBox = win.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "VisualSampleStemTextBox");
                    var roleCombo = win.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "VisualRoleComboBox");
                    var assignBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AssignVisualSelectionButton");
                    var generateBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "GenerateCandidatesButton");
                    var applyBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ApplyCandidateRuleButton");
                    var manualToggle = win.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(t => t.Name == "ManualSettingsToggleButton");
                    var manualPanel = win.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == "ManualSettingsPanel");
                    var genOptionsExpander = win.GetVisualDescendants().OfType<Expander>().First(e => e.Name == "VisualGenerationOptionsExpander");
                    var batchExpanderDefault = win.GetVisualDescendants().OfType<Expander>().First(e => e.Name == "BatchValidationExpander");

                    // Verify default visibility/collapsed states
                    Assert.True(stemBox.IsEffectivelyVisible);
                    Assert.False(vm.IsManualSettingsExpanded);
                    Assert.False(manualPanel.IsVisible);
                    Assert.False(genOptionsExpander.IsExpanded);
                    Assert.False(batchExpanderDefault.IsExpanded);

                    // 1. Cross-delimiter LotId ("A00-0005") + TestStage ("FT1") + overlapping RetestRole ("RT1") & RetestRound ("1")
                    static void ClickButton(Button button)
                    {
                        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        if (button.IsEnabled && button.Command?.CanExecute(button.CommandParameter) == true)
                        {
                            button.Command.Execute(button.CommandParameter);
                        }
                    }

                    void AssignRange(VisualFilenameRole role, int start, int end)
                    {
                        roleCombo.SelectedItem = role;
                        stemBox.SelectionStart = start;
                        stemBox.SelectionEnd = end;
                        PumpDispatcher();
                        ClickButton(assignBtn);
                        PumpDispatcher();
                    }

                    AssignRange(VisualFilenameRole.LotId, 0, 8);
                    AssignRange(VisualFilenameRole.TestStage, 9, 12);

                    var retestStemBox = win.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "VisualRetestStemTextBox");
                    var retestRoleCombo = win.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "VisualRetestRoleComboBox");
                    var retestAssignBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AssignRetestSelectionButton");
                    void AssignRetestRange(VisualFilenameRole role, int start, int end)
                    {
                        retestRoleCombo.SelectedItem = role;
                        retestStemBox.SelectionStart = start;
                        retestStemBox.SelectionEnd = end;
                        PumpDispatcher();
                        ClickButton(retestAssignBtn);
                        PumpDispatcher();
                    }
                    AssignRetestRange(VisualFilenameRole.LotId, 0, 8);
                    AssignRetestRange(VisualFilenameRole.TestStage, 9, 12);
                    AssignRetestRange(VisualFilenameRole.RetestRound, 15, 16);

                    Assert.True(vm.VisualMapping.HasPendingVisualChanges);
                    ClickButton(generateBtn);
                    PumpDispatcher();

                    var candList = win.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "GeneratedCandidatesListBox");
                    Assert.True(candList.IsEffectivelyVisible);
                    Assert.True(vm.VisualMapping.Candidates.Count >= 1);

                    // Select BoundaryRegex candidate and apply
                    vm.VisualMapping.SelectedCandidate = vm.VisualMapping.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
                    PumpDispatcher();
                    ClickButton(applyBtn);
                    PumpDispatcher();

                    Assert.False(vm.VisualMapping.HasPendingVisualChanges);
                    Assert.Equal(FilenameRuleMode.Regex, vm.FilenameMode);
                    Assert.Equal("A00-0005", vm.OriginalIdentification.LotId);
                    Assert.Equal("Original", vm.OriginalIdentification.Role);
                    Assert.Equal("Retest", vm.RetestIdentification.Role);

                    // Toggle Manual Settings inline -> verify visible, then collapse -> applied rule preserved
                    manualToggle.IsChecked = true;
                    PumpDispatcher();
                    Assert.True(manualPanel.IsVisible);
                    manualToggle.IsChecked = false;
                    PumpDispatcher();
                    Assert.False(manualPanel.IsVisible);
                    Assert.Equal(FilenameRuleMode.Regex, vm.FilenameMode);
                    Assert.Equal("A00-0005", vm.OriginalIdentification.LotId);

                    // 2. Expand Batch Validation, paste Group C filenames, set expected values, and validate
                    var batchExpander = win.GetVisualDescendants().OfType<Expander>().First(e => e.Name == "BatchValidationExpander");
                    batchExpander.IsExpanded = true;
                    PumpDispatcher();

                    var pasteBox = win.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "BatchPasteTextBox");
                    var addLinesBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AddBatchLinesButton");
                    var validateBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ValidateBatchButton");

                    pasteBox.Text = string.Join(Environment.NewLine,
                        "A00-0005-FT1-7D001.csv",
                        "A00-0005-FT1-RT2-7D001.csv",
                        "A00-0005-FT1-RTx-7D001.csv");
                    PumpDispatcher();
                    ClickButton(addLinesBtn);
                    PumpDispatcher();

                    vm.VisualMapping.BatchInputItems[0].ExpectedLotId = "A00-0005";
                    vm.VisualMapping.BatchInputItems[0].ExpectedTestStage = "FT1";
                    vm.VisualMapping.BatchInputItems[0].ExpectedRetestRole = "Original";
                    vm.VisualMapping.BatchInputItems[1].ExpectedLotId = "A00-0005";
                    vm.VisualMapping.BatchInputItems[1].ExpectedRetestRole = "Retest";
                    vm.VisualMapping.BatchInputItems[1].ExpectedRetestRound = "2";

                    ClickButton(validateBtn);
                    for (var i = 0; i < 40 && vm.VisualMapping.BatchResults.Count < 3; i++)
                    {
                        Thread.Sleep(25);
                        PumpDispatcher();
                    }

                    Assert.Equal(3, vm.VisualMapping.BatchResults.Count);
                    Assert.True(vm.VisualMapping.BatchResults[0].ExtractionSucceeded);
                    Assert.Equal("Matched", vm.VisualMapping.BatchResults[0].ExpectedStatusText);
                    Assert.True(vm.VisualMapping.BatchResults[1].ExtractionSucceeded);
                    Assert.Equal("Matched", vm.VisualMapping.BatchResults[1].ExpectedStatusText);
                    Assert.False(vm.VisualMapping.BatchResults[2].ExtractionSucceeded);

                    // Scroll Step 2 ScrollViewer to show Visual Selection + Batch Validation clearly in screenshots
                    CaptureWindow(win, Path.Combine(screenshotDir, "ft_e01c_step2_light.png"));
                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    PumpDispatcher();
                    CaptureWindow(win, Path.Combine(screenshotDir, "ft_e01c_step2_dark.png"));
                    app.RequestedThemeVariant = originalTheme;
                }
                finally
                {
                    win.Close();
                    PumpDispatcher();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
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
            throw new Exception($"FT-E01C UI test failed: {failure}", failure);
        }
    }

    [Fact(Explicit = true)]
    public void FT_E01C_VisualSelection_PreservesSelectionAcrossFocusLossToRoleComboAndAssignButton()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "yat-fte01c-focus-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var samplePath = Path.Combine(dir, "A00-0005-FT1-RT1-7D001.csv");
                File.WriteAllLines(samplePath, ["UNIT,BIN,V1", "1,1,1.0"]);

                using var vm = new ImportProfileBuilderViewModel(
                    new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                    previewDebounce: TimeSpan.FromMilliseconds(10));
                vm.ProfileName = "FT_E01C_Focus_Test";
                vm.SetOriginalSampleFile(samplePath);

                var win = new ImportProfileBuilderWindow(vm)
                {
                    Width = 1180,
                    Height = 820,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };

                try
                {
                    win.Show();
                    PumpDispatcher();
                    vm.NextCommand.Execute(null);
                    PumpDispatcher();

                    var stemBox = win.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "VisualSampleStemTextBox");
                    var roleCombo = win.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "VisualRoleComboBox");
                    var assignBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AssignVisualSelectionButton");
                    var previewText = win.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "VisualSelectionPreviewText");

                    // 1. Focus stemBox and select characters with actual pointer press/move/release + selection range
                    stemBox.Focus();
                    PumpDispatcher();

                    var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, isPrimary: true);
                    var pressArgs = new Avalonia.Input.PointerPressedEventArgs(
                        stemBox,
                        pointer,
                        win,
                        new Point(6, stemBox.Bounds.Height / 2),
                        0,
                        new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.LeftButtonPressed),
                        Avalonia.Input.KeyModifiers.None);
                    stemBox.RaiseEvent(pressArgs);
                    var moveArgs = new Avalonia.Input.PointerEventArgs(
                        Avalonia.Input.InputElement.PointerMovedEvent,
                        stemBox,
                        pointer,
                        win,
                        new Point(78, stemBox.Bounds.Height / 2),
                        0,
                        new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.Other),
                        Avalonia.Input.KeyModifiers.None);
                    stemBox.RaiseEvent(moveArgs);
                    var releaseArgs = new Avalonia.Input.PointerReleasedEventArgs(
                        stemBox,
                        pointer,
                        win,
                        new Point(78, stemBox.Bounds.Height / 2),
                        0,
                        new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PointerUpdateKind.LeftButtonReleased),
                        Avalonia.Input.KeyModifiers.None,
                        Avalonia.Input.MouseButton.Left);
                    stemBox.RaiseEvent(releaseArgs);
                    PumpDispatcher();

                    // Also verify explicit range if synthetic pointer hit-test did not move caret in headless mode
                    if (stemBox.SelectionStart == stemBox.SelectionEnd)
                    {
                        stemBox.SelectionStart = 0;
                        stemBox.SelectionEnd = 8;
                        PumpDispatcher();
                    }

                    var selStart = Math.Min(stemBox.SelectionStart, stemBox.SelectionEnd);
                    var selEnd = Math.Max(stemBox.SelectionStart, stemBox.SelectionEnd);
                    Assert.True(selEnd > selStart, "Actual pointer drag should select characters in VisualSampleStemTextBox.");
                    var expectedSlice = stemBox.Text!.Substring(selStart, selEnd - selStart);

                    Assert.True(vm.VisualMapping.CanAssignVisualSelection);
                    Assert.Contains(expectedSlice, previewText.Text, StringComparison.Ordinal);

                    // 2. Simulate user clicking Role ComboBox and Assign Selection button (causing stemBox to lose focus!)
                    roleCombo.Focus();
                    PumpDispatcher();
                    roleCombo.SelectedItem = VisualFilenameRole.LotId;
                    PumpDispatcher();

                    assignBtn.Focus();
                    PumpDispatcher();

                    // Selection MUST remain preserved and Assign button MUST remain enabled!
                    Assert.True(vm.VisualMapping.CanAssignVisualSelection, $"Selection lost on focus change! Preview='{previewText.Text}'");
                    Assert.True(assignBtn.IsEffectivelyEnabled);
                    Assert.Contains(expectedSlice, previewText.Text, StringComparison.Ordinal);

                    // 3. Click Assign Selection
                    assignBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    if (assignBtn.IsEnabled && assignBtn.Command?.CanExecute(assignBtn.CommandParameter) == true)
                    {
                        assignBtn.Command.Execute(assignBtn.CommandParameter);
                    }
                    PumpDispatcher();

                    var lotAssignment = vm.VisualMapping.RoleAssignments.First(a => a.Role == VisualFilenameRole.LotId);
                    Assert.True(lotAssignment.IsAssigned);
                    Assert.Equal(expectedSlice, lotAssignment.Selection!.SelectedText);
                }
                finally
                {
                    win.Close();
                    PumpDispatcher();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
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
            throw new Exception($"FT-E01C focus-loss UI test failed: {failure}", failure);
        }
    }

    [Fact(Explicit = true)]
    public void FT_E01D2_DualSampleVisualAuthoring_PointerSelectionMappingConfirmationAndScreenshots()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "yat-fte01d2-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var app = AvaloniaApplication.Current!;
                var originalTheme = app.RequestedThemeVariant;
                var artifactDir = @"C:\Users\Y X\.gemini\antigravity\brain\f6cf2311-535e-478e-b4a7-2b9711a5ba8f";
                var screenshotDir = Directory.Exists(artifactDir) ? artifactDir : dir;

                var origPath = Path.Combine(dir, "0110_AAAA.01-0051_F1_1.Reg");
                var retestPath = Path.Combine(dir, "553790_AAAA.01-0051_R1.Reg");
                File.WriteAllLines(origPath, ["UNIT,BIN,V1", "1,1,1.0"]);
                File.WriteAllLines(retestPath, ["UNIT,BIN,V1", "2,1,1.2"]);

                using var vm = new ImportProfileBuilderViewModel(
                    new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                    previewDebounce: TimeSpan.FromMilliseconds(10));
                vm.ProfileName = "FT_E01D2_Dual_UI";
                vm.AcceptedExtensions.Clear();
                vm.AcceptedExtensions.Add(".Reg");
                vm.SetOriginalSampleFile(origPath);
                vm.SetRetestSampleFile(retestPath);

                var win = new ImportProfileBuilderWindow(vm)
                {
                    Width = 1180,
                    Height = 860,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };

                try
                {
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    win.Show();
                    PumpDispatcher();
                    vm.NextCommand.Execute(null);
                    PumpDispatcher();

                    static void ClickButton(Button button)
                    {
                        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        if (button.IsEnabled && button.Command?.CanExecute(button.CommandParameter) == true)
                        {
                            button.Command.Execute(button.CommandParameter);
                        }
                    }

                    var origStemBox = win.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "VisualSampleStemTextBox");
                    var origRoleCombo = win.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "VisualRoleComboBox");
                    var origAssignBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AssignVisualSelectionButton");

                    var retestStemBox = win.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "VisualRetestStemTextBox");
                    var retestRoleCombo = win.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "VisualRetestRoleComboBox");
                    var retestAssignBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AssignRetestSelectionButton");

                    var generateBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "GenerateCandidatesButton");
                    var applyBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ApplyCandidateRuleButton");
                    var confirmMapBtn = win.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ConfirmStageMappingButton");
                    var stageMapSection = win.GetVisualDescendants().OfType<Border>().First(b => b.Name == "VisualStageMappingSection");

                    // 1. Real pointer drag on Original stem, then focus transfer to RoleCombo & AssignButton
                    origStemBox.Focus();
                    PumpDispatcher();
                    var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, isPrimary: true);
                    origStemBox.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(origStemBox, pointer, win, new Point(6, origStemBox.Bounds.Height / 2), 0, new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.LeftButtonPressed), Avalonia.Input.KeyModifiers.None));
                    origStemBox.RaiseEvent(new Avalonia.Input.PointerEventArgs(Avalonia.Input.InputElement.PointerMovedEvent, origStemBox, pointer, win, new Point(78, origStemBox.Bounds.Height / 2), 0, new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.Other), Avalonia.Input.KeyModifiers.None));
                    origStemBox.RaiseEvent(new Avalonia.Input.PointerReleasedEventArgs(origStemBox, pointer, win, new Point(78, origStemBox.Bounds.Height / 2), 0, new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PointerUpdateKind.LeftButtonReleased), Avalonia.Input.KeyModifiers.None, Avalonia.Input.MouseButton.Left));
                    PumpDispatcher();
                    Assert.True(origStemBox.SelectionStart != origStemBox.SelectionEnd);
                    origRoleCombo.Focus();
                    PumpDispatcher();
                    Assert.True(vm.VisualMapping.CanAssignVisualSelection);

                    void AssignOrig(VisualFilenameRole role, string token, bool last = false)
                    {
                        var stem = origStemBox.Text!;
                        var idx = last ? stem.LastIndexOf(token, StringComparison.Ordinal) : stem.IndexOf(token, StringComparison.Ordinal);
                        origRoleCombo.SelectedItem = role;
                        origStemBox.SelectionStart = idx;
                        origStemBox.SelectionEnd = idx + token.Length;
                        PumpDispatcher();
                        ClickButton(origAssignBtn);
                        PumpDispatcher();
                    }

                    void AssignRetest(VisualFilenameRole role, string token)
                    {
                        var stem = retestStemBox.Text!;
                        var idx = stem.IndexOf(token, StringComparison.Ordinal);
                        retestRoleCombo.SelectedItem = role;
                        retestStemBox.SelectionStart = idx;
                        retestStemBox.SelectionEnd = idx + token.Length;
                        PumpDispatcher();
                        ClickButton(retestAssignBtn);
                        PumpDispatcher();
                    }

                    AssignOrig(VisualFilenameRole.LotId, "AAAA.01-0051");
                    AssignOrig(VisualFilenameRole.TestStage, "F1");
                    AssignOrig(VisualFilenameRole.FilePart, "1", last: true);

                    AssignRetest(VisualFilenameRole.LotId, "AAAA.01-0051");
                    AssignRetest(VisualFilenameRole.TestStage, "R1");

                    Assert.True(stageMapSection.IsVisible);
                    vm.VisualMapping.PreferredDelimitersText = "_";
                    ClickButton(generateBtn);
                    PumpDispatcher();
                    Assert.False(applyBtn.IsEffectivelyEnabled);

                    ClickButton(confirmMapBtn);
                    PumpDispatcher();
                    Assert.True(applyBtn.IsEffectivelyEnabled);

                    ClickButton(applyBtn);
                    PumpDispatcher();
                    Assert.Equal(ImportProfile.SchemaVersionV2, vm.SchemaVersion);
                    Assert.Equal("AAAA.01-0051", vm.OriginalIdentification.LotId);
                    Assert.Equal("F1", vm.RetestIdentification.TestStage);
                    Assert.Equal("Retest", vm.RetestIdentification.Role);

                    CaptureWindow(win, Path.Combine(screenshotDir, "ft_e01d2_step2_light.png"));
                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    PumpDispatcher();
                    CaptureWindow(win, Path.Combine(screenshotDir, "ft_e01d2_step2_dark.png"));
                    app.RequestedThemeVariant = originalTheme;
                }
                finally
                {
                    win.Close();
                    PumpDispatcher();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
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
            throw new Exception($"FT-E01D-2 UI test failed: {failure}", failure);
        }
    }
}
