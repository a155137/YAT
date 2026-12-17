# YAT Reusable Design System (v1.0.0)

## 1. Design Philosophy (UI/UX Pro Max + Human Factors)

YAT is a compact, data-intensive Windows semiconductor engineering desktop application built on **Avalonia FluentTheme** and **SkiaSharp**.

- **Three Dominant Focal Points**: Each primary screen organizes attention into ~3 clear zones (e.g., MainWindow: `Worksheet Workspace` primary, `Project Explorer` secondary, `Graphs Panel` tertiary).
- **Compact Information Density**: Prefer hairline dividers (`1px` `SystemControlForegroundBaseLowBrush`), crisp `12–13px` typography, and `4 / 8 / 12 / 16` spacing over decorative cards or excess whitespace.
- **Progressive Disclosure with Active Summaries**: Secondary configuration groups collapse by default while surfacing non-default state badges (`Custom`, `Force Mode`, `Recovery`) and keeping critical warnings visible outside collapsed containers.
- **Graph Rendering Independence**: Application UI typography and theme brushes never alter `GraphAppearanceOptions`, custom graph font sizes, or PNG/PPTX export rendering.

## 2. Theme-Aware Semantic Brushes (Light & Dark)

Always bind to Avalonia `DynamicResource` / `GetResourceObservable` tokens rather than hardcoded hex colors:

| Role | Avalonia Token | Usage |
|---|---|---|
| Primary Surface | `SystemControlBackgroundAltHighBrush` | Window / active content host |
| Elevated / Card Surface | `SystemControlBackgroundChromeMediumLowBrush` | Breadcrumb, setup cards (`SetupDialogChrome`) |
| Hairline Border | `SystemControlForegroundBaseLowBrush` | Panel dividers, card borders |
| Secondary Label | `SystemControlForegroundBaseMediumBrush` | Status text, metadata subtitles |
| Section Header | `SystemControlForegroundBaseMediumHighBrush` | Panel & card headers |
| Hover Highlight | `SystemControlHighlightListLowBrush` | Compact toolbar button `:pointerover` |
| Active Accent | `ProjectExplorerActiveIconBrush` / `SystemControlHighlightAccentBrush` | Active worksheet/graph marker, focus ring |
| Danger / Error | `YatDangerBrush` (`#C42B1C` Light / `#FF7B72` Dark) | Validation errors, failure banners |
| Warning | `YatWarningBrush` (`#9A5B00` Light / `#F5B942` Dark) | Force/Recovery warnings, bulk limit notices |
| Success | `YatSuccessBrush` (`#107C10` Light / `#4EC970` Dark) | Passed validation/verification states |
| Info | `YatInfoBrush` (`#0067C0` Light / `#60CDFF` Dark) | Active rule summaries, status feedback |
| Muted Text | `YatMutedTextBrush` (`#5F6368` Light / `#A0A6B0` Dark) | Supporting hints, tick notices, secondary subtitles |

> **Accessibility**: Every icon-only or symbol-only interactive control (`×`, `←`, `→`, `⋮⋮`, `x`) must define `AutomationProperties.Name`. Use `SetupDialogChrome.BindSemanticForeground`, `BindSemanticBorder`, and `StyleActionButton` in C# dialogs.

## 3. Typography & Spacing Scale

- **Page / Worksheet Title**: `15–16px` SemiBold
- **Section / Panel Header**: `12–13px` SemiBold
- **Body / Controls / Tree / List**: `12–13px` Regular
- **Metadata / Badges / Compact Toolbar**: `11px` Regular
- **Spacing**: `4px` (tight inline), `8px` (standard control/button gap), `10–12px` (card padding / section gap), `16px` (dialog outer margin).

## 4. Action-Specific Button Semantics

- **Graph Setup**: `Create Graph` / `Cancel`
- **FT Import Wizard**: `< Back` / `Next >` / `Import` / `Cancel Import` / `Close`
- **Profile Builder**: `< Back` / `Next >` / `Validate` / `Save` / `Cancel`
- **Graph & Analysis Sub-Editors**: `OK` / `Cancel` (plus `Set as Default` / `Reset to Default` / `Restore Factory Defaults` where applicable)
- **Filter**: `Apply Filter` / `Cancel`
- **Exports**: `Export` / `Cancel`

## 5. Windowing & Lifecycle Rules

- **Single Taskbar Entry**: `MainWindow` owns the single Windows taskbar entry; all secondary dialogs and independent `GraphWindow` instances set `ShowInTaskbar = false`.
- **Minimum Window Size**: `MainWindow` enforces `MinWidth="760" MinHeight="480"`; `GraphWindow` enforces `MinWidth=320 MinHeight=240`.
- **Locally-Scoped Styles**: Dialog chrome helpers (`SetupDialogChrome.cs`) and `MainWindow.axaml` selector styles (`ListBox#GraphsList`, `TreeView#ProjectExplorerTree`, `Button.yat-graph-toolbar-btn`) are scoped to avoid unintended global overrides.
