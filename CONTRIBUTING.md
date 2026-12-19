# Contributing

Read `AGENTS.md` for the coding conventions and architecture rules. Use the stable .NET 10 SDK. Keep changes focused, preserve compatibility and write regression tests for protocol changes.

```sh
dotnet build CodexLocalBridge.slnx
dotnet test --solution CodexLocalBridge.slnx --no-build
dotnet format CodexLocalBridge.slnx
```

Use real upstream evidence for protocol changes. Synthetic test fixtures belong in tests, not production paths. Document security-sensitive changes, test error paths, and avoid committing user-specific configuration, logs, tokens or local model files. Do not add dependencies without a concrete reason.
