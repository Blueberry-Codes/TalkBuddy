# Document, hardware, and guided-chat checks

```powershell
dotnet run --project Tests/FeatureChecks/FeatureChecks.csproj
dotnet run --project Tests/FeatureChecks/FeatureChecks.csproj -- --previews
```

The suite uses generated PDF/Word/text fixtures, isolated conversation and note stores,
Avalonia Headless with Skia, and a controlled backend. It covers extraction limits,
unreadable documents, cancellation while switching conversations, saved snapshots,
legacy chat JSON, the actual chat window's attachment/send/regenerate/Stop/error paths,
hardware advice, and an optional guide that stages a prompt without sending or replacing
an existing draft.

Chat recovery checks cover empty completions, tasks that fault or omit a completion
event, cleanup that finishes after the completion event, persisted unanswered prompts,
inline edit and retry with composer-draft preservation, and failure metadata staying out
of model context. The real Image Studio window is opened/closed while a controlled chat
turn is pending; browsing must leave native image inference uninitialized and chat active.
Shared-inference UI reservations are exercised without running a real GPU model.

No real model, GPU inference, internet request, user settings file, or normal chat data
is used. Previews are written beneath the test build output. The main window accepts
injected dependencies for these checks; the normal parameterless app entry point keeps
its standard startup. Native image inference is initialized on first model load for an
explicit generation, rather than just by opening Image Studio.

For native drag/drop, the system file picker, and real models, use the
[bulk test checklist](../BULK_TEST_CHECKLIST.md).
