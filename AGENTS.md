# Codex Local Bridge development rules

## C# conventions

- Use C# 14 and .NET 10, file-scoped namespaces, four spaces, Allman braces and explicit access modifiers.
- PascalCase for types, methods, properties and enums; camelCase for locals and parameters; `_camelCase` for private fields; `I` for interfaces. Constants use PascalCase.
- Use `var` when the type is evident, concise meaningful names, straightforward control flow and one cohesive type per file where practical.
- No redundant comments, arbitrary line breaks, dense statement chains or excessive vertical whitespace. Explain only non-obvious protocol, ownership, security or concurrency constraints.
- Prefer sealed classes and concrete dependencies; do not introduce interfaces, speculative layers, factories or packages without a demonstrated need.
- Keep async suffixes, cancellation, disposal and nullable references accurate. Never hide errors or return fabricated production data.

## Architecture and invariants

- Core owns compatibility transforms, bounded IO and telemetry. Host owns ASP.NET Core, configuration, local-only management and upstream routing. Management owns native Codex integration and persistence. Windows owns the tray, autostart and optional backend process lifecycle. Tests depend on production projects, never the reverse.
- Keep the existing private provider route and Codex catalog schema compatible. Never publish account credentials, private routes, raw prompts, tool arguments, tool results or captured sessions to logs or source control. Opt-in bounded traffic inspection is local and memory-only.
- The bridge translates currently offered tools; Codex alone authorizes and executes tools. Preserve aliases, call IDs, schemas and arguments. Historical calls cannot authorize new tools.
- Cloud forwarding must remain isolated from local adaptation and filtering; cloud body inspection requires explicit opt-in. Fixed cloud host, loopback-only backend, no redirects, proxy or cookies.
- Browser access is limited to explicit dashboard endpoints with exact loopback Host, same-origin checks and a session mutation token. Inference routes retain the original non-browser guard.
- Never invent backend queue depth, token throughput, model status or hardware telemetry. Distinguish upstream, bridge and browser timings.
- Do not change llama.cpp hardware flags, Codex state, catalog, task scheduler or installed services without explicit approval. The YAML editor may write only the user-selected file after an explicit save, with revision validation and a backup; drafts never change the file. Never terminate an external backend or run commands supplied through an arbitrary dashboard path.

## Verification

Run `dotnet build CodexLocalBridge.slnx` and `dotnet test --solution CodexLocalBridge.slnx --no-build` before claiming the build passes. Use `dotnet format CodexLocalBridge.slnx` for formatting and review the diff. Live Windows/Codex probes are separate from deterministic tests. Report unavailable tooling, failing tests and unverified assumptions explicitly.
