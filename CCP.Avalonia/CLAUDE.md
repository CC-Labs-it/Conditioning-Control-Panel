# CCP.Avalonia

Cross-platform desktop head (`net10.0`, Windows and Linux) built on Avalonia, sharing `CCP.Core` and `/Assets`.

- Read `../docs/agents/avalonia-ui.md` before editing AXAML views, `ControlTheme` styles, `fx:IconGlyph` icons, `{loc:Str}` bindings, or `MainShellWindow` partials.
- Read `../docs/agents/web-3d-pillars.md` before editing `Views/Games/` hosts, `Platform/WebAssetServer.cs`, or `Controls/Fx/FrameClock.cs`.
- Verify UI changes headless with `--render-view` / `--render-all` and `dotnet test Tests/CCP.Avalonia.Tests/CCP.Avalonia.Tests.csproj`.
