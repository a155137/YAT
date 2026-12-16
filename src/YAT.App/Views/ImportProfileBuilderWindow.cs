using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using YAT.Application.ImportProfiles;
using YAT.app.ViewModels;

namespace YAT.app.Views;

internal sealed class ImportProfileBuilderWindow : Window
{
    private static readonly FilenameRuleMode[] FilenameModes = Enum.GetValues<FilenameRuleMode>();
    private static readonly FilenameAssignmentRole[] FilenameAssignmentRoles = Enum.GetValues<FilenameAssignmentRole>();
    private static readonly FilenameFieldKind[] FilenameFieldKinds = Enum.GetValues<FilenameFieldKind>();
    private static readonly DelimiterPreset[] DelimiterPresets = Enum.GetValues<DelimiterPreset>();
    private static readonly RowMatchKind[] RowMatchKinds = Enum.GetValues<RowMatchKind>();
    private static readonly KeywordMatchMode[] KeywordMatchModes = Enum.GetValues<KeywordMatchMode>();
    private static readonly ColumnSelectorKind[] ColumnSelectorKinds = Enum.GetValues<ColumnSelectorKind>();
    private static readonly CompositeSplitMode[] CompositeSplitModes = Enum.GetValues<CompositeSplitMode>();
    private static readonly MissingValuePolicy[] MissingPolicies = Enum.GetValues<MissingValuePolicy>();

    private readonly List<NumericUpDown> _numericInputs = [];
    private readonly Dictionary<NumericUpDown, bool> _numericUserEdited = [];

    public ImportProfileBuilderWindow(ImportProfileBuilderViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;

        Title = viewModel.WindowTitle;
        Width = 1220;
        Height = 720;
        MinWidth = 960;
        MinHeight = 580;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var previewPane = new ImportProfileSamplePreviewPane(this, viewModel.Preview);
        var topSampleBar = previewPane.BuildTopSampleBar();

        var stepper = BuildStepperBar(viewModel);

        var step1Scroll = WrapScroll(BuildGeneralTab(viewModel));
        step1Scroll.Name = "Step1Panel";
        step1Scroll.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsStep1SampleFile)) { Source = viewModel });

        var step2Scroll = WrapScroll(BuildFilenameTab(viewModel));
        step2Scroll.Name = "Step2Panel";
        step2Scroll.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsStep2Filename)) { Source = viewModel });

        var step3Scroll = WrapScroll(BuildStructureTab(viewModel));
        step3Scroll.Name = "Step3Panel";
        step3Scroll.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsStep3DataStructure)) { Source = viewModel });

        var step4Scroll = WrapScroll(BuildColumnsTab(viewModel));
        step4Scroll.Name = "Step4Panel";
        step4Scroll.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsStep4ColumnMapping)) { Source = viewModel });

        var step5Scroll = WrapScroll(BuildBinMissingTab(viewModel));
        step5Scroll.Name = "Step5Panel";
        step5Scroll.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsStep5BinValidation)) { Source = viewModel });

        var stepHost = new Grid();
        stepHost.Children.Add(step1Scroll);
        stepHost.Children.Add(step2Scroll);
        stepHost.Children.Add(step3Scroll);
        stepHost.Children.Add(step4Scroll);
        stepHost.Children.Add(step5Scroll);

        var splitter = new GridSplitter
        {
            Width = 6,
            ResizeDirection = GridResizeDirection.Columns
        };

        var splitGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("540,Auto,*"),
            ColumnSpacing = 6
        };
        splitGrid.Children.Add(stepHost);
        Grid.SetColumn(splitter, 1);
        splitGrid.Children.Add(splitter);
        var rightPreview = previewPane.BuildPreviewPanel();
        Grid.SetColumn(rightPreview, 2);
        splitGrid.Children.Add(rightPreview);

        var validationBanner = CreateErrorBanner("ValidationSummaryBanner", "ValidationSummaryText", nameof(ImportProfileBuilderViewModel.ValidationSummary), viewModel);

        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ImportProfileBuilderViewModel.CurrentStep))
            {
                foreach (var box in _numericInputs)
                {
                    SyncNumericTextFromValue(box);
                }
            }
        };

        var scopeNote = new TextBlock
        {
            Text = viewModel.ValidationScopeNote,
            FontSize = 11.5,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap
        };

        var backButton = new Button
        {
            Name = "BackButton",
            Content = "< Back",
            MinWidth = 88,
            Command = viewModel.BackCommand,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };

        var nextButton = new Button
        {
            Name = "NextButton",
            Content = "Next >",
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        nextButton.Bind(IsEnabledProperty, new Binding(nameof(ImportProfileBuilderViewModel.CanGoNext)) { Source = viewModel });
        nextButton.Click += (_, _) =>
        {
            if (CommitAndValidateNumericInputs(viewModel))
            {
                viewModel.NextCommand.Execute(null);
            }
        };

        var validateButton = new Button
        {
            Name = "ValidateProfileButton",
            Content = "Validate",
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        validateButton.Click += (_, _) =>
        {
            if (CommitAndValidateNumericInputs(viewModel))
            {
                viewModel.Validate();
            }
        };

        var saveButton = new Button
        {
            Name = "SaveProfileButton",
            Content = "Save",
            MinWidth = 88,
            IsDefault = true,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        saveButton.Classes.Add("accent");
        saveButton.Bind(IsEnabledProperty, new Binding(nameof(ImportProfileBuilderViewModel.CanSave)) { Source = viewModel });
        saveButton.Click += (_, _) =>
        {
            if (CommitAndValidateNumericInputs(viewModel) && viewModel.TrySave())
            {
                Close(viewModel.SavedProfile);
            }
        };

        var cancelButton = new Button
        {
            Name = "CancelProfileButton",
            Content = "Cancel",
            MinWidth = 88,
            IsCancel = true,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        cancelButton.Click += (_, _) => Close(null);

        var footerButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { backButton, nextButton, validateButton, saveButton, cancelButton }
        };

        var pendingFooterText = new TextBlock
        {
            Name = "PendingVisualChangesFooterText",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        pendingFooterText.Bind(TextBlock.TextProperty, new Binding("VisualMapping.PendingVisualChangesWarning") { Source = viewModel });

        var pendingFooterBanner = new Border
        {
            Name = "PendingVisualChangesFooterBanner",
            Padding = new Thickness(8, 5),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Goldenrod,
            Child = pendingFooterText
        };
        pendingFooterBanner.Bind(IsVisibleProperty, new Binding("VisualMapping.HasPendingVisualChanges") { Source = viewModel });

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12
        };
        footerGrid.Children.Add(scopeNote);
        Grid.SetColumn(footerButtons, 1);
        footerGrid.Children.Add(footerButtons);

        var footerStack = new StackPanel
        {
            Spacing = 6,
            Children = { pendingFooterBanner, footerGrid }
        };

        var root = new Grid
        {
            Margin = new Thickness(14, 12),
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
            RowSpacing = 8
        };
        root.Children.Add(stepper);
        Grid.SetRow(topSampleBar, 1);
        root.Children.Add(topSampleBar);
        Grid.SetRow(splitGrid, 2);
        root.Children.Add(splitGrid);
        Grid.SetRow(validationBanner, 3);
        root.Children.Add(validationBanner);
        Grid.SetRow(footerStack, 4);
        root.Children.Add(footerStack);

        Closed += (_, _) => viewModel.Dispose();

        Content = root;
    }

    public static Task<ImportProfile?> ShowAsync(Window owner, ImportProfileBuilderViewModel viewModel) =>
        new ImportProfileBuilderWindow(viewModel).ShowDialog<ImportProfile?>(owner);

    private static ScrollViewer WrapScroll(Control content) => new()
    {
        Content = new Border
        {
            Padding = new Thickness(4, 10, 12, 10),
            Child = content
        }
    };

    private Control BuildStepperBar(ImportProfileBuilderViewModel vm)
    {
        var steps = new (ProfileBuilderStep Step, string Name, string Label)[]
        {
            (ProfileBuilderStep.SampleFile, "Step1Button", "1. Profile & Samples"),
            (ProfileBuilderStep.FilenameIdentification, "Step2Button", "2. Filename Rules"),
            (ProfileBuilderStep.DataStructure, "Step3Button", "3. Datalog Structure"),
            (ProfileBuilderStep.ColumnMapping, "Step4Button", "4. Column Mapping"),
            (ProfileBuilderStep.BinRulesAndValidation, "Step5Button", "5. Retention & Validation")
        };

        var panel = new WrapPanel
        {
            Name = "WizardStepper",
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 4
        };

        var buttons = new List<(ProfileBuilderStep Step, Button Button)>(steps.Length);
        foreach (var (step, name, label) in steps)
        {
            var btn = new Button
            {
                Name = name,
                Content = label,
                Command = vm.GoToStepCommand,
                CommandParameter = step,
                Padding = new Thickness(10, 5),
                FontSize = 12.5
            };
            buttons.Add((step, btn));
            panel.Children.Add(btn);
        }

        void RefreshStepperVisuals()
        {
            foreach (var (step, btn) in buttons)
            {
                if (vm.CurrentStep == step)
                {
                    if (!btn.Classes.Contains("accent"))
                    {
                        btn.Classes.Add("accent");
                    }
                }
                else
                {
                    btn.Classes.Remove("accent");
                }
            }
        }

        RefreshStepperVisuals();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ImportProfileBuilderViewModel.CurrentStep))
            {
                RefreshStepperVisuals();
            }
        };

        return new Border
        {
            Padding = new Thickness(6, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Gray,
            Child = panel
        };
    }

    private async Task<string?> PickSampleFileAsync(ImportProfileBuilderViewModel vm, string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = AvaloniaFtImportWizardDialogs.BuildFileTypeFilter(vm.AcceptedExtensions)
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private Control BuildGeneralTab(ImportProfileBuilderViewModel vm)
    {
        var nameBox = new TextBox
        {
            Name = "ProfileNameTextBox",
            PlaceholderText = "e.g. FT_LineA_Standard",
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 360
        };
        nameBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.ProfileName)) { Source = vm, Mode = BindingMode.TwoWay });
        if (!vm.IsEditMode)
        {
            Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => nameBox.Focus());
        }

        var origSampleBox = new TextBox
        {
            Name = "OriginalSamplePathTextBox",
            IsReadOnly = true,
            PlaceholderText = vm.IsOriginalSampleRequired
                ? "Required for new profiles..."
                : "Optional when editing existing profile...",
            MinWidth = 240
        };
        origSampleBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.OriginalSampleFilePath)) { Source = vm, Mode = BindingMode.OneWay });

        var browseOrigBtn = new Button { Name = "BrowseOriginalSampleButton", Content = "Browse..." };
        browseOrigBtn.Click += async (_, _) =>
        {
            var path = await PickSampleFileAsync(vm, "Select Original Sample FT Datalog File");
            if (!string.IsNullOrWhiteSpace(path))
            {
                vm.SetOriginalSampleFile(path);
            }
        };
        var clearOrigBtn = new Button
        {
            Name = "ClearOriginalSampleButton",
            Content = "Clear",
            Command = vm.ClearOriginalSampleCommand
        };

        var origRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 6
        };
        origRow.Children.Add(origSampleBox);
        Grid.SetColumn(browseOrigBtn, 1);
        origRow.Children.Add(browseOrigBtn);
        Grid.SetColumn(clearOrigBtn, 2);
        origRow.Children.Add(clearOrigBtn);

        var retestSampleBox = new TextBox
        {
            Name = "RetestSamplePathTextBox",
            IsReadOnly = true,
            PlaceholderText = "Optional Retest sample file...",
            MinWidth = 240
        };
        retestSampleBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.RetestSampleFilePath)) { Source = vm, Mode = BindingMode.OneWay });

        var browseRetestBtn = new Button { Name = "BrowseRetestSampleButton", Content = "Browse..." };
        browseRetestBtn.Click += async (_, _) =>
        {
            var path = await PickSampleFileAsync(vm, "Select Optional Retest Sample FT Datalog File");
            if (!string.IsNullOrWhiteSpace(path))
            {
                vm.SetRetestSampleFile(path);
            }
        };
        var clearRetestBtn = new Button
        {
            Name = "ClearRetestSampleButton",
            Content = "Clear",
            Command = vm.ClearRetestSampleCommand
        };

        var retestRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 6
        };
        retestRow.Children.Add(retestSampleBox);
        Grid.SetColumn(browseRetestBtn, 1);
        retestRow.Children.Add(browseRetestBtn);
        Grid.SetColumn(clearRetestBtn, 2);
        retestRow.Children.Add(clearRetestBtn);

        var extInput = new TextBox
        {
            Name = "NewExtensionTextBox",
            PlaceholderText = ".Reg.zip, .csv, .txt",
            Width = 220
        };
        extInput.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.NewExtensionText)) { Source = vm, Mode = BindingMode.TwoWay });

        var addExtBtn = new Button { Name = "AddExtensionButton", Content = "Add Extension", Command = vm.AddExtensionCommand };

        var extErrorText = new TextBlock
        {
            Name = "ExtensionInputErrorText",
            Foreground = Brushes.IndianRed,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        extErrorText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.ExtensionInputError)) { Source = vm });
        extErrorText.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.HasExtensionInputError)) { Source = vm });

        var extList = new ItemsControl
        {
            Name = "AcceptedExtensionsList",
            ItemsSource = vm.AcceptedExtensions,
            ItemTemplate = new FuncDataTemplate<string>((ext, _) =>
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2) };
                row.Children.Add(new TextBlock { Text = ext, VerticalAlignment = VerticalAlignment.Center, MinWidth = 140 });
                row.Children.Add(new Button
                {
                    Content = "Remove",
                    Command = vm.RemoveExtensionCommand,
                    CommandParameter = ext,
                    Padding = new Thickness(8, 2)
                });
                return row;
            })
        };

        var metaBadge = SetupDialogChrome.CreateBadge(new TextBlock { Text = $"Schema {vm.SchemaVersionText}" });
        var metaPanel = SetupDialogChrome.CreateCollapsibleSection(
            "Technical Identity (Read-Only)",
            metaBadge,
            new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = $"Profile ID: {vm.ProfileIdText}", Opacity = 0.75, FontSize = 12 },
                    new TextBlock { Text = $"Schema Version: {vm.SchemaVersionText}", Opacity = 0.75, FontSize = 12 }
                }
            },
            name: "TechnicalIdentitySection");

        var autoModeRadio = new RadioButton
        {
            Name = "AutoModeRadioButton",
            GroupName = "FilenameIdentificationMethod",
            Content = "Auto Mode (Default — guided visual rule detection from sample files)"
        };
        autoModeRadio.Bind(RadioButton.IsCheckedProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsAutoModeSelected)) { Source = vm, Mode = BindingMode.TwoWay });

        var manualModeRadio = new RadioButton
        {
            Name = "ManualModeRadioButton",
            GroupName = "FilenameIdentificationMethod",
            Content = "Advanced Manual Mode (AI-Assisted / Custom Regex — works without sample files)"
        };
        manualModeRadio.Bind(RadioButton.IsCheckedProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsManualModeSelected)) { Source = vm, Mode = BindingMode.TwoWay });

        var origSampleHeader = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 13 };
        origSampleHeader.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsOriginalSampleRequired))
        {
            Source = vm,
            Converter = new FuncValueConverter<bool, string>(req => req
                ? "Original Sample File (Required)"
                : "Original Sample File (Optional in Advanced Manual Mode)")
        });

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                CreateErrorBanner("GeneralErrorsBanner", "GeneralErrorsText", nameof(ImportProfileBuilderViewModel.GeneralErrors), vm),
                CreateCard("Profile Name", new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Display name shown in the Profile Manager and FT Import workflow.", Opacity = 0.72, FontSize = 12 },
                        nameBox
                    }
                }),
                CreateCard("Filename Identification Method", new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Choose Auto Mode for standard delimited filenames, or Advanced Manual Mode for complex formats.", Opacity = 0.72, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        autoModeRadio,
                        manualModeRadio
                    }
                }),
                new Border
                {
                    BorderBrush = new SolidColorBrush(Color.FromArgb(48, 128, 128, 128)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12),
                    Child = new StackPanel
                    {
                        Spacing = 8,
                        Children =
                        {
                            origSampleHeader,
                            new TextBlock { Text = "Drives live preview and suggests accepted file extensions. Never saved into the Profile.", Opacity = 0.72, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                            origRow
                        }
                    }
                },
                CreateCard("Retest Sample File (Optional)", new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Optional sample for comparing Retest filenames in Step 2. Never saved into the Profile.", Opacity = 0.72, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        retestRow
                    }
                }),
                CreateCard("Accepted File Extensions", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Supports simple (.Reg, .csv, .txt) and compound (.Reg.zip) extensions.", Opacity = 0.72, FontSize = 12 },
                        new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Children = { extInput, addExtBtn } },
                        extErrorText,
                        extList
                    }
                }),
                metaPanel
            }
        };
    }

    private Control BuildFilenameTab(ImportProfileBuilderViewModel vm)
    {
        var origNameText = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        origNameText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.OriginalSampleFileName)) { Source = vm });

        var retestNameText = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        retestNameText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.RetestSampleFileName)) { Source = vm });

        var delimBox = new TextBox { Name = "SegmentDelimitersTextBox", Width = 140, PlaceholderText = "e.g. _ or ._" };
        delimBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.SegmentDelimitersText)) { Source = vm, Mode = BindingMode.TwoWay });

        var suggestText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        suggestText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.SuggestedFilenameSummary)) { Source = vm });
        var applySuggestBtn = new Button
        {
            Name = "ApplySuggestedFilenameButton",
            Content = "Apply Suggestion",
            Command = vm.ApplySuggestedFilenameRulesCommand
        };
        var suggestBar = new Border
        {
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Goldenrod,
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8,
                Children = { suggestText }
            }
        };
        Grid.SetColumn(applySuggestBtn, 1);
        ((Grid)suggestBar.Child).Children.Add(applySuggestBtn);
        suggestBar.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.HasSuggestedFilenameRules)) { Source = vm });

        var roleCombo = new ComboBox
        {
            Name = "AssignRoleComboBox",
            ItemsSource = FilenameAssignmentRoles,
            Width = 170
        };
        roleCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ImportProfileBuilderViewModel.SelectedAssignmentRole)) { Source = vm, Mode = BindingMode.TwoWay });

        var segmentsItems = new ItemsControl
        {
            Name = "VisualSegmentsList",
            ItemsSource = vm.VisualSegments,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 }),
            ItemTemplate = new FuncDataTemplate<FilenameSegmentChip>((chip, _) =>
            {
                var stack = new StackPanel { Spacing = 2 };
                stack.Children.Add(new TextBlock
                {
                    Text = $"#{chip.Position}: {(string.IsNullOrEmpty(chip.Text) ? "<empty>" : chip.Text)}",
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12.5
                });
                if (chip.RetestText is not null && !string.Equals(chip.RetestText, chip.Text, StringComparison.Ordinal))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = $"Retest: {chip.RetestText}",
                        FontSize = 11,
                        Opacity = 0.8
                    });
                }
                if (chip.HasAssignedRoles)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = chip.AssignedRolesBadge,
                        FontSize = 11,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.DodgerBlue
                    });
                }

                var btn = new Button
                {
                    Content = stack,
                    Command = vm.AssignSegmentToSelectedRoleCommand,
                    CommandParameter = chip,
                    Padding = new Thickness(10, 6)
                };
                return btn;
            })
        };

        var origTokenBox = new TextBox { Name = "OriginalTokenTextBox", Width = 140, PlaceholderText = "Optional" };
        origTokenBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.OriginalToken)) { Source = vm, Mode = BindingMode.TwoWay });

        var retestMarkerBox = new TextBox { Name = "RetestMarkerTextBox", Width = 140, PlaceholderText = "e.g. R or RT" };
        retestMarkerBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.RetestMarker)) { Source = vm, Mode = BindingMode.TwoWay });

        Control BuildLiveCard(string heading, string propertyName, string cardName)
        {
            var host = new ContentControl { Name = cardName };
            host.Bind(ContentControl.ContentProperty, new Binding(propertyName)
            {
                Source = vm,
                Converter = new FuncValueConverter<FilenameLiveIdentificationCard?, Control?>(card =>
                {
                    if (card is null || !card.HasSample)
                    {
                        return new TextBlock
                        {
                            Text = card?.StatusText ?? "No sample selected",
                            Opacity = 0.68,
                            FontSize = 11.5,
                            TextWrapping = TextWrapping.Wrap
                        };
                    }

                    var body = new StackPanel { Spacing = 3 };
                    body.Children.Add(new TextBlock { Text = card.FileName, FontWeight = FontWeight.SemiBold, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis });
                    if (card.IsSuccess)
                    {
                        body.Children.Add(new TextBlock { Text = $"Lot ID: {card.LotId}", FontSize = 11.5 });
                        body.Children.Add(new TextBlock { Text = $"Stage: {card.TestStage} | Role: {card.Role}", FontSize = 11.5 });
                        body.Children.Add(new TextBlock { Text = $"Round: {card.RetestRound} | Part: {card.FilePart}", FontSize = 11.5 });
                    }
                    else
                    {
                        body.Children.Add(new TextBlock { Text = card.StatusText, Foreground = Brushes.IndianRed, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                    }
                    return body;
                })
            });

            return CreateCard(heading, host);
        }

        var comparisonGrid = new Grid
        {
            Name = "LiveFilenameComparisonCard",
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 8
        };
        var origCard = BuildLiveCard("Original Result", nameof(ImportProfileBuilderViewModel.OriginalIdentification), "OriginalLiveResultCard");
        var retestCard = BuildLiveCard("Retest Result", nameof(ImportProfileBuilderViewModel.RetestIdentification), "RetestLiveResultCard");
        comparisonGrid.Children.Add(origCard);
        Grid.SetColumn(retestCard, 1);
        comparisonGrid.Children.Add(retestCard);

        var modeCombo = new ComboBox
        {
            Name = "FilenameModeComboBox",
            ItemsSource = FilenameModes,
            Width = 200
        };
        modeCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ImportProfileBuilderViewModel.FilenameMode)) { Source = vm, Mode = BindingMode.TwoWay });

        var structuredPanel = new StackPanel
        {
            Name = "StructuredFilenamePanel",
            Spacing = 10,
            Children =
            {
                CreateFilenameFieldCard("LotIdField", vm.LotIdField),
                CreateFilenameFieldCard("TestStageField", vm.TestStageField),
                CreateCard("Retest Role & Round Fields", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        CreateFilenameFieldEditor("RetestRoleField", vm.RetestRoleField),
                        CreateFilenameFieldEditor("RetestRoundField", vm.RetestRoundField)
                    }
                }),
                CreateFilenameFieldCard("FilePartField", vm.FilePartField)
            }
        };
        structuredPanel.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsStructuredMode)) { Source = vm });

        var regexBox = new TextBox
        {
            Name = "AdvancedRegexPatternTextBox",
            PlaceholderText = "Full-filename .NET regular expression with named groups",
            AcceptsReturn = false
        };
        regexBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.AdvancedRegexPattern)) { Source = vm, Mode = BindingMode.TwoWay });

        var regexPanel = CreateCard("Advanced Regex Mode", new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Secondary mode for non-standard filenames. Structured settings remain preserved if you switch back.", Opacity = 0.72, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                regexBox
            }
        });
        regexPanel.Name = "AdvancedRegexPanel";
        regexPanel.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsRegexMode)) { Source = vm });

        var advancedExpander = new Expander
        {
            Name = "FilenameAdvancedExpander",
            Header = "Advanced Settings (Field Extraction Modes & Regex)",
            IsExpanded = vm.IsRegexMode,
            Content = new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 10,
                        LineSpacing = 6,
                        Children =
                        {
                            new TextBlock { Text = "Filename Matching Mode:", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold },
                            modeCombo
                        }
                    },
                    structuredPanel,
                    regexPanel
                }
            }
        };

        var manualToggle = new Avalonia.Controls.Primitives.ToggleButton
        {
            Name = "ManualSettingsToggleButton",
            Content = "Manual Settings",
            VerticalAlignment = VerticalAlignment.Center
        };
        manualToggle.Bind(
            Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(nameof(ImportProfileBuilderViewModel.IsManualSettingsExpanded)) { Source = vm, Mode = BindingMode.TwoWay });

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "Visual Filename Authoring", FontWeight = FontWeight.SemiBold, FontSize = 13 },
                        new TextBlock { Text = "Highlight characters in the sample stem, assign roles, and generate rules. Open Manual Settings for segment/regex editing.", Opacity = 0.72, FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
                    }
                }
            }
        };
        Grid.SetColumn(manualToggle, 1);
        headerRow.Children.Add(manualToggle);

        var manualV2Text = new TextBlock
        {
            Name = "ManualV2CapabilitiesText",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        manualV2Text.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.ManualV2SummaryText)) { Source = vm });

        var manualV2Banner = new Border
        {
            Name = "ManualV2CapabilitiesBanner",
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.DodgerBlue,
            Child = manualV2Text
        };
        manualV2Banner.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.HasV2Capabilities)) { Source = vm });

        var manualSettingsPanel = new StackPanel
        {
            Name = "ManualSettingsPanel",
            Spacing = 12,
            Children =
            {
                manualV2Banner,
                CreateCard("Sample Filenames & Segment Delimiters", new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Original:", Opacity = 0.7, FontSize = 11.5 },
                        origNameText,
                        new TextBlock { Text = "Retest (Optional):", Opacity = 0.7, FontSize = 11.5 },
                        retestNameText,
                        new WrapPanel
                        {
                            Orientation = Orientation.Horizontal,
                            ItemSpacing = 10,
                            LineSpacing = 6,
                            Children =
                            {
                                new TextBlock { Text = "Delimiter character(s):", VerticalAlignment = VerticalAlignment.Center },
                                delimBox
                            }
                        },
                        suggestBar
                    }
                }),
                CreateCard("Visual Segment Assignment (Multiple Roles May Share a Segment)", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new WrapPanel
                        {
                            Orientation = Orientation.Horizontal,
                            ItemSpacing = 8,
                            LineSpacing = 6,
                            Children =
                            {
                                new TextBlock { Text = "Assign Role:", VerticalAlignment = VerticalAlignment.Center },
                                roleCombo,
                                new TextBlock { Text = "Click a segment below to assign.", Opacity = 0.72, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center }
                            }
                        },
                        segmentsItems
                    }
                }),
                CreateCard("Retest Tokens & Round Extraction", new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 10,
                    LineSpacing = 6,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Children =
                            {
                                new TextBlock { Text = "Original Token:", VerticalAlignment = VerticalAlignment.Center },
                                origTokenBox
                            }
                        },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Children =
                            {
                                new TextBlock { Text = "Retest Marker:", VerticalAlignment = VerticalAlignment.Center },
                                retestMarkerBox
                            }
                        }
                    }
                }),
                advancedExpander
            }
        };
        manualSettingsPanel.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsManualSettingsExpanded)) { Source = vm });

        var autoContainer = new StackPanel
        {
            Name = "AutoFilenameModePanel",
            Spacing = 12,
            Children =
            {
                headerRow,
                BuildVisualSelectionCard(vm),
                comparisonGrid,
                manualSettingsPanel,
                BuildBatchValidationExpander(vm)
            }
        };
        autoContainer.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsAutoModeSelected)) { Source = vm });

        var manualContainer = BuildManualModePanel(vm);
        manualContainer.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.IsManualRegexMode)) { Source = vm });

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                CreateErrorBanner("FilenameErrorsBanner", "FilenameErrorsText", nameof(ImportProfileBuilderViewModel.FilenameErrors), vm),
                autoContainer,
                manualContainer
            }
        };
    }

    private Control BuildManualModePanel(ImportProfileBuilderViewModel vm)
    {
        var manual = vm.ManualMode;

        var copyPromptBtn = new Button { Name = "CopyAiPromptButton", Content = "Copy AI Prompt" };
        copyPromptBtn.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(manual.BuildAiPrompt());
                manual.ActionFeedbackText = "Copied self-contained AI Prompt to clipboard (no confidential filenames included).";
            }
        };

        var pasteAiBtn = new Button { Name = "PasteAiRulesButton", Content = "Paste AI Rules" };
        pasteAiBtn.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                var text = await clipboard.TryGetTextAsync();
                await manual.PreviewPastedAiPackageAsync(text);
            }
        };

        var feedbackText = new TextBlock
        {
            Name = "ManualActionFeedbackText",
            FontSize = 11.5,
            Foreground = Brushes.DodgerBlue,
            TextWrapping = TextWrapping.Wrap
        };
        feedbackText.Bind(TextBlock.TextProperty, new Binding(nameof(ManualFilenameModeViewModel.ActionFeedbackText)) { Source = manual });
        feedbackText.Bind(IsVisibleProperty, new Binding(nameof(ManualFilenameModeViewModel.ActionFeedbackText))
        {
            Source = manual,
            Converter = new FuncValueConverter<string?, bool>(s => !string.IsNullOrWhiteSpace(s))
        });

        // AI Package Preview Card
        var previewHost = new ContentControl { Name = "AiPackagePreviewContent" };
        previewHost.Bind(ContentControl.ContentProperty, new Binding(nameof(ManualFilenameModeViewModel.PendingPreview))
        {
            Source = manual,
            Converter = new FuncValueConverter<ManualAiPackagePreview?, Control?>(preview =>
            {
                if (preview is null) return null;

                var stack = new StackPanel { Spacing = 6 };
                if (!preview.IsValidPackage)
                {
                    stack.Children.Add(new TextBlock { Text = preview.VerificationStatusText, Foreground = Brushes.IndianRed, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                    foreach (var err in preview.PackageErrors.Take(10))
                    {
                        stack.Children.Add(new TextBlock { Text = "• " + err, Foreground = Brushes.IndianRed, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                    }
                    return stack;
                }

                stack.Children.Add(new TextBlock { Text = preview.VerificationStatusText, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                stack.Children.Add(new TextBlock { Text = $"Extensions: {string.Join(", ", preview.Package!.AcceptedExtensions)}", FontSize = 11.5 });
                foreach (var desc in preview.RuleDescriptions)
                {
                    stack.Children.Add(new TextBlock { Text = "• " + desc, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                }
                foreach (var map in preview.StageMappingDescriptions)
                {
                    stack.Children.Add(new TextBlock { Text = "Stage Mapping: " + map, FontSize = 11.5, Opacity = 0.85 });
                }
                if (preview.ExampleValidation is { Entries.Count: > 0 } exVal)
                {
                    stack.Children.Add(new TextBlock { Text = "Preview Examples:", FontWeight = FontWeight.SemiBold, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0) });
                    foreach (var entry in exVal.Entries.Take(10))
                    {
                        var rowText = entry.ExtractionSucceeded
                            ? $"  • [{entry.Outcome}] {entry.FileName} -> Lot={entry.LotId} | Stage={entry.TestStage} | Role={entry.RetestRole} | Rnd={entry.RetestRound?.ToString() ?? "-"} | Part={entry.FilePart?.ToString() ?? "-"}"
                            : $"  • [{entry.Outcome}] {entry.FileName} -> {entry.Diagnostic}";
                        stack.Children.Add(new TextBlock
                        {
                            Text = rowText,
                            FontSize = 11,
                            Foreground = entry.ExtractionSucceeded && entry.ExpectedValuesMatched != false ? Brushes.ForestGreen : Brushes.IndianRed,
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                }
                return stack;
            })
        });

        var previewCard = CreateCard("AI Rule Package Preview (Confirm Before Applying)", new StackPanel
        {
            Spacing = 8,
            Children =
            {
                previewHost,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        new Button { Name = "ApplyAiPackageButton", Content = "Apply Filename Rules", Command = manual.ConfirmApplyAiPackageCommand },
                        new Button { Name = "CancelAiPackageButton", Content = "Cancel", Command = manual.CancelAiPackagePreviewCommand }
                    }
                }
            }
        });
        previewCard.Name = "AiPackagePreviewCard";
        previewCard.Bind(IsVisibleProperty, new Binding(nameof(ManualFilenameModeViewModel.HasPendingPreview)) { Source = manual });

        // Concise Rule Summary Card
        var summaryText = new TextBlock { Name = "ManualRuleSummaryText", FontSize = 12, TextWrapping = TextWrapping.Wrap };
        summaryText.Bind(TextBlock.TextProperty, new Binding(nameof(ManualFilenameModeViewModel.RuleSummaryText)) { Source = manual });

        // Collapsed Advanced Rule Settings Expander
        var rulesList = new ItemsControl
        {
            Name = "ManualRulesListControl",
            ItemsSource = manual.Rules,
            ItemTemplate = new FuncDataTemplate<ManualFilenameRuleDraft>((rule, _) =>
            {
                if (rule is null)
                {
                    return new StackPanel();
                }

                var enabledBox = new CheckBox { Content = "Enabled" };
                enabledBox.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ManualFilenameRuleDraft.IsEnabled)) { Source = rule, Mode = BindingMode.TwoWay });

                var idBox = new TextBox { Width = 100, PlaceholderText = "Rule ID" };
                idBox.Bind(TextBox.TextProperty, new Binding(nameof(ManualFilenameRuleDraft.Id)) { Source = rule, Mode = BindingMode.TwoWay });

                var nameBox = new TextBox { Width = 150, PlaceholderText = "Rule Name" };
                nameBox.Bind(TextBox.TextProperty, new Binding(nameof(ManualFilenameRuleDraft.Name)) { Source = rule, Mode = BindingMode.TwoWay });

                var roleCombo = new ComboBox { Width = 100, ItemsSource = manual.AvailableRoles };
                roleCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ManualFilenameRuleDraft.Role)) { Source = rule, Mode = BindingMode.TwoWay });

                var retestCombo = new ComboBox { Width = 120, ItemsSource = manual.AvailableRetestSemantics };
                retestCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ManualFilenameRuleDraft.RetestSemantics)) { Source = rule, Mode = BindingMode.TwoWay });

                var fixedStageBox = new TextBox { Width = 110, PlaceholderText = "Fixed Stage (opt)" };
                fixedStageBox.Bind(TextBox.TextProperty, new Binding(nameof(ManualFilenameRuleDraft.FixedTestStage)) { Source = rule, Mode = BindingMode.TwoWay });

                var ignoreCaseBox = new CheckBox { Content = "Ignore Case" };
                ignoreCaseBox.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ManualFilenameRuleDraft.IgnoreCase)) { Source = rule, Mode = BindingMode.TwoWay });

                var patternBox = new TextBox { PlaceholderText = @".NET Regex (e.g. (?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv)", FontFamily = new FontFamily("Consolas, Courier New, monospace") };
                patternBox.Bind(TextBox.TextProperty, new Binding(nameof(ManualFilenameRuleDraft.Pattern)) { Source = rule, Mode = BindingMode.TwoWay });

                var removeBtn = new Button { Content = "Remove", Command = manual.RemoveRuleCommand, CommandParameter = rule, Padding = new Thickness(8, 2) };

                return new Border
                {
                    BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 3),
                    Child = new StackPanel
                    {
                        Spacing = 6,
                        Children =
                        {
                            new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Children = { enabledBox, idBox, nameBox, roleCombo, retestCombo, fixedStageBox, ignoreCaseBox, removeBtn } },
                            patternBox
                        }
                    }
                };
            })
        };

        var mappingsList = new ItemsControl
        {
            Name = "ManualStageMappingsListControl",
            ItemsSource = manual.StageMappings,
            ItemTemplate = new FuncDataTemplate<ManualStageMappingDraft>((m, _) =>
            {
                if (m is null)
                {
                    return new StackPanel();
                }

                var kindCombo = new ComboBox { Width = 100, ItemsSource = manual.AvailableMappingKinds };
                kindCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ManualStageMappingDraft.Kind)) { Source = m, Mode = BindingMode.TwoWay });

                var fromBox = new TextBox { Width = 120, PlaceholderText = "Retest Stage" };
                fromBox.Bind(TextBox.TextProperty, new Binding(nameof(ManualStageMappingDraft.RetestStage)) { Source = m, Mode = BindingMode.TwoWay });

                var toBox = new TextBox { Width = 120, PlaceholderText = "Canonical Stage" };
                toBox.Bind(TextBox.TextProperty, new Binding(nameof(ManualStageMappingDraft.CanonicalStage)) { Source = m, Mode = BindingMode.TwoWay });

                var removeBtn = new Button { Content = "Remove", Command = manual.RemoveStageMappingCommand, CommandParameter = m, Padding = new Thickness(8, 2) };

                return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2), Children = { kindCombo, fromBox, new TextBlock { Text = "->", VerticalAlignment = VerticalAlignment.Center }, toBox, removeBtn } };
            })
        };

        var manualExtInput = new TextBox { Width = 160, PlaceholderText = ".csv, .Reg.zip" };
        manualExtInput.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.NewExtensionText)) { Source = vm, Mode = BindingMode.TwoWay });

        var manualExtList = new ItemsControl
        {
            ItemsSource = vm.AcceptedExtensions,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4 }),
            ItemTemplate = new FuncDataTemplate<string>((ext, _) =>
            {
                if (ext is null)
                {
                    return new StackPanel();
                }

                return new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = ext, VerticalAlignment = VerticalAlignment.Center },
                        new Button { Content = "×", Command = vm.RemoveExtensionCommand, CommandParameter = ext, Padding = new Thickness(5, 1) }
                    }
                };
            })
        };

        var advancedExpander = new Expander
        {
            Name = "ManualAdvancedSettingsExpander",
            Header = "Advanced Rule Settings (Extensions, Regex Rules & Stage Mappings)",
            Content = new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Children = { new TextBlock { Text = "Extensions:", VerticalAlignment = VerticalAlignment.Center }, manualExtInput, new Button { Content = "Add", Command = vm.AddExtensionCommand }, manualExtList } },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            new Button { Name = "AddOriginalRuleButton", Content = "+ Original Rule", Command = manual.AddOriginalRuleCommand },
                            new Button { Name = "AddRetestRuleButton", Content = "+ Retest Rule", Command = manual.AddRetestRuleCommand }
                        }
                    },
                    rulesList,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            new TextBlock { Text = "Retest Stage Mappings:", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                            new Button { Name = "AddStageMappingButton", Content = "+ Stage Mapping", Command = manual.AddStageMappingCommand }
                        }
                    },
                    mappingsList
                }
            }
        };
        advancedExpander.Bind(Expander.IsExpandedProperty, new Binding(nameof(ManualFilenameModeViewModel.IsAdvancedSettingsExpanded)) { Source = manual, Mode = BindingMode.TwoWay });

        // Batch Validation Card
        var pasteBox = new TextBox
        {
            Name = "ManualBatchPasteTextBox",
            AcceptsReturn = true,
            Height = 58,
            PlaceholderText = "Paste filenames (one per line) or select files without reading datalog contents..."
        };
        pasteBox.Bind(TextBox.TextProperty, new Binding(nameof(ManualFilenameModeViewModel.BatchPasteText)) { Source = manual, Mode = BindingMode.TwoWay });

        var selectFilesBtn = new Button { Name = "ManualSelectBatchFilesButton", Content = "Select Files..." };
        selectFilesBtn.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null) return;
            var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Select Sample Datalog Filenames (Names Only)",
                AllowMultiple = true
            });
            if (files.Count > 0)
            {
                manual.AddBatchFileNames(files.Select(f => f.Name));
            }
        };

        var batchSummaryText = new TextBlock { Name = "ManualBatchSummaryText", FontWeight = FontWeight.SemiBold, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        batchSummaryText.Bind(TextBlock.TextProperty, new Binding(nameof(ManualFilenameModeViewModel.BatchSummaryText)) { Source = manual });

        var warningsText = new TextBlock { Name = "ManualBatchWarningsText", Foreground = Brushes.DarkOrange, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        warningsText.Bind(TextBlock.TextProperty, new Binding(nameof(ManualFilenameModeViewModel.BatchSemanticWarningsText)) { Source = manual });
        warningsText.Bind(IsVisibleProperty, new Binding(nameof(ManualFilenameModeViewModel.BatchSemanticWarningsText))
        {
            Source = manual,
            Converter = new FuncValueConverter<string?, bool>(s => !string.IsNullOrWhiteSpace(s))
        });

        var inputList = new ListBox
        {
            Name = "ManualBatchInputListBox",
            MaxHeight = 130,
            ItemsSource = manual.BatchInputItems,
            ItemTemplate = new FuncDataTemplate<BatchValidationInputRow>((row, _) =>
            {
                if (row is null)
                {
                    return new StackPanel();
                }

                var expLot = new TextBox { Width = 62, PlaceholderText = "Exp Lot" };
                expLot.Bind(TextBox.TextProperty, new Binding(nameof(BatchValidationInputRow.ExpectedLotId)) { Source = row, Mode = BindingMode.TwoWay });
                var expStage = new TextBox { Width = 58, PlaceholderText = "Exp Stg" };
                expStage.Bind(TextBox.TextProperty, new Binding(nameof(BatchValidationInputRow.ExpectedTestStage)) { Source = row, Mode = BindingMode.TwoWay });
                var expRole = new TextBox { Width = 58, PlaceholderText = "Role" };
                expRole.Bind(TextBox.TextProperty, new Binding(nameof(BatchValidationInputRow.ExpectedRetestRole)) { Source = row, Mode = BindingMode.TwoWay });
                var expRound = new TextBox { Width = 42, PlaceholderText = "Rnd" };
                expRound.Bind(TextBox.TextProperty, new Binding(nameof(BatchValidationInputRow.ExpectedRetestRound)) { Source = row, Mode = BindingMode.TwoWay });
                var expPart = new TextBox { Width = 42, PlaceholderText = "Part" };
                expPart.Bind(TextBox.TextProperty, new Binding(nameof(BatchValidationInputRow.ExpectedFilePart)) { Source = row, Mode = BindingMode.TwoWay });

                return new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = row.FileName, Width = 140, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                        expLot, expStage, expRole, expRound, expPart,
                        new Button { Content = "×", Command = manual.RemoveBatchInputItemCommand, CommandParameter = row, Padding = new Thickness(6, 1) }
                    }
                };
            })
        };

        var resultsList = new ListBox
        {
            Name = "ManualBatchResultsListBox",
            MaxHeight = 200,
            ItemsSource = manual.BatchResults,
            ItemTemplate = new FuncDataTemplate<ManualBatchValidationRow>((res, _) =>
            {
                if (res is null)
                {
                    return new StackPanel();
                }

                return new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"[{res.OutcomeBadge}] {res.FileName} -> Lot={res.LotId} | Stage={res.TestStage} | Role={res.Role} | Rnd={res.RetestRound} | Part={res.FilePart}",
                            FontSize = 11.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = res.Outcome == BatchFilenameOutcome.Matched ? Brushes.ForestGreen : Brushes.IndianRed,
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = $"Rule: {res.MatchedRuleText} | Expected: {res.ExpectedStatusText}{(string.IsNullOrEmpty(res.DiagnosticText) ? string.Empty : $" | {res.DiagnosticText}")}",
                            FontSize = 11,
                            Opacity = 0.85,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                };
            })
        };

        var includeContextBox = new CheckBox { Name = "IncludeRulesContextCheckBox", Content = "Include current rule context in report" };
        includeContextBox.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ManualFilenameModeViewModel.IncludeRulesContextInReport)) { Source = manual, Mode = BindingMode.TwoWay });

        var copyReportBtn = new Button { Name = "CopyValidationReportButton", Content = "Copy Validation Report" };
        copyReportBtn.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(manual.BuildCorrectionReport());
            }
        };

        var reportPrivacyText = new TextBlock
        {
            Name = "ReportPrivacySummaryText",
            FontSize = 11,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap
        };
        reportPrivacyText.Bind(TextBlock.TextProperty, new Binding(nameof(ManualFilenameModeViewModel.ReportPrivacySummaryText)) { Source = manual });

        var batchCard = CreateCard("Filename Validation & AI Correction", new StackPanel
        {
            Spacing = 8,
            Children =
            {
                pasteBox,
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 6,
                    LineSpacing = 4,
                    Children =
                    {
                        new Button { Name = "ManualAddBatchLinesButton", Content = "Add Lines", Command = manual.AddBatchLinesCommand },
                        selectFilesBtn,
                        new Button { Name = "ManualValidateBatchButton", Content = "Validate Filenames", Command = manual.ValidateBatchCommand },
                        new Button { Name = "ManualCancelBatchButton", Content = "Cancel", Command = manual.CancelBatchValidationCommand },
                        new Button { Name = "ManualClearBatchButton", Content = "Clear", Command = manual.ClearBatchInputCommand }
                    }
                },
                inputList,
                batchSummaryText,
                warningsText,
                resultsList,
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 4, Children = { copyReportBtn, includeContextBox } },
                reportPrivacyText
            }
        });
        batchCard.Name = "ManualBatchValidationCard";

        return new StackPanel
        {
            Name = "AdvancedManualModePanel",
            Spacing = 10,
            Children =
            {
                CreateCard("AI-Assisted Filename Rules (Recommended)", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "1. Copy AI Prompt and paste into your external AI assistant. 2. Paste the returned rule package back into YAT.", Opacity = 0.78, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { copyPromptBtn, pasteAiBtn } },
                        feedbackText
                    }
                }),
                previewCard,
                CreateCard("Current Filename Rules", summaryText),
                advancedExpander,
                batchCard
            }
        };
    }

    private Control BuildVisualSelectionCard(ImportProfileBuilderViewModel vm)
    {
        var visual = vm.VisualMapping;

        var stemBox = new TextBox
        {
            Name = "VisualSampleStemTextBox",
            IsReadOnly = true,
            ClearSelectionOnLostFocus = false,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            PlaceholderText = "Load a sample file in Step 1 to highlight filename characters"
        };
        stemBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.SampleStem)) { Source = visual });
        void SyncStemSelection()
        {
            var start = stemBox.SelectionStart;
            var end = stemBox.SelectionEnd;
            // Preserve the last highlighted range when the TextBox loses focus to Role ComboBox or Assign button.
            if (start == end && !stemBox.IsFocused && !stemBox.IsKeyboardFocusWithin)
            {
                return;
            }

            visual.UpdateTextSelection(start, end);
        }
        stemBox.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.SelectionStartProperty || args.Property == TextBox.SelectionEndProperty)
            {
                SyncStemSelection();
            }
        };
        stemBox.PointerReleased += (_, _) => SyncStemSelection();
        stemBox.KeyUp += (_, _) => SyncStemSelection();

        var extBadge = new TextBlock
        {
            Name = "VisualSampleExtensionText",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
            Opacity = 0.78
        };
        extBadge.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.SampleExtension))
        {
            Source = visual,
            Converter = new FuncValueConverter<string?, string>(e => string.IsNullOrEmpty(e) ? string.Empty : $"Ext: {e}")
        });

        var stemRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Children = { stemBox }
        };
        Grid.SetColumn(extBadge, 1);
        stemRow.Children.Add(extBadge);

        var selectionPreview = new TextBlock
        {
            Name = "VisualSelectionPreviewText",
            FontSize = 11.5,
            Opacity = 0.8
        };
        selectionPreview.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.CurrentTextSelectionPreview)) { Source = visual });

        var roleCombo = new ComboBox
        {
            Name = "VisualRoleComboBox",
            ItemsSource = visual.AvailableRoles,
            Width = 150
        };
        roleCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(VisualFilenameMappingViewModel.SelectedRole)) { Source = visual, Mode = BindingMode.TwoWay });

        var assignBtn = new Button
        {
            Name = "AssignVisualSelectionButton",
            Content = "Assign Selection",
            Command = visual.AssignVisualSelectionCommand
        };
        var clearAllBtn = new Button
        {
            Name = "ClearAllVisualSelectionsButton",
            Content = "Clear All",
            Command = visual.ClearAllVisualSelectionsCommand
        };

        var assignmentsList = new ItemsControl
        {
            Name = "VisualRoleAssignmentsList",
            ItemsSource = visual.RoleAssignments,
            ItemTemplate = new FuncDataTemplate<VisualRoleAssignmentDisplay>((item, _) =>
            {
                if (item is null)
                {
                    return new Border();
                }

                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("110,*,Auto"),
                    ColumnSpacing = 8,
                    Margin = new Thickness(0, 2)
                };
                row.Children.Add(new TextBlock
                {
                    Text = item.RoleLabel,
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var valText = new TextBlock
                {
                    Text = item.ValueDisplay,
                    FontSize = 11.5,
                    Opacity = item.IsAssigned ? 1.0 : 0.6,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(valText, 1);
                row.Children.Add(valText);

                var clearBtn = new Button
                {
                    Name = $"ClearVisualRole_{item.RoleLabel}",
                    Content = "Clear",
                    Padding = new Thickness(8, 2),
                    FontSize = 11,
                    IsEnabled = item.IsAssigned,
                    Command = visual.ClearVisualRoleCommand,
                    CommandParameter = item.Role
                };
                Grid.SetColumn(clearBtn, 2);
                row.Children.Add(clearBtn);
                return row;
            })
        };

        var retestStemBox = new TextBox
        {
            Name = "VisualRetestStemTextBox",
            IsReadOnly = true,
            ClearSelectionOnLostFocus = false,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            PlaceholderText = "Optional Retest sample stem"
        };
        retestStemBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.RetestSampleStem)) { Source = visual });
        void SyncRetestStemSelection()
        {
            var start = retestStemBox.SelectionStart;
            var end = retestStemBox.SelectionEnd;
            if (start == end && !retestStemBox.IsFocused && !retestStemBox.IsKeyboardFocusWithin)
            {
                return;
            }

            visual.UpdateRetestTextSelection(start, end);
        }
        retestStemBox.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.SelectionStartProperty || args.Property == TextBox.SelectionEndProperty)
            {
                SyncRetestStemSelection();
            }
        };
        retestStemBox.PointerReleased += (_, _) => SyncRetestStemSelection();
        retestStemBox.KeyUp += (_, _) => SyncRetestStemSelection();

        var retestExtBadge = new TextBlock
        {
            Name = "VisualRetestExtensionText",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
            Opacity = 0.78
        };
        retestExtBadge.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.RetestSampleExtension))
        {
            Source = visual,
            Converter = new FuncValueConverter<string?, string>(e => string.IsNullOrEmpty(e) ? string.Empty : $"Ext: {e}")
        });

        var retestStemRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Children = { retestStemBox }
        };
        Grid.SetColumn(retestExtBadge, 1);
        retestStemRow.Children.Add(retestExtBadge);

        var retestSelectionPreview = new TextBlock
        {
            Name = "VisualRetestSelectionPreviewText",
            FontSize = 11.5,
            Opacity = 0.8
        };
        retestSelectionPreview.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.CurrentRetestSelectionPreview)) { Source = visual });

        var retestRoleCombo = new ComboBox
        {
            Name = "VisualRetestRoleComboBox",
            ItemsSource = visual.RetestAvailableRoles,
            Width = 150
        };
        retestRoleCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(VisualFilenameMappingViewModel.RetestSelectedRole)) { Source = visual, Mode = BindingMode.TwoWay });

        var assignRetestBtn = new Button
        {
            Name = "AssignRetestSelectionButton",
            Content = "Assign Selection",
            Command = visual.AssignRetestSelectionCommand
        };
        var clearAllRetestBtn = new Button
        {
            Name = "ClearAllRetestSelectionsButton",
            Content = "Clear All",
            Command = visual.ClearAllRetestSelectionsCommand
        };

        var retestAssignmentsList = new ItemsControl
        {
            Name = "VisualRetestRoleAssignmentsList",
            ItemsSource = visual.RetestRoleAssignments,
            ItemTemplate = new FuncDataTemplate<VisualRoleAssignmentDisplay>((item, _) =>
            {
                if (item is null)
                {
                    return new Border();
                }

                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("110,*,Auto"),
                    ColumnSpacing = 8,
                    Margin = new Thickness(0, 2)
                };
                row.Children.Add(new TextBlock
                {
                    Text = item.RoleLabel,
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var valText = new TextBlock
                {
                    Text = item.ValueDisplay,
                    FontSize = 11.5,
                    Opacity = item.IsAssigned ? 1.0 : 0.6,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(valText, 1);
                row.Children.Add(valText);

                var clearBtn = new Button
                {
                    Name = $"ClearRetestRole_{item.RoleLabel}",
                    Content = "Clear",
                    Padding = new Thickness(8, 2),
                    FontSize = 11,
                    IsEnabled = item.IsAssigned,
                    Command = visual.ClearRetestRoleCommand,
                    CommandParameter = item.Role
                };
                Grid.SetColumn(clearBtn, 2);
                row.Children.Add(clearBtn);
                return row;
            })
        };

        var retestSection = new StackPanel
        {
            Name = "VisualRetestSampleSection",
            Spacing = 6,
            Children =
            {
                new Separator { Margin = new Thickness(0, 4) },
                new TextBlock { Text = "Retest Sample — Role: Retest (Automatic)", FontWeight = FontWeight.SemiBold, FontSize = 12 },
                retestStemRow,
                retestSelectionPreview,
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 8,
                    LineSpacing = 6,
                    Children = { retestRoleCombo, assignRetestBtn, clearAllRetestBtn }
                },
                retestAssignmentsList
            }
        };
        retestSection.Bind(IsVisibleProperty, new Binding(nameof(VisualFilenameMappingViewModel.HasRetestSample)) { Source = visual });

        var mapKindCombo = new ComboBox
        {
            Name = "StageMappingKindComboBox",
            ItemsSource = visual.AvailableMappingKinds,
            Width = 100
        };
        mapKindCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(VisualFilenameMappingViewModel.StageMappingKind)) { Source = visual, Mode = BindingMode.TwoWay });

        var mapRetestBox = new TextBox { Name = "MappingRetestStageTextBox", Width = 95, PlaceholderText = "Retest" };
        mapRetestBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.MappingRetestStage)) { Source = visual, Mode = BindingMode.TwoWay });

        var mapCanonicalBox = new TextBox { Name = "MappingCanonicalStageTextBox", Width = 95, PlaceholderText = "Canonical" };
        mapCanonicalBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.MappingCanonicalStage)) { Source = visual, Mode = BindingMode.TwoWay });

        var confirmMapBtn = new Button
        {
            Name = "ConfirmStageMappingButton",
            Content = "Confirm Mapping",
            Command = visual.ConfirmStageMappingCommand
        };

        var mapExamplesText = new TextBlock { Name = "StageMappingExamplesText", FontSize = 11.5, Opacity = 0.85, TextWrapping = TextWrapping.Wrap };
        mapExamplesText.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.StageMappingExamplesText)) { Source = visual });

        var mapStatusText = new TextBlock { Name = "StageMappingStatusText", FontSize = 11.5, Foreground = Brushes.DodgerBlue, TextWrapping = TextWrapping.Wrap };
        mapStatusText.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.StageMappingStatusText)) { Source = visual });

        var stageMappingSection = new Border
        {
            Name = "VisualStageMappingSection",
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Goldenrod,
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "TestStage Mapping (Retest -> Canonical Original)", FontWeight = FontWeight.SemiBold, FontSize = 12 },
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 6,
                        Children =
                        {
                            mapKindCombo,
                            mapRetestBox,
                            new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold },
                            mapCanonicalBox,
                            confirmMapBtn
                        }
                    },
                    mapExamplesText,
                    mapStatusText
                }
            }
        };
        stageMappingSection.Bind(IsVisibleProperty, new Binding(nameof(VisualFilenameMappingViewModel.ShowStageMappingSection)) { Source = visual });

        var prefDelimBox = new TextBox { Name = "VisualPreferredDelimitersTextBox", Width = 100, PlaceholderText = "_.-" };
        prefDelimBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.PreferredDelimitersText)) { Source = visual, Mode = BindingMode.TwoWay });

        var optPrefixCheck = new CheckBox { Name = "VisualAllowOptionalPrefixCheckBox", Content = "Optional prefix" };
        optPrefixCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(VisualFilenameMappingViewModel.AllowOptionalPrefix)) { Source = visual, Mode = BindingMode.TwoWay });

        var optRetestCheck = new CheckBox { Name = "VisualAllowOptionalRetestCheckBox", Content = "Optional retest segment" };
        optRetestCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(VisualFilenameMappingViewModel.AllowOptionalRetestSegment)) { Source = visual, Mode = BindingMode.TwoWay });

        var genOrigBox = new TextBox { Name = "VisualGenerationOriginalTokenTextBox", Width = 110, PlaceholderText = "Optional" };
        genOrigBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.GenerationOriginalToken)) { Source = visual, Mode = BindingMode.TwoWay });

        var genMarkerBox = new TextBox { Name = "VisualGenerationRetestMarkerTextBox", Width = 110, PlaceholderText = "e.g. RT" };
        genMarkerBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.GenerationRetestMarker)) { Source = visual, Mode = BindingMode.TwoWay });

        var optionsExpander = new Expander
        {
            Name = "VisualGenerationOptionsExpander",
            Header = "Generation Options",
            IsExpanded = false,
            Content = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemSpacing = 12,
                LineSpacing = 6,
                Margin = new Thickness(0, 4, 0, 0),
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = "Delimiters:", VerticalAlignment = VerticalAlignment.Center }, prefDelimBox } },
                    optPrefixCheck,
                    optRetestCheck,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = "Original Token:", VerticalAlignment = VerticalAlignment.Center }, genOrigBox } },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = "Retest Marker:", VerticalAlignment = VerticalAlignment.Center }, genMarkerBox } }
                }
            }
        };

        var generateBtn = new Button
        {
            Name = "GenerateCandidatesButton",
            Content = "Generate Candidate Rules",
            Command = visual.GenerateCandidatesCommand
        };
        var applyBtn = new Button
        {
            Name = "ApplyCandidateRuleButton",
            Content = "Apply Rule",
            Command = visual.ApplySelectedCandidateCommand
        };
        applyBtn.Classes.Add("accent");

        var genStatusText = new TextBlock
        {
            Name = "VisualGenerationStatusText",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        genStatusText.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.GenerationStatusText)) { Source = visual });

        var genDiagText = new TextBlock
        {
            Name = "VisualGenerationDiagnosticsText",
            FontSize = 11.5,
            Foreground = Brushes.IndianRed,
            TextWrapping = TextWrapping.Wrap
        };
        genDiagText.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.GenerationDiagnosticsText)) { Source = visual });
        genDiagText.Bind(IsVisibleProperty, new Binding(nameof(VisualFilenameMappingViewModel.HasGenerationDiagnostics)) { Source = visual });

        var candidatesList = new ListBox
        {
            Name = "GeneratedCandidatesListBox",
            MaxHeight = 170,
            ItemsSource = visual.Candidates,
            ItemTemplate = new FuncDataTemplate<FilenameRuleCandidate>((cand, _) =>
            {
                if (cand is null)
                {
                    return new Border();
                }

                var panel = new StackPanel { Spacing = 2, Margin = new Thickness(2, 3) };
                panel.Children.Add(new TextBlock
                {
                    Text = $"#{cand.Rank} {cand.Title} [{cand.Kind}, v{cand.RequiredSchemaVersion}] ({cand.MatchedSampleCount}/{cand.TotalSampleCount})",
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12
                });
                panel.Children.Add(new TextBlock
                {
                    Text = cand.Description,
                    FontSize = 11,
                    Opacity = 0.78,
                    TextWrapping = TextWrapping.Wrap
                });
                if (cand.PrimaryPreview is { } p)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = $"Original -> Lot: {p.LotId} | Stage: {p.TestStage} | Role: {p.TestRole} | Part: {p.FilePart?.ToString() ?? "-"}",
                        FontSize = 11,
                        Foreground = Brushes.DodgerBlue,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                if (cand.RetestPreview is { } rp)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = $"Retest -> Lot: {rp.LotId} | Canonical Stage: {rp.TestStage} | Role: {rp.TestRole} | Round: {rp.RetestRound?.ToString() ?? "-"} | Part: {rp.FilePart?.ToString() ?? "-"}",
                        FontSize = 11,
                        Foreground = Brushes.MediumSeaGreen,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                if (cand.RequiresStageMappingConfirmation)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Action required: Confirm TestStage mapping above before applying.",
                        FontSize = 11,
                        Foreground = Brushes.OrangeRed,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                if (cand.Warnings.Count > 0)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Warning: " + string.Join("; ", cand.Warnings),
                        FontSize = 11,
                        Foreground = Brushes.Goldenrod,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                return panel;
            })
        };
        candidatesList.Bind(ListBox.SelectedItemProperty, new Binding(nameof(VisualFilenameMappingViewModel.SelectedCandidate)) { Source = visual, Mode = BindingMode.TwoWay });
        candidatesList.Bind(IsVisibleProperty, new Binding(nameof(VisualFilenameMappingViewModel.HasCandidates)) { Source = visual });

        return CreateCard("Visual Selection & Candidate Rules (Authoring Helper)", new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Original Sample — Role: Original (Automatic)", FontWeight = FontWeight.SemiBold, FontSize = 12 },
                stemRow,
                selectionPreview,
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 8,
                    LineSpacing = 6,
                    Children = { roleCombo, assignBtn, clearAllBtn }
                },
                assignmentsList,
                retestSection,
                stageMappingSection,
                optionsExpander,
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 8,
                    LineSpacing = 6,
                    Children = { generateBtn, applyBtn }
                },
                genStatusText,
                genDiagText,
                candidatesList
            }
        });
    }

    private Control BuildBatchValidationExpander(ImportProfileBuilderViewModel vm)
    {
        var visual = vm.VisualMapping;

        var ruleSourceText = new TextBlock
        {
            Name = "BatchRuleSourceText",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Opacity = 0.85
        };
        ruleSourceText.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.BatchRuleSourceText)) { Source = visual });

        var pasteBox = new TextBox
        {
            Name = "BatchPasteTextBox",
            AcceptsReturn = true,
            Height = 64,
            PlaceholderText = "Paste multiple filenames here (one per line)..."
        };
        pasteBox.Bind(TextBox.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.BatchPasteText)) { Source = visual, Mode = BindingMode.TwoWay });

        var addLinesBtn = new Button
        {
            Name = "AddBatchLinesButton",
            Content = "Add Lines",
            Command = visual.AddBatchLinesCommand
        };

        var selectFilesBtn = new Button
        {
            Name = "SelectBatchFilesButton",
            Content = "Select Files..."
        };
        selectFilesBtn.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null)
            {
                return;
            }

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = true,
                Title = "Select Sample Filenames (Names Only)"
            });

            if (files is { Count: > 0 })
            {
                visual.AddBatchFileNames(files.Select(f => f.Name));
            }
        };

        var validateBtn = new Button
        {
            Name = "ValidateBatchButton",
            Content = "Validate Filenames",
            Command = visual.ValidateBatchCommand
        };
        var cancelBtn = new Button
        {
            Name = "CancelBatchButton",
            Content = "Cancel",
            Command = visual.CancelBatchValidationCommand
        };
        var clearBtn = new Button
        {
            Name = "ClearBatchButton",
            Content = "Clear List",
            Command = visual.ClearBatchInputCommand
        };

        var inputList = new ListBox
        {
            Name = "BatchInputListBox",
            MaxHeight = 150,
            ItemsSource = visual.BatchInputItems,
            ItemTemplate = new FuncDataTemplate<BatchValidationInputRow>((row, _) =>
            {
                if (row is null)
                {
                    return new Border();
                }

                var grid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("180,90,80,75,55,55,Auto"),
                    ColumnSpacing = 6,
                    Margin = new Thickness(0, 2)
                };
                grid.Children.Add(new TextBlock { Text = row.FileName, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis });

                TextBox MakeExpectedBox(string propName, string placeholder)
                {
                    var tb = new TextBox { PlaceholderText = placeholder, FontSize = 11, Padding = new Thickness(4, 2) };
                    tb.Bind(TextBox.TextProperty, new Binding(propName) { Source = row, Mode = BindingMode.TwoWay });
                    return tb;
                }

                var lotBox = MakeExpectedBox(nameof(BatchValidationInputRow.ExpectedLotId), "Exp Lot");
                Grid.SetColumn(lotBox, 1);
                grid.Children.Add(lotBox);

                var stageBox = MakeExpectedBox(nameof(BatchValidationInputRow.ExpectedTestStage), "Exp Stage");
                Grid.SetColumn(stageBox, 2);
                grid.Children.Add(stageBox);

                var roleBox = MakeExpectedBox(nameof(BatchValidationInputRow.ExpectedRetestRole), "Org/Ret");
                Grid.SetColumn(roleBox, 3);
                grid.Children.Add(roleBox);

                var roundBox = MakeExpectedBox(nameof(BatchValidationInputRow.ExpectedRetestRound), "Rnd");
                Grid.SetColumn(roundBox, 4);
                grid.Children.Add(roundBox);

                var partBox = MakeExpectedBox(nameof(BatchValidationInputRow.ExpectedFilePart), "Part");
                Grid.SetColumn(partBox, 5);
                grid.Children.Add(partBox);

                var removeBtn = new Button
                {
                    Content = "X",
                    Padding = new Thickness(6, 2),
                    FontSize = 11,
                    Command = visual.RemoveBatchInputItemCommand,
                    CommandParameter = row
                };
                Grid.SetColumn(removeBtn, 6);
                grid.Children.Add(removeBtn);

                return grid;
            })
        };

        var summaryText = new TextBlock
        {
            Name = "BatchSummaryText",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        summaryText.Bind(TextBlock.TextProperty, new Binding(nameof(VisualFilenameMappingViewModel.BatchSummaryText)) { Source = visual });

        var resultsList = new ListBox
        {
            Name = "BatchResultsListBox",
            MaxHeight = 180,
            ItemsSource = visual.BatchResults,
            ItemTemplate = new FuncDataTemplate<BatchValidationResultRow>((res, _) =>
            {
                if (res is null)
                {
                    return new Border();
                }

                var stack = new StackPanel { Spacing = 2, Margin = new Thickness(2, 3) };
                stack.Children.Add(new TextBlock
                {
                    Text = $"{res.FileName}  |  {res.ExtractionStatusText}  |  Expected: {res.ExpectedStatusText}",
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 11.5,
                    Foreground = !res.ExtractionSucceeded
                        ? Brushes.IndianRed
                        : (res.ExpectedValuesMatched == false ? Brushes.Goldenrod : Brushes.SeaGreen)
                });
                stack.Children.Add(new TextBlock
                {
                    Text = $"Lot: {res.LotIdText} | Stage: {res.TestStageText} | Role: {res.RetestRoleText} | Round: {res.RetestRoundText} | Part: {res.FilePartText}",
                    FontSize = 11,
                    Opacity = 0.85
                });
                if (!string.IsNullOrEmpty(res.DetailsText))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = res.DetailsText,
                        FontSize = 11,
                        Foreground = Brushes.IndianRed,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                return stack;
            })
        };

        return new Expander
        {
            Name = "BatchValidationExpander",
            Header = "Multiple Filename Validation (Optional)",
            IsExpanded = false,
            Content = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    ruleSourceText,
                    pasteBox,
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 6,
                        Children = { addLinesBtn, selectFilesBtn, validateBtn, cancelBtn, clearBtn }
                    },
                    inputList,
                    summaryText,
                    resultsList
                }
            }
        };
    }

    private Control BuildStructureTab(ImportProfileBuilderViewModel vm)
    {
        var delimCombo = new ComboBox
        {
            Name = "DelimiterPresetComboBox",
            ItemsSource = DelimiterPresets,
            Width = 160
        };
        delimCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ImportProfileBuilderViewModel.DelimiterPreset)) { Source = vm, Mode = BindingMode.TwoWay });

        var customDelimBox = new TextBox { Name = "CustomDelimiterTextBox", Width = 120, PlaceholderText = "Custom" };
        customDelimBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.CustomDelimiter)) { Source = vm, Mode = BindingMode.TwoWay });
        customDelimBox.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.ShowCustomDelimiter)) { Source = vm });

        var rowSummaryText = new TextBlock
        {
            Name = "RowRoleSummaryText",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.Wrap
        };
        rowSummaryText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.RowRoleSummaryText)) { Source = vm });

        var clearOptionalRowPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 4,
            Children =
            {
                new Button { Content = "Clear Target", Command = vm.ClearOptionalRowRoleCommand, CommandParameter = PreviewRowRole.Target, Padding = new Thickness(8, 3), FontSize = 11.5 },
                new Button { Content = "Clear Unit", Command = vm.ClearOptionalRowRoleCommand, CommandParameter = PreviewRowRole.Unit, Padding = new Thickness(8, 3), FontSize = 11.5 },
                new Button { Content = "Clear LSL", Command = vm.ClearOptionalRowRoleCommand, CommandParameter = PreviewRowRole.Lsl, Padding = new Thickness(8, 3), FontSize = 11.5 },
                new Button { Content = "Clear USL", Command = vm.ClearOptionalRowRoleCommand, CommandParameter = PreviewRowRole.Usl, Padding = new Thickness(8, 3), FontSize = 11.5 }
            }
        };

        var advancedStructureExpander = new Expander
        {
            Name = "StructureAdvancedExpander",
            Header = "Advanced Settings (Manual Fixed Row & Keyword Matching)",
            IsExpanded = !vm.HasOriginalSampleFile,
            Content = new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    CreateRowIdentifierCard("HeaderRow", vm.HeaderRow),
                    CreateRowIdentifierCard("DataStartRow", vm.DataStartRow),
                    CreateRowIdentifierCard("UnitRow", vm.UnitRow),
                    CreateRowIdentifierCard("TargetRow", vm.TargetRow),
                    CreateRowIdentifierCard("LslRow", vm.LslRow),
                    CreateRowIdentifierCard("UslRow", vm.UslRow)
                }
            }
        };

        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                CreateErrorBanner("StructureErrorsBanner", "StructureErrorsText", nameof(ImportProfileBuilderViewModel.StructureErrors), vm),
                CreateCard("Field Delimiter", new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 10,
                    LineSpacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Delimiter:", VerticalAlignment = VerticalAlignment.Center },
                        delimCombo,
                        customDelimBox
                    }
                }),
                CreateCard("Row Role Mapping (Primary: Right-Click Rows in Sample Preview)", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "Right-click any row in Sample Preview to assign Header (required), Data Start (required), Target, Unit, LSL, or USL.",
                            Opacity = 0.72,
                            FontSize = 11.5,
                            TextWrapping = TextWrapping.Wrap
                        },
                        rowSummaryText,
                        clearOptionalRowPanel
                    }
                }),
                advancedStructureExpander
            }
        };
    }

    private Control BuildColumnsTab(ImportProfileBuilderViewModel vm)
    {
        var colSummaryText = new TextBlock
        {
            Name = "ColumnMappingSummaryText",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.Wrap
        };
        colSummaryText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.ColumnMappingSummaryText)) { Source = vm });

        var physColCombo = new ComboBox
        {
            Name = "PhysicalColumnComboBox",
            ItemsSource = vm.Preview.PhysicalColumns,
            MinWidth = 200,
            MaxWidth = 300,
            ItemTemplate = new FuncDataTemplate<PhysicalPreviewColumn>((c, _) => new TextBlock
            {
                Text = c?.DisplayLabel ?? string.Empty,
                TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        physColCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ImportProfileBuilderViewModel.SelectedPhysicalColumn)) { Source = vm, Mode = BindingMode.TwoWay });

        var quickModeCombo = new ComboBox
        {
            Name = "QuickSplitModeComboBox",
            ItemsSource = CompositeSplitModes,
            Width = 125
        };
        quickModeCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ImportProfileBuilderViewModel.QuickSplitMode)) { Source = vm, Mode = BindingMode.TwoWay });

        var quickSepBox = new TextBox
        {
            Name = "QuickSplitSeparatorTextBox",
            Width = 70,
            PlaceholderText = "/"
        };
        quickSepBox.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.QuickSplitLiteralSeparator)) { Source = vm, Mode = BindingMode.TwoWay });
        quickSepBox.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.ShowQuickSplitLiteralSeparator)) { Source = vm });

        var splitBtn = new Button
        {
            Name = "SplitColumnButton",
            Content = "Split Column",
            Command = vm.SplitSelectedPhysicalColumnCommand
        };
        var undoSplitBtn = new Button
        {
            Name = "UndoSplitButton",
            Content = "Undo Split",
            Command = vm.UndoLastSplitCommand
        };

        var quickSplitStatus = new TextBlock
        {
            Name = "QuickSplitStatusText",
            FontSize = 11.5,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        };
        quickSplitStatus.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.QuickSplitStatusText)) { Source = vm });
        quickSplitStatus.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.HasQuickSplitStatus)) { Source = vm });

        var previewColumnsRoleList = new ItemsControl
        {
            Name = "PreviewColumnsRoleList",
            ItemsSource = vm.Preview.PreviewColumns,
            ItemTemplate = new FuncDataTemplate<PreviewColumnHeaderModel>((col, _) =>
            {
                var roleLabel = col.AssignedRole == PreviewColumnRole.None ? "Measurement" : col.RoleBadgeText;
                var row = new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 6,
                    LineSpacing = 4,
                    Margin = new Thickness(0, 2)
                };
                row.Children.Add(new TextBlock
                {
                    Text = $"{col.DisplayHeader} ({roleLabel})",
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 160,
                    FontSize = 12
                });
                row.Children.Add(new Button { Content = "BIN", Command = vm.AssignBinPreviewColumnCommand, CommandParameter = col, Padding = new Thickness(6, 2), FontSize = 11 });
                row.Children.Add(new Button { Content = "SITE", Command = vm.AssignSitePreviewColumnCommand, CommandParameter = col, Padding = new Thickness(6, 2), FontSize = 11 });
                row.Children.Add(new Button
                {
                    Content = col.AssignedRole == PreviewColumnRole.Ignored ? "Unignore" : "Ignore",
                    Command = vm.ToggleIgnorePreviewColumnCommand,
                    CommandParameter = col,
                    Padding = new Thickness(6, 2),
                    FontSize = 11
                });
                return row;
            })
        };

        var ignoredItems = new ItemsControl
        {
            Name = "IgnoredColumnsList",
            ItemsSource = vm.IgnoredColumns,
            ItemTemplate = new FuncDataTemplate<ColumnSelectorDraft>((draft, _) =>
            {
                var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Margin = new Thickness(0, 3) };
                row.Children.Add(CreateColumnSelectorInline(draft));
                row.Children.Add(new Button
                {
                    Content = "Remove",
                    Command = vm.RemoveIgnoredColumnCommand,
                    CommandParameter = draft,
                    Padding = new Thickness(8, 2)
                });
                return row;
            })
        };

        var compositeItems = new ItemsControl
        {
            Name = "CompositeFieldsList",
            ItemsSource = vm.CompositeFields,
            ItemTemplate = new FuncDataTemplate<CompositeFieldDraft>((draft, _) =>
            {
                var splitModeCombo = new ComboBox { ItemsSource = CompositeSplitModes, Width = 125 };
                splitModeCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(CompositeFieldDraft.SplitMode)) { Source = draft, Mode = BindingMode.TwoWay });

                var sepBox = new TextBox { Width = 80, PlaceholderText = "/" };
                sepBox.Bind(TextBox.TextProperty, new Binding(nameof(CompositeFieldDraft.Separator)) { Source = draft, Mode = BindingMode.TwoWay });

                var sepInputGroup = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Separator:", VerticalAlignment = VerticalAlignment.Center },
                        sepBox
                    }
                };
                sepInputGroup.Bind(IsVisibleProperty, new Binding(nameof(CompositeFieldDraft.ShowLiteralSeparator)) { Source = draft });

                var newOutBox = new TextBox { Width = 180, PlaceholderText = "New output column name" };
                newOutBox.Bind(TextBox.TextProperty, new Binding(nameof(CompositeFieldDraft.NewOutputName)) { Source = draft, Mode = BindingMode.TwoWay });

                var outputsList = new ItemsControl
                {
                    ItemsSource = draft.OutputNames,
                    ItemTemplate = new FuncDataTemplate<CompositeOutputNameItem>((item, _) =>
                    {
                        var nameBox = new TextBox { Width = 180 };
                        nameBox.Bind(TextBox.TextProperty, new Binding(nameof(CompositeOutputNameItem.Name)) { Source = item, Mode = BindingMode.TwoWay });
                        return new WrapPanel
                        {
                            Orientation = Orientation.Horizontal,
                            ItemSpacing = 6,
                            LineSpacing = 4,
                            Margin = new Thickness(0, 2),
                            Children =
                            {
                                nameBox,
                                new Button { Content = "Up", Command = draft.MoveOutputUpCommand, CommandParameter = item, Padding = new Thickness(6, 2) },
                                new Button { Content = "Down", Command = draft.MoveOutputDownCommand, CommandParameter = item, Padding = new Thickness(6, 2) },
                                new Button { Content = "Remove", Command = draft.RemoveOutputNameCommand, CommandParameter = item, Padding = new Thickness(6, 2) }
                            }
                        };
                    })
                };

                return CreateCard("Composite Field Rule", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        CreateColumnSelectorInline(draft.SourceColumn),
                        new WrapPanel
                        {
                            Orientation = Orientation.Horizontal,
                            ItemSpacing = 10,
                            LineSpacing = 6,
                            Children =
                            {
                                new TextBlock { Text = "Split:", VerticalAlignment = VerticalAlignment.Center },
                                splitModeCombo,
                                sepInputGroup,
                                new Button { Content = "Remove Rule", Command = vm.RemoveCompositeFieldCommand, CommandParameter = draft }
                            }
                        },
                        new WrapPanel
                        {
                            Orientation = Orientation.Horizontal,
                            ItemSpacing = 8,
                            LineSpacing = 6,
                            Children =
                            {
                                new TextBlock { Text = "Outputs (ordered):", VerticalAlignment = VerticalAlignment.Center },
                                newOutBox,
                                new Button { Content = "Add Output", Command = draft.AddOutputNameCommand }
                            }
                        },
                        outputsList
                    }
                });
            })
        };

        var advancedColumnsExpander = new Expander
        {
            Name = "ColumnsAdvancedExpander",
            Header = "Advanced Settings (Manual HeaderName / Index Selectors)",
            IsExpanded = !vm.HasOriginalSampleFile,
            Content = new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    CreateCard("Bin Column (Required)", CreateColumnSelectorInline(vm.BinColumn)),
                    CreateCard("Site Column (Optional)", CreateOptionalColumnSelector(vm.SiteColumn)),
                    CreateCard("Ignored Columns", new StackPanel
                    {
                        Spacing = 8,
                        Children =
                        {
                            new Button { Name = "AddIgnoredColumnButton", Content = "Add Ignored Column", Command = vm.AddIgnoredColumnCommand, HorizontalAlignment = HorizontalAlignment.Left },
                            ignoredItems
                        }
                    })
                }
            }
        };

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                CreateErrorBanner("ColumnsErrorsBanner", "ColumnsErrorsText", nameof(ImportProfileBuilderViewModel.ColumnsErrors), vm),
                CreateCard("Column Mapping Summary", new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        colSummaryText,
                        new Button { Content = "Clear SITE", Command = vm.ClearSiteColumnCommand, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 3), FontSize = 11.5 }
                    }
                }),
                CreateCard("Split Physical Column (Composite Field Rules)", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Select a physical column and click Split Column. Output count is suggested from actual sample data.", Opacity = 0.72, FontSize = 11.5, TextWrapping = TextWrapping.Wrap },
                        new WrapPanel
                        {
                            Orientation = Orientation.Horizontal,
                            ItemSpacing = 8,
                            LineSpacing = 6,
                            Children = { physColCombo, quickModeCombo, quickSepBox, splitBtn, undoSplitBtn }
                        },
                        quickSplitStatus,
                        new Button { Name = "AddCompositeFieldButton", Content = "Add Composite Rule", Command = vm.AddCompositeFieldCommand, HorizontalAlignment = HorizontalAlignment.Left },
                        compositeItems
                    }
                }),
                CreateCard("Direct Column Roles (Unassigned = Measurement)", new ScrollViewer
                {
                    MaxHeight = 200,
                    Content = previewColumnsRoleList
                }),
                advancedColumnsExpander
            }
        };
    }

    private Control BuildBinMissingTab(ImportProfileBuilderViewModel vm)
    {
        var goodInput = new TextBox { Name = "NewGoodBinTextBox", Width = 140, PlaceholderText = "e.g. 1, 01, 001" };
        goodInput.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.NewGoodBinText)) { Source = vm, Mode = BindingMode.TwoWay });
        var goodList = CreateStringTokenList(vm.GoodBins, vm.RemoveGoodBinCommand);

        var failInput = new TextBox { Name = "NewNonRetestFailBinTextBox", Width = 140, PlaceholderText = "e.g. 2, 05" };
        failInput.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.NewNonRetestFailBinText)) { Source = vm, Mode = BindingMode.TwoWay });
        var failList = CreateStringTokenList(vm.NonRetestFailBins, vm.RemoveNonRetestFailBinCommand);

        var blankCheck = new CheckBox
        {
            Name = "IncludeBlankMissingMarkerCheckBox",
            Content = "Treat Blank (empty cell) as Missing"
        };
        blankCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ImportProfileBuilderViewModel.IncludeBlankMissingMarker)) { Source = vm, Mode = BindingMode.TwoWay });

        var markerInput = new TextBox { Name = "NewMissingMarkerTextBox", Width = 160, PlaceholderText = "Custom marker" };
        markerInput.Bind(TextBox.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.NewMissingMarkerText)) { Source = vm, Mode = BindingMode.TwoWay });
        var markerList = CreateStringTokenList(vm.CustomMissingMarkers, vm.RemoveMissingMarkerCommand);

        var policyCombo = new ComboBox
        {
            Name = "MissingPolicyComboBox",
            ItemsSource = MissingPolicies,
            Width = 180
        };
        policyCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ImportProfileBuilderViewModel.MissingPolicy)) { Source = vm, Mode = BindingMode.TwoWay });

        var observedBinsList = new ItemsControl
        {
            Name = "ObservedSampleBinsList",
            ItemsSource = vm.ObservedSampleBins,
            ItemTemplate = new FuncDataTemplate<ObservedSampleBinItem>((item, _) =>
            {
                var chk = new CheckBox
                {
                    Content = $"Bin '{item.Bin}' ({item.RowCount} row(s)) — {item.CategoryLabel}",
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 220
                };
                chk.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ObservedSampleBinItem.IsSelected)) { Source = item, Mode = BindingMode.TwoWay });

                return new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 6,
                    LineSpacing = 4,
                    Margin = new Thickness(0, 2),
                    Children =
                    {
                        chk,
                        new Button { Content = "Good", Command = vm.ClassifyObservedBinAsGoodCommand, CommandParameter = item, Padding = new Thickness(6, 2), FontSize = 11 },
                        new Button { Content = "Fail", Command = vm.ClassifyObservedBinAsNonRetestFailCommand, CommandParameter = item, Padding = new Thickness(6, 2), FontSize = 11 },
                        new Button { Content = "Retest", Command = vm.ClassifyObservedBinAsRetestEligibleCommand, CommandParameter = item, Padding = new Thickness(6, 2), FontSize = 11 }
                    }
                };
            })
        };

        var observedBinsCard = CreateCard("Sample Bin Discovery (Bounded Sample)", new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = vm.ObservedBinsNote, Opacity = 0.75, FontSize = 11.5, TextWrapping = TextWrapping.Wrap },
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 6,
                    LineSpacing = 4,
                    Children =
                    {
                        new Button { Name = "BatchGoodBinsButton", Content = "Selected -> Good", Command = vm.BatchClassifySelectedBinsAsGoodCommand, Padding = new Thickness(8, 3), FontSize = 11.5 },
                        new Button { Name = "BatchFailBinsButton", Content = "Selected -> Fail", Command = vm.BatchClassifySelectedBinsAsNonRetestFailCommand, Padding = new Thickness(8, 3), FontSize = 11.5 },
                        new Button { Name = "BatchRetestBinsButton", Content = "Selected -> Retest", Command = vm.BatchClassifySelectedBinsAsRetestEligibleCommand, Padding = new Thickness(8, 3), FontSize = 11.5 }
                    }
                },
                observedBinsList
            }
        });
        observedBinsCard.Name = "ObservedSampleBinsCard";
        observedBinsCard.Bind(IsVisibleProperty, new Binding(nameof(ImportProfileBuilderViewModel.HasObservedSampleBins)) { Source = vm });

        var configStatusText = new TextBlock { Name = "FinalConfigurationStatusText", FontWeight = FontWeight.SemiBold, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        configStatusText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.ConfigurationStatusText)) { Source = vm });

        var sampleStatusText = new TextBlock { Name = "FinalSampleStatusText", FontSize = 12, Opacity = 0.85, TextWrapping = TextWrapping.Wrap };
        sampleStatusText.Bind(TextBlock.TextProperty, new Binding(nameof(ImportProfileBuilderViewModel.SampleValidationStatusText)) { Source = vm });

        var stepSummaryList = new ItemsControl
        {
            Name = "StepSummariesList",
            ItemsSource = vm.StepSummaries,
            ItemTemplate = new FuncDataTemplate<WizardStepSummaryItem>((s, _) =>
            {
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 8,
                    Margin = new Thickness(0, 2)
                };
                row.Children.Add(new TextBlock
                {
                    Text = $"{s.Title}: {s.StatusText}",
                    Foreground = s.IsValid ? Brushes.ForestGreen : Brushes.IndianRed,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var jumpBtn = new Button
                {
                    Content = "Open Step",
                    Command = vm.GoToStepCommand,
                    CommandParameter = s.Step,
                    Padding = new Thickness(8, 2),
                    FontSize = 11
                };
                Grid.SetColumn(jumpBtn, 1);
                row.Children.Add(jumpBtn);
                return row;
            })
        };

        var finalValidationCard = CreateCard("Five-Step Summary & Final Validation", new StackPanel
        {
            Spacing = 8,
            Children =
            {
                configStatusText,
                sampleStatusText,
                stepSummaryList
            }
        });
        finalValidationCard.Name = "FinalValidationSummaryCard";

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                CreateErrorBanner("BinMissingErrorsBanner", "BinMissingErrorsText", nameof(ImportProfileBuilderViewModel.BinMissingErrors), vm),
                observedBinsCard,
                CreateCard("Good Bins (Exact String; Leading Zeros Preserved)", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Values are matched as exact strings (\"1\", \"01\", and \"001\" remain distinct).", Opacity = 0.72, FontSize = 12 },
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { goodInput, new Button { Name = "AddGoodBinButton", Content = "Add Good Bin", Command = vm.AddGoodBinCommand } } },
                        goodList
                    }
                }),
                CreateCard("Non-Retest Fail Bins (Exact String)", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { failInput, new Button { Name = "AddNonRetestFailBinButton", Content = "Add Fail Bin", Command = vm.AddNonRetestFailBinCommand } } },
                        failList
                    }
                }),
                CreateCard("Missing Value Rules", new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 10,
                            Children =
                            {
                                new TextBlock { Text = "Missing Value Policy:", VerticalAlignment = VerticalAlignment.Center },
                                policyCombo
                            }
                        },
                        new TextBlock { Text = vm.MissingPolicyNote, Opacity = 0.72, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        blankCheck,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Children =
                            {
                                new TextBlock { Text = "Quick Add:", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 },
                                new Button { Content = "N/A", Command = vm.AddPresetMissingMarkerCommand, CommandParameter = "N/A", Padding = new Thickness(8, 2) },
                                new Button { Content = "NULL", Command = vm.AddPresetMissingMarkerCommand, CommandParameter = "NULL", Padding = new Thickness(8, 2) },
                                new Button { Content = "*****", Command = vm.AddPresetMissingMarkerCommand, CommandParameter = "*****", Padding = new Thickness(8, 2) }
                            }
                        },
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { markerInput, new Button { Name = "AddMissingMarkerButton", Content = "Add Marker", Command = vm.AddMissingMarkerCommand } } },
                        markerList,
                        new TextBlock { Text = vm.MissingPolicyNote, Opacity = 0.72, FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
                    }
                }),
                finalValidationCard
            }
        };
    }

    private Control CreateFilenameFieldCard(string namePrefix, FilenameFieldDraft draft) =>
        CreateCard(draft.Label, CreateFilenameFieldEditor(namePrefix, draft));

    private Control CreateFilenameFieldEditor(string namePrefix, FilenameFieldDraft draft)
    {
        var kindCombo = new ComboBox { Name = $"{namePrefix}KindCombo", ItemsSource = FilenameFieldKinds, Width = 150 };
        kindCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(FilenameFieldDraft.Kind)) { Source = draft, Mode = BindingMode.TwoWay });

        var segBox = CreateIntBox($"{namePrefix}SegmentBox", nameof(FilenameFieldDraft.SegmentPosition), draft);
        var segGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new TextBlock { Text = "Segment # (1-based):", VerticalAlignment = VerticalAlignment.Center }, segBox }
        };
        segGroup.Bind(IsVisibleProperty, new Binding(nameof(FilenameFieldDraft.ShowSegmentPosition)) { Source = draft });

        var markerBox = new TextBox { Name = $"{namePrefix}MarkerBox", Width = 80, PlaceholderText = "e.g. ." };
        markerBox.Bind(TextBox.TextProperty, new Binding(nameof(FilenameFieldDraft.Marker)) { Source = draft, Mode = BindingMode.TwoWay });
        var occBox = CreateIntBox($"{namePrefix}OccurrenceBox", nameof(FilenameFieldDraft.MarkerOccurrence), draft);
        var markerGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Marker:", VerticalAlignment = VerticalAlignment.Center },
                markerBox,
                new TextBlock { Text = "Occurrence #:", VerticalAlignment = VerticalAlignment.Center },
                occBox
            }
        };
        markerGroup.Bind(IsVisibleProperty, new Binding(nameof(FilenameFieldDraft.ShowMarker)) { Source = draft });

        var startBox = CreateIntBox($"{namePrefix}StartBox", nameof(FilenameFieldDraft.StartPosition), draft);
        var lenBox = CreateIntBox($"{namePrefix}LengthBox", nameof(FilenameFieldDraft.Length), draft);
        var rangeGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Start Char # (1-based):", VerticalAlignment = VerticalAlignment.Center },
                startBox,
                new TextBlock { Text = "Length:", VerticalAlignment = VerticalAlignment.Center },
                lenBox
            }
        };
        rangeGroup.Bind(IsVisibleProperty, new Binding(nameof(FilenameFieldDraft.ShowFixedRange)) { Source = draft });

        var patBox = new TextBox { Name = $"{namePrefix}PatternBox", Width = 240, PlaceholderText = "Regex capture pattern" };
        patBox.Bind(TextBox.TextProperty, new Binding(nameof(FilenameFieldDraft.Pattern)) { Source = draft, Mode = BindingMode.TwoWay });
        var regexGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new TextBlock { Text = "Pattern:", VerticalAlignment = VerticalAlignment.Center }, patBox }
        };
        regexGroup.Bind(IsVisibleProperty, new Binding(nameof(FilenameFieldDraft.ShowRegexCapture)) { Source = draft });

        var controlsRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            LineSpacing = 6,
            Children = { kindCombo, segGroup, markerGroup, rangeGroup, regexGroup }
        };

        if (draft.IsRequired)
        {
            return controlsRow;
        }

        var enableCheck = new CheckBox { Name = $"{namePrefix}EnableCheck", Content = $"Enable {draft.Label}" };
        enableCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(FilenameFieldDraft.IsEnabled)) { Source = draft, Mode = BindingMode.TwoWay });
        controlsRow.Bind(IsVisibleProperty, new Binding(nameof(FilenameFieldDraft.IsEnabled)) { Source = draft });
        return new StackPanel { Spacing = 6, Children = { enableCheck, controlsRow } };
    }

    private Control CreateRowIdentifierCard(string namePrefix, RowIdentifierDraft draft)
    {
        var kindCombo = new ComboBox { Name = $"{namePrefix}KindCombo", ItemsSource = RowMatchKinds, Width = 150 };
        kindCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(RowIdentifierDraft.Kind)) { Source = draft, Mode = BindingMode.TwoWay });

        var rowNumBox = CreateIntBox($"{namePrefix}RowNumberBox", nameof(RowIdentifierDraft.RowNumber), draft);
        var fixedGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new TextBlock { Text = "Row # (1-based):", VerticalAlignment = VerticalAlignment.Center }, rowNumBox }
        };
        fixedGroup.Bind(IsVisibleProperty, new Binding(nameof(RowIdentifierDraft.ShowFixedRow)) { Source = draft });

        var keywordBox = new TextBox { Name = $"{namePrefix}KeywordBox", Width = 150, PlaceholderText = "Keyword" };
        keywordBox.Bind(TextBox.TextProperty, new Binding(nameof(RowIdentifierDraft.Keyword)) { Source = draft, Mode = BindingMode.TwoWay });
        var matchCombo = new ComboBox { Name = $"{namePrefix}MatchModeCombo", ItemsSource = KeywordMatchModes, Width = 120 };
        matchCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(RowIdentifierDraft.MatchMode)) { Source = draft, Mode = BindingMode.TwoWay });
        var anyColCheck = new CheckBox { Name = $"{namePrefix}AnyColCheck", Content = "Any Column" };
        anyColCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(RowIdentifierDraft.SearchAnyColumn)) { Source = draft, Mode = BindingMode.TwoWay });
        var colPosBox = CreateIntBox($"{namePrefix}ColPosBox", nameof(RowIdentifierDraft.ColumnPosition), draft);
        var colPosGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new TextBlock { Text = "Col # (1-based):", VerticalAlignment = VerticalAlignment.Center }, colPosBox }
        };
        colPosGroup.Bind(IsVisibleProperty, new Binding(nameof(RowIdentifierDraft.ShowColumnPosition)) { Source = draft });

        var kwGroup = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 6,
            Children = { keywordBox, matchCombo, anyColCheck, colPosGroup }
        };
        kwGroup.Bind(IsVisibleProperty, new Binding(nameof(RowIdentifierDraft.ShowKeyword)) { Source = draft });

        var body = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            LineSpacing = 6,
            Children = { kindCombo, fixedGroup, kwGroup }
        };

        if (draft.IsRequired)
        {
            return CreateCard(draft.Label, body);
        }

        var enableCheck = new CheckBox { Name = $"{namePrefix}EnableCheck", Content = $"Enable {draft.Label}" };
        enableCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(RowIdentifierDraft.IsEnabled)) { Source = draft, Mode = BindingMode.TwoWay });
        body.Bind(IsVisibleProperty, new Binding(nameof(RowIdentifierDraft.IsEnabled)) { Source = draft });
        return CreateCard(draft.Label, new StackPanel { Spacing = 6, Children = { enableCheck, body } });
    }

    private Control CreateOptionalColumnSelector(ColumnSelectorDraft draft)
    {
        var check = new CheckBox { Name = "SiteColumnEnableCheck", Content = "Enable Site Column" };
        check.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ColumnSelectorDraft.IsEnabled)) { Source = draft, Mode = BindingMode.TwoWay });
        var inline = CreateColumnSelectorInline(draft);
        inline.Bind(IsVisibleProperty, new Binding(nameof(ColumnSelectorDraft.IsEnabled)) { Source = draft });
        return new StackPanel { Spacing = 6, Children = { check, inline } };
    }

    private Control CreateColumnSelectorInline(ColumnSelectorDraft draft)
    {
        var kindCombo = new ComboBox { ItemsSource = ColumnSelectorKinds, Width = 130 };
        kindCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(ColumnSelectorDraft.Kind)) { Source = draft, Mode = BindingMode.TwoWay });

        var headerBox = new TextBox { Width = 180, PlaceholderText = "Exact Header Name" };
        headerBox.Bind(TextBox.TextProperty, new Binding(nameof(ColumnSelectorDraft.HeaderName)) { Source = draft, Mode = BindingMode.TwoWay });
        headerBox.Bind(IsVisibleProperty, new Binding(nameof(ColumnSelectorDraft.ShowHeaderName)) { Source = draft });

        var colPosBox = CreateIntBox(null, nameof(ColumnSelectorDraft.ColumnPosition), draft);
        var posGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new TextBlock { Text = "Column # (1-based):", VerticalAlignment = VerticalAlignment.Center }, colPosBox }
        };
        posGroup.Bind(IsVisibleProperty, new Binding(nameof(ColumnSelectorDraft.ShowColumnPosition)) { Source = draft });

        return new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 6,
            Children = { kindCombo, headerBox, posGroup }
        };
    }

    private static ItemsControl CreateStringTokenList(
        System.Collections.IEnumerable items,
        System.Windows.Input.ICommand removeCommand) => new()
    {
        ItemsSource = items,
        ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 }),
        ItemTemplate = new FuncDataTemplate<string>((val, _) =>
        {
            var chip = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = val, VerticalAlignment = VerticalAlignment.Center },
                        new Button { Content = "×", Command = removeCommand, CommandParameter = val, Padding = new Thickness(4, 0), MinHeight = 0 }
                    }
                }
            };
            chip.Bind(Border.BorderBrushProperty, chip.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
            return chip;
        })
    };

    private NumericUpDown CreateIntBox(string? name, string propertyName, object source)
    {
        var box = new NumericUpDown
        {
            Name = name,
            Minimum = 1,
            Maximum = 100_000,
            Increment = 1,
            FormatString = "0",
            Width = 100
        };
        box.Bind(NumericUpDown.ValueProperty, new Binding(propertyName)
        {
            Source = source,
            Mode = BindingMode.TwoWay,
            Converter = IntDecimalConverter.Instance
        });
        _numericInputs.Add(box);
        _numericUserEdited[box] = false;

        box.Loaded += (_, _) => SyncNumericTextFromValue(box);
        box.TemplateApplied += (_, _) => SyncNumericTextFromValue(box);
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == NumericUpDown.ValueProperty && !box.IsKeyboardFocusWithin)
            {
                SyncNumericTextFromValue(box);
            }
            else if (e.Property == NumericUpDown.TextProperty && box.IsKeyboardFocusWithin)
            {
                _numericUserEdited[box] = true;
            }
            else if (e.Property == IsVisibleProperty && box.IsVisible)
            {
                SyncNumericTextFromValue(box);
            }
        };

        return box;
    }

    private void SyncNumericTextFromValue(NumericUpDown box)
    {
        if (box.Value is not { } val || val < 1 || val > 100_000)
        {
            return;
        }

        var expected = ((int)Math.Round(val)).ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(box.Text, expected, StringComparison.Ordinal))
        {
            box.Text = expected;
        }

        _numericUserEdited[box] = false;
    }

    private bool CommitAndValidateNumericInputs(ImportProfileBuilderViewModel viewModel)
    {
        foreach (var box in _numericInputs)
        {
            if (!IsRuleControlActive(box))
            {
                SyncNumericTextFromValue(box);
                continue;
            }

            var rawText = box.Text?.Trim();
            var userEdited = _numericUserEdited.TryGetValue(box, out var edited) && edited;
            if (string.IsNullOrEmpty(rawText) && !userEdited && box.Value is { } modelVal && modelVal >= 1 && modelVal <= 100_000)
            {
                SyncNumericTextFromValue(box);
                continue;
            }

            if (!int.TryParse(rawText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                || parsed < 1
                || parsed > 100_000)
            {
                var label = FormatControlLabel(box.Name);
                viewModel.SetInputError($"Invalid numeric index input '{rawText ?? string.Empty}' in {label}: enter a whole number >= 1.");
                return false;
            }

            box.Value = parsed;
            _numericUserEdited[box] = false;
        }

        return true;
    }

    private static bool IsRuleControlActive(Control control)
    {
        if (!control.IsEffectivelyVisible)
        {
            return false;
        }

        Control? current = control;
        while (current is not null && current is not TabItem)
        {
            if (!current.IsVisible)
            {
                return false;
            }

            if (current != control && current is Expander expander && !expander.IsExpanded)
            {
                return false;
            }

            current = current.Parent as Control;
        }

        return true;
    }

    private static string FormatControlLabel(string? controlName) => controlName switch
    {
        "LotIdFieldSegmentBox" => "Lot ID Segment Position",
        "LotIdFieldOccurrenceBox" => "Lot ID Marker Occurrence",
        "LotIdFieldStartBox" => "Lot ID Start Position",
        "LotIdFieldLengthBox" => "Lot ID Length",
        "TestStageFieldSegmentBox" => "Test Stage Segment Position",
        "TestStageFieldOccurrenceBox" => "Test Stage Marker Occurrence",
        "TestStageFieldStartBox" => "Test Stage Start Position",
        "TestStageFieldLengthBox" => "Test Stage Length",
        "RetestRoleFieldSegmentBox" => "Retest Role Segment Position",
        "RetestRoleFieldOccurrenceBox" => "Retest Role Marker Occurrence",
        "RetestRoleFieldStartBox" => "Retest Role Start Position",
        "RetestRoleFieldLengthBox" => "Retest Role Length",
        "RetestRoundFieldSegmentBox" => "Retest Round Segment Position",
        "RetestRoundFieldOccurrenceBox" => "Retest Round Marker Occurrence",
        "RetestRoundFieldStartBox" => "Retest Round Start Position",
        "RetestRoundFieldLengthBox" => "Retest Round Length",
        "FilePartFieldSegmentBox" => "File Part Segment Position",
        "FilePartFieldOccurrenceBox" => "File Part Marker Occurrence",
        "FilePartFieldStartBox" => "File Part Start Position",
        "FilePartFieldLengthBox" => "File Part Length",
        "HeaderRowRowNumberBox" => "Header Row Number",
        "HeaderRowColPosBox" => "Header Row Column Position",
        "DataStartRowRowNumberBox" => "Data Start Row Number",
        "DataStartRowColPosBox" => "Data Start Row Column Position",
        "UnitRowRowNumberBox" => "Unit Row Number",
        "UnitRowColPosBox" => "Unit Row Column Position",
        "TargetRowRowNumberBox" => "Target Row Number",
        "TargetRowColPosBox" => "Target Row Column Position",
        "LslRowRowNumberBox" => "LSL Row Number",
        "LslRowColPosBox" => "LSL Row Column Position",
        "UslRowRowNumberBox" => "USL Row Number",
        "UslRowColPosBox" => "USL Row Column Position",
        _ => string.IsNullOrEmpty(controlName) ? "Numeric position" : controlName
    };

    private Border CreateCard(string header, Control content)
    {
        var panel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = header, FontWeight = FontWeight.SemiBold, FontSize = 13 },
                content
            }
        };
        return SetupDialogChrome.CreateCard(panel);
    }

    private static Border CreateErrorBanner(string bannerName, string textName, string propertyName, object source)
    {
        var text = new TextBlock
        {
            Name = textName,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        };
        text.Bind(TextBlock.TextProperty, new Binding(propertyName) { Source = source });

        var banner = new Border
        {
            Name = bannerName,
            Padding = new Thickness(10, 7),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)),
            Background = new SolidColorBrush(Color.FromArgb(0x1E, 0xD1, 0x34, 0x38)),
            Child = text
        };
        banner.Bind(IsVisibleProperty, new Binding(propertyName)
        {
            Source = source,
            Converter = StringConverters.IsNotNullOrEmpty
        });
        return banner;
    }

    private sealed class IntDecimalConverter : IValueConverter
    {
        public static IntDecimalConverter Instance { get; } = new();

        public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is int i ? (decimal?)i : 1m;

        public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is decimal d ? Math.Max(1, (int)decimal.Truncate(d)) : 1;
    }
}
