using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using YAT.Application.FtImport;
using YAT.app.ViewModels;

namespace YAT.app.Views;

internal sealed class FtImportDiagnosticReportWindow : Window
{
    public FtImportDiagnosticReportWindow(FtImportDiagnosticReportViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;

        Title = "FT Import Diagnostic Report";
        Width = 900;
        Height = 620;
        MinWidth = 740;
        MinHeight = 480;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var privacyBanner = new Border
        {
            Name = "PrivacyReminderBanner",
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = viewModel.PrivacyReminderText,
                FontSize = 11.5,
                Opacity = 0.85,
                TextWrapping = TextWrapping.Wrap
            }
        };
        privacyBanner.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));

        var truncationBanner = new Border
        {
            Name = "TruncationNoticeBanner",
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = viewModel.TruncationNoticeText,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x7E, 0x00)),
                TextWrapping = TextWrapping.Wrap
            }
        };
        truncationBanner.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        truncationBanner.Bind(IsVisibleProperty, new Binding(nameof(FtImportDiagnosticReportViewModel.HasTruncationNotice)) { Source = viewModel });

        var tabs = new TabControl
        {
            Name = "DiagnosticReportTabs",
            ItemsSource = new[]
            {
                new TabItem
                {
                    Header = "Summary",
                    Content = CreateSummaryTab(viewModel)
                },
                new TabItem
                {
                    Header = viewModel.ExcludedLotsTabHeader,
                    Content = CreateExcludedLotsTab(viewModel)
                },
                new TabItem
                {
                    Header = viewModel.DiagnosticsTabHeader,
                    Content = CreateDiagnosticsTab(viewModel)
                }
            }
        };
        tabs.Bind(TabControl.SelectedIndexProperty, new Binding(nameof(FtImportDiagnosticReportViewModel.SelectedTabIndex))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });

        var warningText = new TextBlock
        {
            Name = "ReportWarningText",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x7E, 0x00)),
            TextWrapping = TextWrapping.Wrap
        };
        warningText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportDiagnosticReportViewModel.WarningMessage)) { Source = viewModel });
        warningText.Bind(IsVisibleProperty, new Binding(nameof(FtImportDiagnosticReportViewModel.HasWarningMessage)) { Source = viewModel });

        var statusText = new TextBlock
        {
            Name = "ReportStatusText",
            FontSize = 12,
            Opacity = 0.85,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        statusText.Bind(TextBlock.TextProperty, new Binding(nameof(FtImportDiagnosticReportViewModel.StatusMessage)) { Source = viewModel });

        var copyBtn = new Button
        {
            Name = "CopyDiagnosticReportButton",
            Content = "Copy Report",
            Command = viewModel.CopyReportCommand,
            MinWidth = 110,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        var exportBtn = new Button
        {
            Name = "ExportDiagnosticReportButton",
            Content = "Export to Excel...",
            Command = viewModel.ExportToExcelCommand,
            MinWidth = 132,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        var closeBtn = new Button
        {
            Name = "CloseDiagnosticReportButton",
            Content = "Close",
            Command = viewModel.CloseCommand,
            IsCancel = true,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };

        var buttonsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { copyBtn, exportBtn, closeBtn }
        };

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            Children = { statusText }
        };
        Grid.SetColumn(buttonsPanel, 1);
        footerGrid.Children.Add(buttonsPanel);

        var root = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
            RowSpacing = 8
        };
        root.Children.Add(privacyBanner);
        Grid.SetRow(truncationBanner, 1);
        root.Children.Add(truncationBanner);
        Grid.SetRow(tabs, 2);
        root.Children.Add(tabs);
        Grid.SetRow(warningText, 3);
        root.Children.Add(warningText);
        Grid.SetRow(footerGrid, 4);
        root.Children.Add(footerGrid);

        Content = root;

        viewModel.RequestClose += Close;
        Closing += (_, e) =>
        {
            if (viewModel.IsExporting)
            {
                viewModel.CancelExportCommand.Execute(null);
                e.Cancel = true;
            }
        };
        Closed += (_, _) => viewModel.Dispose();
    }

    private Control CreateSummaryTab(FtImportDiagnosticReportViewModel viewModel)
    {
        var items = new ItemsControl
        {
            Name = "SummaryRowsList",
            ItemsSource = viewModel.SummaryRows,
            ItemTemplate = new FuncDataTemplate<FtDiagnosticSummaryDisplayRow>((row, _) =>
            {
                if (row is null)
                {
                    return new TextBlock();
                }

                var grid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("260,*"),
                    ColumnSpacing = 12,
                    Margin = new Thickness(0, 4)
                };
                grid.Children.Add(new TextBlock
                {
                    Text = row.Item,
                    Opacity = 0.78,
                    TextWrapping = TextWrapping.Wrap
                });
                var val = new TextBlock
                {
                    Text = row.Value,
                    FontWeight = FontWeight.Medium,
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(val, 1);
                grid.Children.Add(val);
                return grid;
            })
        };

        return WrapInScrollBorder(items);
    }

    private Control CreateExcludedLotsTab(FtImportDiagnosticReportViewModel viewModel)
    {
        var emptyText = new TextBlock
        {
            Text = "No lots were excluded.",
            Opacity = 0.75,
            Margin = new Thickness(4)
        };
        emptyText.Bind(IsVisibleProperty, new Binding(nameof(FtImportDiagnosticReportViewModel.HasExcludedLots))
        {
            Source = viewModel,
            Converter = Avalonia.Data.Converters.BoolConverters.Not
        });

        var list = new ItemsControl
        {
            Name = "ExcludedLotsReportList",
            ItemsSource = viewModel.ExcludedLots,
            ItemTemplate = new FuncDataTemplate<FtImportDiagnosticReportExcludedLotRow>((lot, _) =>
            {
                if (lot is null)
                {
                    return new TextBlock();
                }

                var rowText = lot.SourceRowNumber is { } r ? $"Row {r}" : "Row N/A";
                var colText = !string.IsNullOrWhiteSpace(lot.ColumnName) ? $" | Col '{lot.ColumnName}'" : string.Empty;
                var border = new Border
                {
                    Padding = new Thickness(10, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    Child = new StackPanel
                    {
                        Spacing = 3,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = $"Lot {lot.LotId} ({lot.TestStage}) — {lot.Phase} | {lot.ErrorCode}",
                                FontWeight = FontWeight.SemiBold,
                                TextWrapping = TextWrapping.Wrap
                            },
                            new TextBlock
                            {
                                Text = $"Trigger: {lot.TriggerFileName} ({rowText}{colText}) | Action: {lot.ExclusionAction}",
                                FontSize = 12,
                                Opacity = 0.85,
                                TextWrapping = TextWrapping.Wrap
                            },
                            new TextBlock
                            {
                                Text = $"Affected Files ({lot.AffectedFileNames.Count}): {string.Join(", ", lot.AffectedFileNames)}",
                                FontSize = 11.5,
                                Opacity = 0.8,
                                TextWrapping = TextWrapping.Wrap
                            },
                            new TextBlock
                            {
                                Text = $"Reason: {lot.Reason}",
                                FontSize = 11.5,
                                TextWrapping = TextWrapping.Wrap
                            }
                        }
                    }
                };
                border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
                return border;
            })
        };

        return WrapInScrollBorder(new StackPanel { Children = { emptyText, list } });
    }

    private Control CreateDiagnosticsTab(FtImportDiagnosticReportViewModel viewModel)
    {
        var emptyText = new TextBlock
        {
            Text = "No diagnostic entries recorded.",
            Opacity = 0.75,
            Margin = new Thickness(4)
        };
        emptyText.Bind(IsVisibleProperty, new Binding(nameof(FtImportDiagnosticReportViewModel.HasDiagnostics))
        {
            Source = viewModel,
            Converter = Avalonia.Data.Converters.BoolConverters.Not
        });

        var list = new ItemsControl
        {
            Name = "DiagnosticEntriesReportList",
            ItemsSource = viewModel.Diagnostics,
            ItemTemplate = new FuncDataTemplate<FtImportDiagnosticReportEntry>((entry, _) =>
            {
                if (entry is null)
                {
                    return new TextBlock();
                }

                var isErr = entry.Severity == FtImportDiagnosticSeverity.Error;
                var metaParts = new List<string> { $"[{entry.Phase}]", $"[{entry.Severity}]", entry.ErrorCode.ToString() };
                if (!string.IsNullOrWhiteSpace(entry.FileName)) metaParts.Add($"File: {entry.FileName}");
                if (!string.IsNullOrWhiteSpace(entry.LotId)) metaParts.Add($"Lot: {entry.LotId}");
                if (!string.IsNullOrWhiteSpace(entry.TestStage)) metaParts.Add($"Stage: {entry.TestStage}");
                if (entry.SourceRowNumber is { } r) metaParts.Add($"Row: {r}");
                if (!string.IsNullOrWhiteSpace(entry.ColumnName)) metaParts.Add($"Col: {entry.ColumnName}");

                return new StackPanel
                {
                    Spacing = 2,
                    Margin = new Thickness(0, 0, 0, 8),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = string.Join(" | ", metaParts),
                            FontSize = 11.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = isErr
                                ? new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38))
                                : new SolidColorBrush(Color.FromRgb(0xC6, 0x7E, 0x00)),
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = entry.Description,
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                };
            })
        };

        return WrapInScrollBorder(new StackPanel { Children = { emptyText, list } });
    }

    private Control WrapInScrollBorder(Control content)
    {
        var border = new Border
        {
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = content }
        };
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return border;
    }
}
