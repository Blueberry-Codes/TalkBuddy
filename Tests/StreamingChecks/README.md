# Streaming regression checks

Run from the repository root with the .NET 10 SDK:

```powershell
dotnet run --project Tests/StreamingChecks/StreamingChecks.csproj
```

These dependency-free checks exercise token batching, concurrent producer/consumer access,
pending text at completion/Stop/error, Unicode, and rejection of late tokens. They do not
launch the UI or load a model. Live UI verification should also cover normal completion,
Stop, a backend error, thinking blocks, tool activity pills, manual scrolling, and the
streaming cursor.
