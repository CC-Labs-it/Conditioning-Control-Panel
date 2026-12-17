# CCP.Core

Shared `net10.0` engine used by every head (`CCP.Avalonia`, `CCP.VR`, and the legacy WPF head). Contains business logic, rules, models, math, protocols, persistence shapes, and platform interfaces with no UI toolkit or Win32 dependencies.

- Read `../docs/agents/core-architecture.md` for Core invariants, compile-clean runtime traps, and the file-move procedure.
- Run `bash .github/scripts/core-guards.sh` and `dotnet test Tests/CCP.Core.Tests/CCP.Core.Tests.csproj` before finishing Core changes.
