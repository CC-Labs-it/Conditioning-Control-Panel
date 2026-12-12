# Avalonia UI Rules and Visual Verification

Reference for writing and debugging `CCP.Avalonia/` views, `ControlTheme` styles, icons, and localization bindings.

## AXAML and Code-Behind Rules

1. **Button access keys**: Avalonia `Button` parses `_` in raw `Content` strings as an access key, swallowing underscores in `snake_case` loc keys. Place a `<TextBlock>` inside the `Button` to opt out.
2. **Localization bindings**:
   - Use `{loc:Str key}` with `xmlns:loc="clr-namespace:ConditioningControlPanel.Avalonia.Localization"` for static strings, backed by `LocalizationManager` in `CCP.Core`.
   - Use `Loc.GetF` in code-behind for formatted strings containing numbers or arguments.
   - Avalonia keeps a `{loc:Str}` binding alive under a local `.Text` assignment, so assigning `.Text` in code is overwritten on language changes. Choose the key in code and bind it instead.
   - Inside dialogs, `$parent[Window]` resolves to the dialog `Window` hosting the control, not `MainShellWindow`.
3. **Icons (`fx:IconGlyph`)**:
   - Use Fluent UI System Icons via `<fx:IconGlyph Kind="..."/>` (`CCP.Avalonia/Controls/Icons/`), `<fx:IconLabel Key="..."/>`, or `{loc:StrBare key}` beside an `IconGlyph` for Core loc strings that carry a leading emoji. Keep Core localization JSON files unchanged; keep emoji only in user/chat/mod content and prose.
   - Keep `FluentIcons.*` references strictly inside `CCP.Avalonia/Controls/Icons/`. Mapping tables and brushes live in `CCP.Avalonia/Controls/Icons/IconMap.cs` and `CCP.Avalonia/Theme/Icons.axaml`.
   - Create a fresh `IconGlyph` per visual site (or via a `DataTemplate`); never put an `IconGlyph` control instance in a `Setter` value or shared resource.
   - Set `AutomationProperties.Name` on every icon-only button because `IconGlyph` is decorative until named.
   - Assert `.Kind` in tests (compile-checked via `IconKind`), never emoji text. `Tests/CCP.Avalonia.Tests/IconGuardTests.cs` enforces ratchets (`Baselines/*.count`) in both directions and reads content exceptions from `Tests/CCP.Avalonia.Tests/IconGuard.allow.txt`; lower baselines in the same PR when converting files.
4. **`ControlTheme` on templated controls**: An Avalonia `ControlTheme` replaces the default template wholesale. Always give a `ControlTheme` for templated controls (`Button`, `CheckBox`, `Slider`, `ComboBox`, etc.) a `Template` or `BasedOn="{StaticResource {x:Type ...}}"`. Property-only themes are safe only on non-templated controls such as `Border` and `TextBlock`.
5. **`ICommand.CanExecute`**: Avalonia re-evaluates `CanExecute` only when the command raises `CanExecuteChanged`. Raise `CanExecuteChanged` whenever mutable state affecting enablement changes.
6. **Inline `<ContentPresenter>` bindings**: Bind `Content="{TemplateBinding Content}"` (and `ContentTemplate="{TemplateBinding ContentTemplate}"` when needed) inside inline templates; a bare `<ContentPresenter/>` compiles clean and renders blank. See `CCP.Avalonia/Theme/Styles.xaml`.
7. **`InitializeComponent()` vs `AvaloniaXamlLoader.Load(this)`**:
   - Call generated `InitializeComponent()` in every new view so `x:Name` fields are populated.
   - `CCP.Avalonia/Views/Windows/MainShellWindow.axaml.cs` loads via `AvaloniaXamlLoader.Load(this)`, leaving generated `x:Name` fields null. In `MainShellWindow` partials, reach controls exclusively through the `Named<T>(name)` helper in `CCP.Avalonia/Views/Windows/MainShellWindow.TabNavigation.cs`.

## Headless Visual Verification

Prove every edited or new view renders headless on Linux with resolved strings and non-blank templated controls:

```bash
dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --render-view <TypeName> out.png
dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --render-all <dir>
```

Inspect the rendered PNG for raw `snake_case` keys, swallowed underscores, or empty button regions. `--render-all` fails on any view exception and prints `icon-census:`.
