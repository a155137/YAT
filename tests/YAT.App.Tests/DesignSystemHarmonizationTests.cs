using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.app.Export;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class DesignSystemHarmonizationTests
{
    [Fact]
    public void SetupDialogChromeStyleActionButtonAppliesConsistentDefaults()
    {
        var primary = SetupDialogChrome.StyleActionButton(new Button { Content = "Export" }, isPrimary: true);
        Assert.True(primary.IsDefault);
        Assert.Contains("accent", primary.Classes);
        Assert.True(primary.MinWidth >= 88);

        var cancel = SetupDialogChrome.StyleActionButton(new Button { Content = "Cancel" }, isCancel: true);
        Assert.True(cancel.IsCancel);
        Assert.True(cancel.MinWidth >= 88);
    }

    [Fact(Explicit = true)]
    public void SemanticResourcesAccessibilityAndHarmonizedDialogsWorkInLightAndDark()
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
                var dir = Path.Combine(FindRepoRoot(), "artifacts", "ui-07c");
                Directory.CreateDirectory(dir);

                try
                {
                    // 1. Verify semantic brushes resolve in Light and Dark
                    foreach (var key in new[] { "YatDangerBrush", "YatWarningBrush", "YatSuccessBrush", "YatInfoBrush", "YatMutedTextBrush" })
                    {
                        Assert.True(app.TryGetResource(key, ThemeVariant.Light, out var lightRes));
                        Assert.IsAssignableFrom<ISolidColorBrush>(lightRes);
                        Assert.True(app.TryGetResource(key, ThemeVariant.Dark, out var darkRes));
                        Assert.IsAssignableFrom<ISolidColorBrush>(darkRes);
                        Assert.NotEqual(((ISolidColorBrush)lightRes!).Color, ((ISolidColorBrush)darkRes!).Color);
                    }

                    // 2. Verify WorksheetExcelExportWindow button semantics, resize, and Light/Dark rendering
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    var exportWin = new WorksheetExcelExportWindow();
                    exportWin.Show();
                    Dispatcher.UIThread.RunJobs();

                    Assert.True(exportWin.CanResize);
                    var exportBtn = exportWin.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ExportButton");
                    Assert.NotNull(exportBtn);
                    Assert.Equal("Export", exportBtn!.Content);
                    Assert.True(exportBtn.IsDefault);
                    Capture(exportWin, Path.Combine(dir, "excel-export-light.png"));

                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    Dispatcher.UIThread.RunJobs();
                    Capture(exportWin, Path.Combine(dir, "excel-export-dark.png"));
                    exportWin.Close();

                    // 3. Verify MainWindow symbol-only button AutomationProperties.Name
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    var mainWin = new MainWindow();
                    mainWin.Show();
                    Dispatcher.UIThread.RunJobs();
                    var accessibleNames = mainWin.GetVisualDescendants()
                        .OfType<Button>()
                        .Select(AutomationProperties.GetName)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .ToArray();
                    Assert.Contains("Hide Project Explorer", accessibleNames);
                    Assert.Contains("Hide Graphs Panel", accessibleNames);
                    mainWin.Close();
                    Dispatcher.UIThread.RunJobs();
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
            throw new AggregateException(failure);
        }
    }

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
