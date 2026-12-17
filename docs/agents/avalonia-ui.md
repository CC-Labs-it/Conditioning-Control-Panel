# Avalonia UI Rules and Visual Verification

Reference for writing, porting, and debugging `CCP.Avalonia/` AXAML views, `ControlTheme` styles, Fluent icons, localization bindings, and `MainShellWindow` partials.

## WPF-to-Avalonia Quick Mapping

| WPF | Avalonia |
|---|---|
| `Style="{StaticResource X}"` | `Theme="{StaticResource X}"` |
| `<Style x:Key TargetType>` | `<ControlTheme x:Key TargetType>` |
| `Visibility="Collapsed"` | `IsVisible="False"` (bind `IsVisible` directly to `bool`; drop `BoolToVisibility`) |
| `Panel.ZIndex` | `ZIndex` |
| `{loc:Str key}` | `{loc:Str key}` with `xmlns:loc="clr-namespace:ConditioningControlPanel.Avalonia.Localization"` |

## AXAML and Code-Behind Rules

1. **Button access keys**: Avalonia `Button` parses `_` in raw `Content` strings as an access key, swallowing underscores in `snake_case` loc keys. Place a `<TextBlock>` inside the `Button` to opt out.
2. **Localization bindings**:
   - Use `{loc:Str key}` for static strings backed by `LocalizationManager` in `CCP.Core`.
   - Read the original code-behind before writing bindings: use `Loc.GetF` in code-behind for formatted strings carrying numbers or arguments.
   - Avalonia keeps a `{loc:Str}` binding alive beneath a local `.Text` assignment, so assigning `.Text` in code gets overwritten on language changes. Choose the key in code and bind it instead.
   - Inside dialogs, `$parent[Window]` resolves to the hosting dialog `Window`, not `MainShellWindow`.
3. **Icons (`fx:IconGlyph`)**:
   - Use Fluent UI System Icons via `<fx:IconGlyph Kind="..."/>` (`CCP.Avalonia/Controls/Icons/`), `<fx:IconLabel Key="..."/>`, or `{loc:StrBare key}` beside an `IconGlyph` for Core loc strings that carry a leading emoji. Keep Core localization JSON files unchanged; keep emoji only in user/chat/mod content and prose (see `docs/avalonia-decisions.html`).
   - Keep `FluentIcons.*` references strictly inside `CCP.Avalonia/Controls/Icons/`. Mapping tables and brushes live in `CCP.Avalonia/Controls/Icons/IconMap.cs` and `CCP.Avalonia/Theme/Icons.axaml`.
   - Construct a fresh `IconGlyph` per visual site (or via a `DataTemplate`); placing a Control instance in a `Setter` value or shared resource throws or vanishes on second use.
   - Set `AutomationProperties.Name` (tooltip key) on every icon-only button because `IconGlyph` is decorative until named.
   - Grep for code matching controls by emoji text before converting a file. Assert compile-checked `.Kind` (`IconKind`) in tests instead of emoji text.
   - `Tests/CCP.Avalonia.Tests/IconGuardTests.cs` enforces ratchets (`Baselines/*.count`) in both directions and reads content exceptions from `Tests/CCP.Avalonia.Tests/IconGuard.allow.txt`; lower the baseline in the same PR when converting files.
4. **`ControlTheme` on templated controls**: An Avalonia `ControlTheme` replaces the default template wholesale. Always give a `ControlTheme` for templated controls (`Button`, `CheckBox`, `Slider`, `ComboBox`, etc.) a `Template` or `BasedOn="{StaticResource {x:Type ...}}"`. Property-only themes work only on non-templated controls such as `Border` and `TextBlock`.
5. **`ICommand.CanExecute`**: Avalonia re-evaluates `CanExecute` only when the command raises `CanExecuteChanged`. Raise `CanExecuteChanged` whenever mutable state affecting enablement changes.
6. **Inline `<ContentPresenter>` bindings**: Bind `Content="{TemplateBinding Content}"` (and `ContentTemplate="{TemplateBinding ContentTemplate}"` when needed) inside inline templates; a bare `<ContentPresenter/>` compiles clean and renders blank. See `CCP.Avalonia/Theme/Styles.xaml`.
7. **`InitializeComponent()` vs `AvaloniaXamlLoader.Load(this)`**:
   - Call generated `InitializeComponent()` in every new view so `x:Name` fields are populated.
   - `CCP.Avalonia/Views/Windows/MainShellWindow.axaml.cs` loads via `AvaloniaXamlLoader.Load(this)`, leaving generated `x:Name` fields permanently `null`. In `MainShellWindow` partials, reach controls exclusively through `Named<T>(name)` in `CCP.Avalonia/Views/Windows/MainShellWindow.TabNavigation.cs`.

## Restoring Stubbed Logic (`ponytail:` Notes)

Treat any `// ponytail:` note in `CCP.Avalonia/` as a historical note, not live truth: grep `CCP.Core/` for the named dependency and trust the grep rather than the comment. Track progress by counting files still carrying notes or distinct blockers (`grep -rl "ponytail:" CCP.Avalonia --include="*.cs" --include="*.axaml" | wc -l`), not raw note counts.

## Completion Criteria (Headless Visual Verification)

Prove every edited or new view renders headless on Linux with resolved strings and non-blank templated controls:

```bash
dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --render-view <TypeName> out.png
dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --render-all <dir>
dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --smoke
dotnet test Tests/CCP.Avalonia.Tests/CCP.Avalonia.Tests.csproj
```

Inspect the rendered PNG for raw `snake_case` keys, swallowed underscores, or empty button regions. `--render-all` fails on any view exception and prints `icon-census:`. Run `--nav-check` locally after touching `MainShellWindow` partials or `NavCheck`.
