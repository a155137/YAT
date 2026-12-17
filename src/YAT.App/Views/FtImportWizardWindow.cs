using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.app.FtImport;
using YAT.app.ViewModels;

namespace YAT.app.Views;

internal sealed class FtImportWizardWindow : Window
{
    private readonly FtImportWizardViewModel _viewModel;
    private FtStreamingImportResult? _resultToReturn;

    public FtImportWizardWindow(FtImportWizardViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;

        Title = "FT Datalog Import Wizard";
        Width = 940;
        Height = 640;
        MinWidth = 780;
        MinHeight = 520;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var stepHeader = CreateStepHeader(viewModel);
        var step1 = CreateStep1View(viewModel);
        var step2 = CreateStep2View(viewModel);
        var step3 = CreateStep3View(viewModel);

        step1.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.IsStep1)) { Source = viewModel });
        step2.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.IsStep2)) { Source = viewModel });
        step3.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.IsStep3)) { Source = viewModel });

        var bodyHost = new Grid { Children = { step1, step2, step3 } };
        var footer = CreateFooter(viewModel);

        var root = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            RowSpacing = 12
        };
        root.Children.Add(stepHeader);
        Grid.SetRow(bodyHost, 1);
        root.Children.Add(bodyHost);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;

        viewModel.RequestClose += result =>
        {
            _resultToReturn = result;
            Close(result);
        };

        Closing += (_, e) =>
        {
            if (viewModel.IsImporting && viewModel.CommittedResult is null)
            {
                e.Cancel = true;
            }
        };

        Closed += (_, _) => viewModel.Dispose();
        Opened += async (_, _) => await viewModel.InitializeAsync();
    }

    private Control CreateStepHeader(FtImportWizardViewModel viewModel)
    {
        var title = new TextBlock
        {
            Name = "WizardStepTitle",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold
        };
        title.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.StepTitle)) { Source = viewModel });

        var status = new TextBlock
        {
            Name = "WizardStatusText",
            FontSize = 12,
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        status.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.StatusMessage)) { Source = viewModel });

        var header = new Border
        {
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { title, status }
            }
        };
        header.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        header.Bind(Border.BackgroundProperty, this.GetResourceObservable("SystemControlBackgroundChromeMediumLowBrush"));
        return header;
    }

    private Control CreateStep1View(FtImportWizardViewModel viewModel)
    {
        var profileCombo = new ComboBox
        {
            Name = "ProfileComboBox",
            MinWidth = 180,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = viewModel.Profiles,
            ItemTemplate = new FuncDataTemplate<ImportProfile>((p, _) => new TextBlock
            {
                Text = p?.Name ?? string.Empty,
                TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        profileCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(FtImportWizardViewModel.SelectedProfile))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var stageCombo = new ComboBox
        {
            Name = "StageComboBox",
            MinWidth = 130,
            PlaceholderText = "Select stage",
            ItemsSource = viewModel.AvailableStages
        };
        stageCombo.Bind(ComboBox.SelectedItemProperty, new Binding(nameof(FtImportWizardViewModel.SelectedStage))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var addFilesBtn = new Button { Name = "AddFilesButton", Content = "Add Files...", Command = viewModel.AddFilesCommand };
        var addFolderBtn = new Button { Name = "AddFolderButton", Content = "Add Folder...", Command = viewModel.AddFolderCommand };
        var removeBtn = new Button { Name = "RemoveSourcesButton", Content = "Remove", Command = viewModel.RemoveSelectedSourcesCommand };
        var clearBtn = new Button { Name = "ClearSourcesButton", Content = "Clear", Command = viewModel.ClearSourcesCommand };

        var profileRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 8,
            Children =
            {
                new TextBlock { Text = "Import Profile:", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium },
            }
        };
        Grid.SetColumn(profileCombo, 1);
        profileRow.Children.Add(profileCombo);

        var stageLabel = new TextBlock { Text = "Stage:", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(stageLabel, 2);
        profileRow.Children.Add(stageLabel);
        Grid.SetColumn(stageCombo, 3);
        profileRow.Children.Add(stageCombo);

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { addFilesBtn, addFolderBtn, removeBtn, clearBtn }
        };

        var controlsBar = new StackPanel
        {
            Spacing = 8,
            Children = { profileRow, actionsRow }
        };

        var lotItemsControl = new ItemsControl
        {
            Name = "LotGroupsItemsControl",
            ItemsSource = viewModel.LotGroups,
            ItemTemplate = new FuncDataTemplate<FtWizardLotGroupItem>((lot, _) =>
            {
                var lotCheck = new CheckBox
                {
                    IsThreeState = true,
                    VerticalAlignment = VerticalAlignment.Center
                };
                lotCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(FtWizardLotGroupItem.SelectionState)) { Mode = BindingMode.TwoWay });

                var lotName = new TextBlock
                {
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                lotName.Bind(TextBlock.TextProperty, new Binding(nameof(FtWizardLotGroupItem.LotId)));

                var countText = new TextBlock
                {
                    FontSize = 11,
                    Opacity = 0.7,
                    VerticalAlignment = VerticalAlignment.Center
                };
                countText.Bind(TextBlock.TextProperty, new Binding(nameof(FtWizardLotGroupItem.FileCountText)));

                var headerPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { lotCheck, lotName, countText }
                };

                var filesList = new ListBox
                {
                    ItemsSource = lot?.Files,
                    SelectionMode = SelectionMode.Single,
                    ItemTemplate = new FuncDataTemplate<FtWizardFileItem>((f, _) =>
                    {
                        var fileCheck = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
                        fileCheck.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(FtWizardFileItem.IsSelected)) { Mode = BindingMode.TwoWay });

                        var nameText = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                        nameText.Bind(TextBlock.TextProperty, new Binding(nameof(FtWizardFileItem.FileName)));

                        var stageText = new TextBlock { FontSize = 11, Opacity = 0.75, Width = 54, VerticalAlignment = VerticalAlignment.Center };
                        stageText.Bind(TextBlock.TextProperty, new Binding(nameof(FtWizardFileItem.TestStage)));

                        var roleText = new TextBlock { FontSize = 11, Opacity = 0.85, Width = 68, VerticalAlignment = VerticalAlignment.Center };
                        roleText.Bind(TextBlock.TextProperty, new Binding(nameof(FtWizardFileItem.RoleDisplay)));

                        var roundText = new TextBlock { FontSize = 11, Opacity = 0.75, Width = 40, VerticalAlignment = VerticalAlignment.Center };
                        roundText.Bind(TextBlock.TextProperty, new Binding(nameof(FtWizardFileItem.RoundDisplay)));

                        var partText = new TextBlock { FontSize = 11, Opacity = 0.75, Width = 54, VerticalAlignment = VerticalAlignment.Center };
                        partText.Bind(TextBlock.TextProperty, new Binding(nameof(FtWizardFileItem.PartDisplay)));

                        var rowGrid = new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto"),
                            ColumnSpacing = 8
                        };
                        rowGrid.Children.Add(fileCheck);
                        Grid.SetColumn(nameText, 1);
                        rowGrid.Children.Add(nameText);
                        Grid.SetColumn(stageText, 2);
                        rowGrid.Children.Add(stageText);
                        Grid.SetColumn(roleText, 3);
                        rowGrid.Children.Add(roleText);
                        Grid.SetColumn(roundText, 4);
                        rowGrid.Children.Add(roundText);
                        Grid.SetColumn(partText, 5);
                        rowGrid.Children.Add(partText);
                        return rowGrid;
                    })
                };
                filesList.SelectionChanged += (_, _) =>
                {
                    viewModel.SelectedFileItem = filesList.SelectedItem as FtWizardFileItem;
                    viewModel.SelectedLotGroup = lot;
                    viewModel.NotifyStep1SelectionHighlightChanged();
                };

                var expander = new Expander
                {
                    Header = headerPanel,
                    Content = filesList,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                expander.Bind(Expander.IsExpandedProperty, new Binding(nameof(FtWizardLotGroupItem.IsExpanded)) { Mode = BindingMode.TwoWay });
                return expander;
            })
        };

        var filesHost = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Child = new ScrollViewer { Content = lotItemsControl }
        };
        filesHost.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var discoverySummaryText = new TextBlock
        {
            Name = "DiscoverySummaryTextBlock",
            FontSize = 11.5,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        discoverySummaryText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.DiscoverySummaryText))
        {
            Source = viewModel
        });

        // Critical warnings remain visible outside collapsible policy groups even when collapsed.
        var forcePinnedWarningText = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                Name = "ForceImportPinnedWarningText",
                Text = "Force Import Active: Ignores stage/retest structure, treats ALL recognized files as Original, and retains ALL records without retest filtering or deduplication. Duplicate test records may be included.",
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                TextWrapping = TextWrapping.Wrap
            },
            SetupDialogChrome.WarningBrushKey);
        var forcePinnedWarningBanner = SetupDialogChrome.BindSemanticBorder(
            new Border
            {
                Name = "ForceImportPinnedWarningBanner",
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7),
                Child = forcePinnedWarningText
            },
            SetupDialogChrome.WarningBrushKey);
        forcePinnedWarningBanner.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.ForceImport)) { Source = viewModel });

        var recoveryPinnedWarningText = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                Name = "RecoveryPinnedWarningText",
                Text = "Recovery Policy Active: Any datalog validation or parsing error excludes the entire affected Lot (both Original and Retest files in that Lot) so valid Lots can continue importing.",
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                TextWrapping = TextWrapping.Wrap
            },
            SetupDialogChrome.WarningBrushKey);
        var recoveryPinnedWarningBanner = SetupDialogChrome.BindSemanticBorder(
            new Border
            {
                Name = "RecoveryPinnedWarningBanner",
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7),
                Child = recoveryPinnedWarningText
            },
            SetupDialogChrome.WarningBrushKey);
        recoveryPinnedWarningBanner.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.ExcludeAffectedLots)) { Source = viewModel });

        // Collapsible Group 1: Filename Recognition
        var ignoreFilenameCaseCheck = new CheckBox
        {
            Name = "IgnoreFilenameCaseCheckBox",
            Content = "Ignore Filename Case",
            VerticalAlignment = VerticalAlignment.Center
        };
        ignoreFilenameCaseCheck.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(FtImportWizardViewModel.IgnoreFilenameCase))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var forceImportCheck = new CheckBox
        {
            Name = "ForceImportCheckBox",
            Content = "Force Import Mode",
            VerticalAlignment = VerticalAlignment.Center
        };
        forceImportCheck.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(FtImportWizardViewModel.ForceImport))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var optionsCheckStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Children = { ignoreFilenameCaseCheck, forceImportCheck }
        };

        var forceImportSection = CreateForceImportStep1Section(viewModel);
        var filenameRecognitionBody = new StackPanel
        {
            Spacing = 8,
            Children = { optionsCheckStack, forceImportSection }
        };

        var fnBadgeText = new TextBlock { Name = "FilenameRecognitionSummaryText" };
        fnBadgeText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.FilenameRecognitionSummaryText)) { Source = viewModel });
        var fnBadge = SetupDialogChrome.CreateBadge(fnBadgeText, viewModel.ForceImport || !viewModel.IgnoreFilenameCase);

        // Collapsible Group 2: Recovery Policy
        var excludeAffectedLotsCheck = new CheckBox
        {
            Name = "ExcludeAffectedLotsCheckBox",
            Content = "Exclude affected lots and continue importing",
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        excludeAffectedLotsCheck.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(FtImportWizardViewModel.ExcludeAffectedLots))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var excludeAffectedLotsDescription = new TextBlock
        {
            Name = "ExcludeAffectedLotsDescriptionText",
            FontSize = 11.5,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap
        };
        excludeAffectedLotsDescription.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ExcludeAffectedLotsDescriptionText))
        {
            Source = viewModel
        });

        var recoveryOptionPanel = new StackPanel
        {
            Spacing = 4,
            Children = { excludeAffectedLotsCheck, excludeAffectedLotsDescription }
        };

        var recBadgeText = new TextBlock { Name = "RecoveryPolicySummaryText" };
        recBadgeText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.RecoveryPolicySummaryText)) { Source = viewModel });
        var recBadge = SetupDialogChrome.CreateBadge(recBadgeText, viewModel.ExcludeAffectedLots);

        // Collapsible Group 3: External Header Mapping
        var externalHeaderSection = CreateExternalHeaderStep1Section(viewModel);
        var extBadgeText = new TextBlock { Name = "ExternalHeaderPolicySummaryText" };
        extBadgeText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ExternalHeaderPolicySummaryText)) { Source = viewModel });
        var extBadge = SetupDialogChrome.CreateBadge(extBadgeText, viewModel.IsExternalHeaderEnabled);

        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(FtImportWizardViewModel.ForceImport) or nameof(FtImportWizardViewModel.IgnoreFilenameCase))
            {
                SetupDialogChrome.UpdateBadgeStyle(fnBadge, viewModel.ForceImport || !viewModel.IgnoreFilenameCase);
            }
            else if (e.PropertyName == nameof(FtImportWizardViewModel.ExcludeAffectedLots))
            {
                SetupDialogChrome.UpdateBadgeStyle(recBadge, viewModel.ExcludeAffectedLots);
            }
            else if (e.PropertyName is nameof(FtImportWizardViewModel.ExternalHeaderMode) or nameof(FtImportWizardViewModel.ExternalHeaderError))
            {
                SetupDialogChrome.UpdateBadgeStyle(extBadge, viewModel.IsExternalHeaderEnabled);
            }
        };

        var filenameGroup = SetupDialogChrome.CreateCollapsibleSection(
            "1. Filename Recognition",
            fnBadge,
            filenameRecognitionBody,
            name: "FilenameRecognitionGroup");

        var recoveryGroup = SetupDialogChrome.CreateCollapsibleSection(
            "2. Recovery Policy",
            recBadge,
            recoveryOptionPanel,
            name: "RecoveryPolicyGroup");

        var externalHeaderGroup = SetupDialogChrome.CreateCollapsibleSection(
            "3. External Header Mapping",
            extBadge,
            externalHeaderSection,
            name: "ExternalHeaderGroup");

        filesHost.MinHeight = 140;
        filesHost.MaxHeight = 250;

        var diagnosticsPanel = CreateDiagnosticsList("Step1DiagnosticsList", viewModel.Step1Diagnostics, nameof(FtImportWizardViewModel.HasStep1Diagnostics), viewModel);

        var sourceCard = SetupDialogChrome.CreateCard(controlsBar, name: "Step1SourceControlsCard", padding: new Thickness(10, 8));

        var content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                sourceCard,
                discoverySummaryText,
                forcePinnedWarningBanner,
                recoveryPinnedWarningBanner,
                filesHost,
                filenameGroup,
                recoveryGroup,
                externalHeaderGroup,
                diagnosticsPanel
            }
        };

        return new ScrollViewer
        {
            Name = "Step1ScrollViewer",
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content
        };
    }

    private Control CreateForceImportStep1Section(FtImportWizardViewModel viewModel)
    {
        var warningText = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                Name = "ForceImportWarningText",
                Text = "Warning: Force Import ignores stage/retest structure, treats ALL recognized files as Original, and retains ALL records without retest filtering or deduplication. Duplicate test records may be included.",
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                TextWrapping = TextWrapping.Wrap
            },
            SetupDialogChrome.WarningBrushKey);

        var patternLabel = new TextBlock
        {
            Text = "Force Lot ID Regex (optional):",
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };

        var patternBox = new TextBox
        {
            Name = "ForceLotIdPatternTextBox",
            PlaceholderText = @"Optional (empty = Automatic Extraction; e.g. LOT\d+)",
            VerticalAlignment = VerticalAlignment.Center
        };
        patternBox.Bind(TextBox.TextProperty, new Binding(nameof(FtImportWizardViewModel.ForceLotIdPattern))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var copyPromptBtn = new Button
        {
            Name = "CopyForceAiPromptButton",
            Content = "Copy AI Prompt",
            Command = viewModel.CopyForceLotIdAiPromptCommand
        };

        var pastePatternBtn = new Button
        {
            Name = "PasteForcePatternButton",
            Content = "Paste Pattern",
            Command = viewModel.PasteForceLotIdPatternCommand
        };

        var clearPatternBtn = new Button
        {
            Name = "ClearForcePatternButton",
            Content = "Clear",
            Command = viewModel.ClearForceLotIdPatternCommand
        };

        var patternRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"),
            ColumnSpacing = 8
        };
        patternRow.Children.Add(patternLabel);
        Grid.SetColumn(patternBox, 1);
        patternRow.Children.Add(patternBox);
        Grid.SetColumn(copyPromptBtn, 2);
        patternRow.Children.Add(copyPromptBtn);
        Grid.SetColumn(pastePatternBtn, 3);
        patternRow.Children.Add(pastePatternBtn);
        Grid.SetColumn(clearPatternBtn, 4);
        patternRow.Children.Add(clearPatternBtn);

        var errorText = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                Name = "ForceLotIdPatternErrorText",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            },
            SetupDialogChrome.DangerBrushKey);
        errorText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ForceLotIdPatternError)) { Source = viewModel });
        errorText.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasForceLotIdPatternError)) { Source = viewModel });

        var statusText = new TextBlock
        {
            Name = "ForcePatternStatusText",
            FontSize = 11.5,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap
        };
        statusText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ForcePatternStatusMessage)) { Source = viewModel });
        statusText.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasForcePatternStatusMessage)) { Source = viewModel });

        var container = new Border
        {
            Name = "ForceImportSection",
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { warningText, patternRow, errorText, statusText }
            }
        };
        container.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        container.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.ForceImport)) { Source = viewModel });
        return container;
    }

    private Control CreateExternalHeaderStep1Section(FtImportWizardViewModel viewModel)
    {
        var label = new TextBlock
        {
            Text = "External Header Mapping:",
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };

        var disabledRadio = new RadioButton
        {
            Name = "ExternalHeaderDisabledRadio",
            Content = "Disabled",
            GroupName = "ExternalHeaderModeGroup",
            VerticalAlignment = VerticalAlignment.Center
        };
        disabledRadio.Bind(RadioButton.IsCheckedProperty, new Binding(nameof(FtImportWizardViewModel.IsExternalHeaderDisabled))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var replaceRadio = new RadioButton
        {
            Name = "ExternalHeaderReplaceRadio",
            Content = "Replace",
            GroupName = "ExternalHeaderModeGroup",
            VerticalAlignment = VerticalAlignment.Center
        };
        replaceRadio.Bind(RadioButton.IsCheckedProperty, new Binding(nameof(FtImportWizardViewModel.IsExternalHeaderReplace))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var combineRadio = new RadioButton
        {
            Name = "ExternalHeaderCombineRadio",
            Content = "Combine",
            GroupName = "ExternalHeaderModeGroup",
            VerticalAlignment = VerticalAlignment.Center
        };
        combineRadio.Bind(RadioButton.IsCheckedProperty, new Binding(nameof(FtImportWizardViewModel.IsExternalHeaderCombine))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var loadCsvBtn = new Button
        {
            Name = "LoadExternalHeaderCsvButton",
            Content = "Load CSV...",
            Command = viewModel.LoadExternalHeaderCsvCommand
        };
        var pasteBtn = new Button
        {
            Name = "PasteExternalHeaderButton",
            Content = "Paste Header",
            Command = viewModel.PasteExternalHeaderCommand
        };
        var clearBtn = new Button
        {
            Name = "ClearExternalHeaderButton",
            Content = "Clear",
            Command = viewModel.ClearExternalHeaderCommand
        };

        var topRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { label, disabledRadio, replaceRadio, combineRadio, loadCsvBtn, pasteBtn, clearBtn }
        };

        var summaryText = new TextBlock
        {
            Name = "ExternalHeaderSummaryText",
            FontSize = 12,
            Opacity = 0.85,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        summaryText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ExternalHeaderSummaryText)) { Source = viewModel });

        var errorText = new TextBlock
        {
            Name = "ExternalHeaderErrorText",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)),
            TextWrapping = TextWrapping.Wrap
        };
        errorText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ExternalHeaderError)) { Source = viewModel });
        errorText.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasExternalHeaderError)) { Source = viewModel });

        var border = new Border
        {
            Name = "ExternalHeaderSection",
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { topRow, summaryText, errorText }
            }
        };
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("SystemControlBackgroundChromeMediumLowBrush"));
        return border;
    }

    private Control CreateStep2View(FtImportWizardViewModel viewModel)
    {
        var availCountText = new TextBlock
        {
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        availCountText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.AvailableCount))
        {
            Source = viewModel,
            StringFormat = "Available Test Items ({0})"
        });

        var allItemsBtn = new Button
        {
            Name = "AllItemsButton",
            Content = "All Items",
            Command = viewModel.SelectAllItemsCommand,
            Padding = new Thickness(10, 3),
            FontSize = 11.5
        };
        allItemsBtn.Classes.Add("accent");

        var availHeaderRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { availCountText }
        };
        Grid.SetColumn(allItemsBtn, 1);
        availHeaderRow.Children.Add(allItemsBtn);

        var availSearch = new TextBox
        {
            Name = "AvailableSearchBox",
            PlaceholderText = "Search available items..."
        };
        availSearch.Bind(TextBox.TextProperty, new Binding(nameof(FtImportWizardViewModel.AvailableSearchText))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var availList = new ListBox
        {
            Name = "AvailableItemsList",
            SelectionMode = SelectionMode.Multiple,
            ItemTemplate = CreateTestItemTemplate()
        };
        availList.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(FtImportWizardViewModel.FilteredAvailableDisplayItems)) { Source = viewModel });
        availList.SelectionChanged += (_, _) =>
        {
            viewModel.SelectedAvailableHighlights.Clear();
            if (availList.SelectedItems is not null)
            {
                foreach (var item in availList.SelectedItems)
                {
                    if (item is FtTestItemDisplay display)
                    {
                        viewModel.SelectedAvailableHighlights.Add(display.OriginalHeader);
                    }
                }
            }

            viewModel.NotifySelectionHighlightsChanged();
        };

        var availHost = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = availList
        };
        availHost.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var leftGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 6 };
        leftGrid.Children.Add(availHeaderRow);
        Grid.SetRow(availSearch, 1);
        leftGrid.Children.Add(availSearch);
        Grid.SetRow(availHost, 2);
        leftGrid.Children.Add(availHost);

        var addBtn = new Button { Name = "AddItemsButton", Content = "Add >", Command = viewModel.AddSelectedItemsCommand, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var removeBtn = new Button { Name = "RemoveItemsButton", Content = "< Remove", Command = viewModel.RemoveSelectedItemsCommand, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var selectAllBtn = new Button { Name = "SelectAllItemsButton", Content = "Select All >>", Command = viewModel.SelectAllItemsCommand, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var clearAllBtn = new Button { Name = "ClearAllItemsButton", Content = "<< Clear All", Command = viewModel.ClearAllItemsCommand, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var rescanBtn = new Button { Name = "RescanSchemaButton", Content = "Rescan", Command = viewModel.RescanSchemaCommand, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };

        var transferPanel = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 120,
            Children = { addBtn, removeBtn, selectAllBtn, clearAllBtn, rescanBtn }
        };

        var selCountText = new TextBlock { FontWeight = FontWeight.SemiBold };
        selCountText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.SelectedCount))
        {
            Source = viewModel,
            StringFormat = "Selected Test Items ({0})"
        });

        var selSearch = new TextBox
        {
            Name = "SelectedSearchBox",
            PlaceholderText = "Search selected items..."
        };
        selSearch.Bind(TextBox.TextProperty, new Binding(nameof(FtImportWizardViewModel.SelectedSearchText))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var selList = new ListBox
        {
            Name = "SelectedItemsList",
            SelectionMode = SelectionMode.Multiple,
            ItemTemplate = CreateTestItemTemplate()
        };
        selList.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(FtImportWizardViewModel.FilteredSelectedDisplayItems)) { Source = viewModel });
        selList.SelectionChanged += (_, _) =>
        {
            viewModel.SelectedChosenHighlights.Clear();
            if (selList.SelectedItems is not null)
            {
                foreach (var item in selList.SelectedItems)
                {
                    if (item is FtTestItemDisplay display)
                    {
                        viewModel.SelectedChosenHighlights.Add(display.OriginalHeader);
                    }
                }
            }

            viewModel.NotifySelectionHighlightsChanged();
        };

        var selHost = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = selList
        };
        selHost.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var rightGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 6 };
        rightGrid.Children.Add(selCountText);
        Grid.SetRow(selSearch, 1);
        rightGrid.Children.Add(selSearch);
        Grid.SetRow(selHost, 2);
        rightGrid.Children.Add(selHost);

        var dualGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,*"),
            ColumnSpacing = 12
        };
        dualGrid.Children.Add(leftGrid);
        Grid.SetColumn(transferPanel, 1);
        dualGrid.Children.Add(transferPanel);
        Grid.SetColumn(rightGrid, 2);
        dualGrid.Children.Add(rightGrid);

        var previewExpander = CreateExternalHeaderStep2Preview(viewModel);
        var step2RecoveryCard = CreateStep2RecoveryCard(viewModel);

        var diagnosticsPanel = CreateDiagnosticsList("Step2DiagnosticsList", viewModel.Step2Diagnostics, nameof(FtImportWizardViewModel.HasStep2Diagnostics), viewModel);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto"), RowSpacing = 8 };
        root.Children.Add(dualGrid);
        Grid.SetRow(step2RecoveryCard, 1);
        root.Children.Add(step2RecoveryCard);
        Grid.SetRow(previewExpander, 2);
        root.Children.Add(previewExpander);
        Grid.SetRow(diagnosticsPanel, 3);
        root.Children.Add(diagnosticsPanel);
        return root;
    }

    private Control CreateStep2RecoveryCard(FtImportWizardViewModel viewModel)
    {
        var summaryText = new TextBlock
        {
            Name = "Step2RecoverySummaryText",
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        summaryText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.Step2RecoverySummaryText)) { Source = viewModel });

        var excludedList = CreateExcludedLotList("Step2ExcludedLotsList", viewModel.Step2ExcludedLots);
        var excludedScroll = new ScrollViewer
        {
            MaxHeight = 84,
            Content = excludedList
        };
        excludedScroll.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasStep2ExcludedLots)) { Source = viewModel });

        var card = new Border
        {
            Name = "Step2RecoverySummaryCard",
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { summaryText, excludedScroll }
            }
        };
        card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        card.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasStep2RecoverySummary)) { Source = viewModel });
        return card;
    }

    private Control CreateExternalHeaderStep2Preview(FtImportWizardViewModel viewModel)
    {
        var summaryHeader = new TextBlock
        {
            Name = "ExternalHeaderPreviewSummaryText",
            FontWeight = FontWeight.Medium,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        summaryHeader.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ExternalHeaderPreviewSummaryText)) { Source = viewModel });

        var columnHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,150"),
            ColumnSpacing = 8,
            Margin = new Thickness(8, 4, 8, 4),
            Children =
            {
                new TextBlock { Text = "Original Header", FontWeight = FontWeight.SemiBold, FontSize = 11 },
            }
        };
        var h2 = new TextBlock { Text = "External Header", FontWeight = FontWeight.SemiBold, FontSize = 11 };
        Grid.SetColumn(h2, 1);
        columnHeader.Children.Add(h2);
        var h3 = new TextBlock { Text = "Final Header", FontWeight = FontWeight.SemiBold, FontSize = 11 };
        Grid.SetColumn(h3, 2);
        columnHeader.Children.Add(h3);
        var h4 = new TextBlock { Text = "Mapping Status", FontWeight = FontWeight.SemiBold, FontSize = 11 };
        Grid.SetColumn(h4, 3);
        columnHeader.Children.Add(h4);

        var previewList = new ListBox
        {
            Name = "ExternalHeaderPreviewList",
            MaxHeight = 160,
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<ExternalHeaderPreviewRow>((row, _) =>
            {
                if (row is null)
                {
                    return new Border();
                }

                var isConflict = row.Status == ExternalHeaderPreviewStatus.Conflict;
                var orig = new TextBlock { Text = row.OriginalHeader, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
                var ext = new TextBlock { Text = row.ExternalHeader ?? "—", FontSize = 12, Opacity = row.ExternalHeader is null ? 0.55 : 1.0, TextTrimming = TextTrimming.CharacterEllipsis };
                var fin = new TextBlock { Text = row.FinalHeader, FontSize = 12, FontWeight = isConflict ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
                var status = new TextBlock
                {
                    Text = FormatPreviewStatus(row.Status),
                    FontSize = 11,
                    FontWeight = isConflict ? FontWeight.SemiBold : FontWeight.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                if (isConflict)
                {
                    var errBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));
                    fin.Foreground = errBrush;
                    status.Foreground = errBrush;
                }

                var rowGrid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,*,*,150"),
                    ColumnSpacing = 8
                };
                rowGrid.Children.Add(orig);
                Grid.SetColumn(ext, 1);
                rowGrid.Children.Add(ext);
                Grid.SetColumn(fin, 2);
                rowGrid.Children.Add(fin);
                Grid.SetColumn(status, 3);
                rowGrid.Children.Add(status);

                if (!string.IsNullOrEmpty(row.DiagnosticMessage))
                {
                    ToolTip.SetTip(rowGrid, row.DiagnosticMessage);
                }

                return rowGrid;
            })
        };
        previewList.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(FtImportWizardViewModel.ExternalHeaderPreviewItems)) { Source = viewModel });

        var listBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = new StackPanel
            {
                Children = { columnHeader, previewList }
            }
        };
        listBorder.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var expander = new Expander
        {
            Name = "ExternalHeaderPreviewExpander",
            Header = summaryHeader,
            Content = listBorder,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        expander.Bind(Expander.IsExpandedProperty, new Binding(nameof(FtImportWizardViewModel.IsExternalHeaderPreviewExpanded))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });
        return expander;
    }

    private static FuncDataTemplate<FtTestItemDisplay> CreateTestItemTemplate() =>
        new((item, _) =>
        {
            if (item is null)
            {
                return new TextBlock();
            }

            var tb = new TextBlock
            {
                Text = item.FinalHeader,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(tb, item.TooltipText);
            return tb;
        });

    private static string FormatPreviewStatus(ExternalHeaderPreviewStatus status) => status switch
    {
        ExternalHeaderPreviewStatus.Mapped => "Mapped",
        ExternalHeaderPreviewStatus.PreservedEmptyNewHeader => "Preserved (Empty New)",
        ExternalHeaderPreviewStatus.PreservedIdentical => "Preserved (Identical)",
        ExternalHeaderPreviewStatus.Unmapped => "Unmapped",
        ExternalHeaderPreviewStatus.Conflict => "Conflict",
        _ => status.ToString()
    };

    private Control CreateStep3View(FtImportWizardViewModel viewModel)
    {
        var nameBox = new TextBox
        {
            Name = "WorksheetNameTextBox",
            MinWidth = 280
        };
        nameBox.Bind(TextBox.TextProperty, new Binding(nameof(FtImportWizardViewModel.WorksheetName))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });
        nameBox.Bind(IsEnabledProperty, new Binding(nameof(FtImportWizardViewModel.IsImporting))
        {
            Source = viewModel,
            Converter = Avalonia.Data.Converters.BoolConverters.Not
        });

        var nameError = new TextBlock
        {
            Name = "WorksheetNameErrorText",
            Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)),
            FontSize = 12
        };
        nameError.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.WorksheetNameError)) { Source = viewModel });
        nameError.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.WorksheetNameError))
        {
            Source = viewModel,
            Converter = Avalonia.Data.Converters.StringConverters.IsNotNullOrEmpty
        });

        var summaryGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("180,*"),
            ColumnSpacing = 12,
            RowSpacing = 6
        };
        AddSummaryRow(summaryGrid, 0, "Import Profile", nameof(FtImportWizardViewModel.SummaryProfileName), viewModel);
        AddSummaryRow(summaryGrid, 1, "Test Stage", nameof(FtImportWizardViewModel.SummaryStage), viewModel);
        AddSummaryRow(summaryGrid, 2, "Recovery Mode", nameof(FtImportWizardViewModel.SummaryRecoveryModeText), viewModel);
        AddSummaryRow(summaryGrid, 3, "Selected Lots", nameof(FtImportWizardViewModel.SummaryLotCount), viewModel);
        AddSummaryRow(summaryGrid, 4, "Selected Files", nameof(FtImportWizardViewModel.SummaryFileCount), viewModel);
        AddSummaryRow(summaryGrid, 5, "Selected Measurements", nameof(FtImportWizardViewModel.SummarySelectedMeasurementCount), viewModel);

        var summaryCard = new Border
        {
            Padding = new Thickness(14, 12),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = summaryGrid
        };
        summaryCard.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var verifyCheckBox = new CheckBox
        {
            Name = "VerifyImportedDataCheckBox",
            Content = FtImportVerificationReportFormatter.CheckboxText,
            FontWeight = FontWeight.Medium
        };
        verifyCheckBox.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(FtImportWizardViewModel.VerifyImportedData))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });
        verifyCheckBox.Bind(IsEnabledProperty, new Binding(nameof(FtImportWizardViewModel.CanEditVerificationOption))
        {
            Source = viewModel
        });

        var verifySupportText = new TextBlock
        {
            Name = "VerifySupportingText",
            Text = FtImportVerificationReportFormatter.CheckboxSupportingText,
            FontSize = 12,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap
        };
        var verifyDurationNote = new TextBlock
        {
            Name = "VerifyDurationWarningText",
            Text = FtImportVerificationReportFormatter.CheckboxDurationWarningText,
            FontSize = 12,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap
        };

        var verificationOptionCard = new Border
        {
            Name = "VerificationOptionCard",
            Padding = new Thickness(14, 10),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { verifyCheckBox, verifySupportText, verifyDurationNote }
            }
        };
        verificationOptionCard.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var phaseText = new TextBlock { Name = "ProgressPhaseText", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        phaseText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ProgressPhaseText)) { Source = viewModel });

        var fileText = new TextBlock { Name = "ProgressFileText", FontSize = 12, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis };
        fileText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ProgressFileText)) { Source = viewModel });

        var progressBar = new ProgressBar
        {
            Name = "ImportProgressBar",
            Height = 6,
            Minimum = 0
        };
        progressBar.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.IsImporting)) { Source = viewModel });
        progressBar.Bind(ProgressBar.IsIndeterminateProperty, new Binding(nameof(FtImportWizardViewModel.IsProgressIndeterminate)) { Source = viewModel });
        progressBar.Bind(RangeBase.MaximumProperty, new Binding(nameof(FtImportWizardViewModel.VerificationProgressMax)) { Source = viewModel });
        progressBar.Bind(RangeBase.ValueProperty, new Binding(nameof(FtImportWizardViewModel.VerificationProgressValue)) { Source = viewModel });

        var verificationProgressText = new TextBlock
        {
            Name = "VerificationProgressText",
            FontSize = 12,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap
        };
        verificationProgressText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.VerificationProgressText)) { Source = viewModel });
        verificationProgressText.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.IsVerifyingPhase)) { Source = viewModel });

        var processedText = new TextBlock { Name = "ProcessedRowsText" };
        processedText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ProcessedRowCount)) { Source = viewModel, StringFormat = "Processed: {0:N0}" });

        var retainedText = new TextBlock { Name = "RetainedRowsText" };
        retainedText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.RetainedRowCount)) { Source = viewModel, StringFormat = "Retained: {0:N0}" });

        var filteredText = new TextBlock { Name = "FilteredRowsText" };
        filteredText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.FilteredRowCount)) { Source = viewModel, StringFormat = "Filtered Out: {0:N0}" });

        var countsRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                WithRightMargin(processedText, 24),
                WithRightMargin(retainedText, 24),
                filteredText
            }
        };

        var cancelImportBtn = new Button
        {
            Name = "CancelImportButton",
            Content = "Cancel Import",
            Command = viewModel.CancelImportCommand,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        cancelImportBtn.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.IsImporting)) { Source = viewModel });

        var progressCard = new Border
        {
            Padding = new Thickness(14, 12),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { phaseText, fileText, progressBar, verificationProgressText, countsRow, cancelImportBtn }
            }
        };
        progressCard.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var reportTitleText = new TextBlock
        {
            Name = "VerificationOutcomeTitleText",
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        reportTitleText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.VerificationOutcomeTitle)) { Source = viewModel });

        var copyReportBtn = new Button
        {
            Name = "CopyVerificationReportButton",
            Content = "Copy Verification Report",
            Command = viewModel.CopyVerificationReportCommand,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var reportHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Children = { reportTitleText, copyReportBtn }
        };
        Grid.SetColumn(copyReportBtn, 1);

        var reportMetricsText = new TextBlock
        {
            Name = "VerificationMetricsSummaryText",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        reportMetricsText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.VerificationMetricsSummary)) { Source = viewModel });

        var mismatchList = new ItemsControl
        {
            Name = "VerificationMismatchList",
            ItemsSource = viewModel.VerificationMismatchLines,
            ItemTemplate = new FuncDataTemplate<string>((line, _) => new TextBlock
            {
                Text = line ?? string.Empty,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            })
        };
        var mismatchScroll = new Border
        {
            MaxHeight = 120,
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = mismatchList }
        };
        mismatchScroll.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        mismatchScroll.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasVerificationMismatches)) { Source = viewModel });

        var scopeText = new TextBlock
        {
            Name = "VerificationScopeText",
            Text = viewModel.VerificationScopeText,
            FontSize = 11.5,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap
        };

        var verificationReportCard = new Border
        {
            Name = "VerificationReportCard",
            Padding = new Thickness(14, 10),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { reportHeader, reportMetricsText, mismatchScroll, scopeText }
            }
        };
        verificationReportCard.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        verificationReportCard.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasVerificationReport)) { Source = viewModel });

        var outcomeCard = CreateStep3OutcomeCard(viewModel);
        var diagnosticsPanel = CreateDiagnosticsList("Step3DiagnosticsList", viewModel.Step3Diagnostics, nameof(FtImportWizardViewModel.HasStep3Diagnostics), viewModel);

        var contentStack = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(0, 0, 4, 0),
            Children =
            {
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = "Target Worksheet Name", FontWeight = FontWeight.Medium },
                        nameBox,
                        nameError
                    }
                },
                summaryCard,
                verificationOptionCard,
                progressCard,
                outcomeCard,
                verificationReportCard,
                diagnosticsPanel
            }
        };

        return new ScrollViewer
        {
            Name = "Step3ScrollViewer",
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = contentStack
        };
    }

    private Control CreateStep3OutcomeCard(FtImportWizardViewModel viewModel)
    {
        var titleText = new TextBlock
        {
            Name = "ImportOutcomeTitleText",
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        titleText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ImportOutcomeTitle)) { Source = viewModel });

        var countsText = new TextBlock
        {
            Name = "ImportOutcomeSummaryText",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        countsText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ImportOutcomeSummaryText)) { Source = viewModel });

        var verificationScopeNote = new TextBlock
        {
            Name = "VerificationExcludedLotsScopeNoteText",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x7E, 0x00)),
            TextWrapping = TextWrapping.Wrap
        };
        verificationScopeNote.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.VerificationExcludedLotsScopeNote)) { Source = viewModel });
        verificationScopeNote.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasVerificationExcludedLotsScopeNote)) { Source = viewModel });

        var exclusiveColsText = new TextBlock
        {
            Name = "ExclusiveColumnsWarningText",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x7E, 0x00)),
            TextWrapping = TextWrapping.Wrap
        };
        exclusiveColsText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportWizardViewModel.ExclusiveColumnsWarningText)) { Source = viewModel });
        exclusiveColsText.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasExclusiveColumnsWarning)) { Source = viewModel });

        var excludedList = CreateExcludedLotList("Step3ExcludedLotsList", viewModel.Step3ExcludedLots);
        var excludedScroll = new Border
        {
            MaxHeight = 130,
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = excludedList }
        };
        excludedScroll.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        excludedScroll.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasStep3ExcludedLots)) { Source = viewModel });

        var card = new Border
        {
            Name = "ImportOutcomeCard",
            Padding = new Thickness(14, 10),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { titleText, countsText, verificationScopeNote, exclusiveColsText, excludedScroll }
            }
        };
        card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        card.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasImportOutcomeBanner)) { Source = viewModel });
        return card;
    }

    private static ItemsControl CreateExcludedLotList(
        string name,
        System.Collections.IEnumerable itemsSource) =>
        new()
        {
            Name = name,
            ItemsSource = itemsSource,
            ItemTemplate = new FuncDataTemplate<FtExcludedLotDisplayItem>((item, _) =>
            {
                if (item is null)
                {
                    return new TextBlock();
                }

                return new StackPanel
                {
                    Spacing = 2,
                    Margin = new Thickness(0, 0, 0, 6),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = item.HeaderText,
                            FontSize = 12,
                            FontWeight = FontWeight.SemiBold,
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = item.DetailText,
                            FontSize = 11.5,
                            Opacity = 0.85,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                };
            })
        };

    private static Control WithRightMargin(Control control, double rightMargin)
    {
        control.Margin = new Thickness(0, 0, rightMargin, 0);
        return control;
    }

    private Control CreateFooter(FtImportWizardViewModel viewModel)
    {
        var viewReportBtn = new Button
        {
            Name = "ViewDiagnosticReportButton",
            Content = "View Diagnostic Report...",
            Command = viewModel.ViewDiagnosticReportCommand,
            MinWidth = 160,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        viewReportBtn.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.HasDiagnosticReport)) { Source = viewModel });

        var backBtn = new Button { Name = "BackButton", Content = "< Back", Command = viewModel.BackCommand, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var nextBtn = new Button { Name = "NextButton", Content = "Next >", Command = viewModel.NextCommand, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        nextBtn.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.ShowNextButton)) { Source = viewModel });

        var importBtn = new Button { Name = "ImportButton", Content = "Import", Command = viewModel.StartImportCommand, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
        importBtn.Bind(IsVisibleProperty, new Binding(nameof(FtImportWizardViewModel.ShowImportButton)) { Source = viewModel });

        var closeBtn = new Button { Name = "CloseButton", Content = "Close", MinWidth = 88, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        closeBtn.Bind(IsEnabledProperty, new Binding(nameof(FtImportWizardViewModel.CanCloseDialog)) { Source = viewModel });
        closeBtn.Click += (_, _) => Close(_resultToReturn ?? _viewModel.CommittedResult);

        var rightButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { backBtn, nextBtn, importBtn, closeBtn }
        };

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Children = { viewReportBtn }
        };
        Grid.SetColumn(rightButtons, 1);
        footerGrid.Children.Add(rightButtons);

        return footerGrid;
    }

    private Control CreateDiagnosticsList(
        string name,
        System.Collections.IEnumerable itemsSource,
        string visibilityProperty,
        FtImportWizardViewModel viewModel)
    {
        var list = new ItemsControl
        {
            Name = name,
            ItemsSource = itemsSource,
            ItemTemplate = new FuncDataTemplate<FtImportDiagnostic>((d, _) =>
            {
                var isErr = d?.Severity == FtImportDiagnosticSeverity.Error;
                var prefix = d is null ? string.Empty : $"[{d.Severity}] ";
                return new TextBlock
                {
                    Text = prefix + (d?.Message ?? string.Empty),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = isErr
                        ? new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38))
                        : new SolidColorBrush(Color.FromRgb(0xC6, 0x7E, 0x00))
                };
            })
        };

        var border = new Border
        {
            MaxHeight = 110,
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = list }
        };
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        border.Bind(IsVisibleProperty, new Binding(visibilityProperty) { Source = viewModel });
        return border;
    }

    private static void AddSummaryRow(
        Grid grid,
        int rowIndex,
        string label,
        string propertyName,
        FtImportWizardViewModel viewModel)
    {
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var labelText = new TextBlock { Text = label, Opacity = 0.75 };
        var valueText = new TextBlock { FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        valueText.Bind(TextBlock.TextProperty, new Binding(propertyName) { Source = viewModel });

        Grid.SetRow(labelText, rowIndex);
        grid.Children.Add(labelText);
        Grid.SetRow(valueText, rowIndex);
        Grid.SetColumn(valueText, 1);
        grid.Children.Add(valueText);
    }
}
