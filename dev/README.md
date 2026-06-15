# dev/ — sandbox build & test loop

A self-contained way to **build and execute** this server's code against the real Mutagen
0.53.1 assemblies on Linux, with **no internet access to NuGet**. It reuses the dependency
DLLs already restored in `bin/Release/net8.0/`, so it works fully offline.

This exists so changes can be *tested*, not just reasoned about.

## One-time setup

```bash
dev/setup-dotnet.sh      # downloads the .NET 8 SDK via apt-get download + extracts it (no root)
```

This drops a usable SDK under `dev/.dotnet/` (gitignored). Re-run if the folder is wiped.

## Run the tests

```bash
dev/run-engine-test.sh   # builds the real engine code + a harness, copies fields between real overlays
dev/run-mcp-probe.sh     # runs the real MCP server over stdio and calls adapt_record with/without fields
```

`run-engine-test.sh` compiles the actual `Engine/*.cs` (PatchBuilder, RecordResolver,
RecordTypeRegistry, RecordDiffer) — no reimplementation — builds two mods, round-trips them
through binary overlays, and calls `PatchBuilder.BuildAdaptation` for several field sets.

## Gotchas learned the hard way

- **NuGet is blocked** in the sandbox. We reference the DLLs in `bin/Release/net8.0/` directly
  instead of `PackageReference`, so a prior `dotnet build` on Windows (which populated `bin/`)
  is a prerequisite.
- **`System.Text.Encoding.CodePages` v9** is hard-referenced by Mutagen but not in the runtime;
  the harness installs an `AssemblyLoadContext.Resolving` shim to satisfy it with the v8 copy.
  Test-harness only — never ship that shim.
- **Mount staleness:** the Linux bash mount can serve a *stale, truncated* view of a source file
  that was just edited through the file API (it keeps the old file size). If a fresh `cp` of a
  recently-edited `.cs` fails to compile with a phantom "unterminated string"/"} expected", the
  copy was truncated — not the real file. Re-copy after a short delay, or write the content
  directly in the sandbox.
