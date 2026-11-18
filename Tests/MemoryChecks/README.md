# Memory regression checks

Run from the repository root with the .NET 10 SDK:

```powershell
dotnet run --project Tests/MemoryChecks/MemoryChecks.csproj
```

Checks cover legacy `Notes.md` compatibility, add/edit/delete, character limits,
concurrent saves (including two separate app processes), stale-edit protection, failed
reads/writes and recovery, and the actual `save_note` / `read_notes`
tools. Avalonia Headless also exercises the real memory window: drafts, save,
discard, delete, close, duplicate-note conflict recovery, minimum-size layout, animation
cleanup, and completed-message action visibility. Checks also cover cancellation during
the LLamaSharp tool runner's simulated typing without loading a model.

Regression cases include saving a full 2,177-character response, editing within the shared
memory budget, long-draft editor/close-prompt bounds, and measuring bubble height, scroll
extent, and scroll position across both phases of the real cursor blink timer.

To save rendered window previews alongside the test output:

```powershell
dotnet run --project Tests/MemoryChecks/MemoryChecks.csproj -- --previews
```

The harness uses isolated files beneath its build output. It never loads a model
or reads/writes the user's actual notes or settings. Avalonia Headless 11.2.8 matches
the app's currently restored Avalonia version and is used only by this test project.
