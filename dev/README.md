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
dev/run-engine-test.sh     # builds the real engine code + a harness, copies fields between real overlays
dev/run-leveled-test.sh    # builds the real LeveledListEngine + WorldspaceEngine + a harness and asserts
                           # decode/flatten/audit and interior+exterior placement traversal (16 checks)
dev/run-mcp-probe.sh       # runs the real MCP server over stdio and calls adapt_record with/without fields
```

`run-engine-test.sh` compiles the actual `Engine/*.cs` (PatchBuilder, RecordResolver,
RecordTypeRegistry, RecordDiffer) — no reimplementation — builds two mods, round-trips them
through binary overlays, and calls `PatchBuilder.BuildAdaptation` for several field sets.

`run-leveled-test.sh` compiles the actual `LeveledListEngine` and `WorldspaceEngine` (plus their
engine deps) against `dev/src/LeveledWorldspaceHarness.cs`, which builds a master with nested
leveled lists (a sublist, an empty list, a dangling reference, a circular pair) and placed
references in both an interior cell and an exterior worldspace cell, then asserts decode / flatten /
audit and the placement traversal — 16 checks, exit non-zero on any failure.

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
