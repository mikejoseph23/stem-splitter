# M19 MCP Server: worker summary

- **Status:** Completed
- **Start:** 2026-12-01 18:49  **End:** 2026-12-01 19:12
- **Commit:** `ff680eb`

## Checklist

- [x] `stem-splitter mcp`: stdio MCP server on `ModelContextProtocol` 2.4.0. Stdout is protocol only. Logs go to stderr and `<logs>/mcp.log` (`McpLogProvider`). Real-process test proves stdout.
- [x] One tool per catalog command, generated at run time. S17 open question answered: **the SDK can register tools at runtime** through `McpServerOptions.Handlers.ListToolsHandler` / `CallToolHandler`, so no build-time generation is needed. Name = dots to underscores, description = summary (Remote tools add "Needs the Stem Splitter app (or `stem-splitter host`) to be running."), input schema from the `[CommandArg]` attributes (type, enum from `Choices`, required, default and path hints in the description). No tool is written by hand; the catalog is read on every list and call.
- [x] Same routing as the CLI: the verb uses the CLI session's `RoutingCommandBus`, built lazily on the first tool call. A Remote tool with no host returns `CommandCatalog.NoHostSentence` as an error result (it names `stem-splitter host`).
- [x] Progress notifications (only when the client sends a progress token; serialized, strictly increasing, drained before the result) and cancellation (the call token reaches the command).
- [x] Tests (see below).
- [x] README section (below). Nothing run, no client configuration touched.

## Behavior notes

- Arguments are validated in the server (`McpToolBuilder.BindArguments`): unknown name, missing required, wrong type, bad choice all give an error result with a sentence. Paths are made absolute against the server's working directory and catalog defaults applied, as the CLI does. on/off words are accepted for booleans.
- A failing command, or an exception from the bus, is `isError: true` with the sentence as text. Success is the result JSON as pretty text (no structured content or output schema).
- The client SDK hands progress notifications to the handler concurrently, so arrival order at a client is not send order; values are strictly increasing so a client can sort. Documented in the test.

## Files

- New: `native/src/StemSplitter.Cli/Mcp/{McpToolBuilder,McpCommandServer,McpVerb,McpLogProvider}.cs`; `native/tests/StemSplitter.Cli.Tests/Mcp/{McpRig,McpServerTests,McpLongCommandTests,McpStdioTests}.cs`.
- Edited: `CliApp.cs` (one line adding the `mcp` verb), `StemSplitter.Cli.csproj` (PackageReference `ModelContextProtocol`; version and notice row were already in `Directory.Packages.props` / `THIRD-PARTY-NOTICES.md`), and `tests/StemSplitter.Cli.Tests/VerbTests.cs` (outside my listed files: the "every leaf is a catalog verb" test now allows `mcp` beside `host`; it would have failed otherwise).

## Tests

13 new tests in `Cli.Tests/Mcp`: tool set equals the catalog read at run time (names, description prefix, object schema); schemas from attributes (required, enum, types); `library_list` and `library_info` round trip through an in-process client; `status` with no host gives the documented sentence; failed command is a readable error and the connection survives; bad arguments; defaults and absolute paths; progress in order with the right totals; no progress when not asked; cancellation reaches the command and the server keeps serving; a bus exception becomes an error result; a real `dotnet stem-splitter.dll mcp` process (temp `STEM_CACHE_DIR`/`STEM_DATA_DIR`) where every stdout line is JSON-RPC, tools/list equals the catalog, library_list and status work, and the log reaches stderr and `mcp.log`.

`native/gate.sh fast` at commit time (under the merge lock): shims, build (warnings as errors), **800 tests passed, 0 failed**, win-x64 and linux-x64 cross-builds, Python/JS (46 JS pass) all green; about 27 s. The script itself exited 1 at the very end with `gate.sh: line 143: run_lane: command not found`: that is M12's uncommitted edit to `native/gate.sh` (the hardware branch calls a function not defined at that point), not M19.

## For the orchestrator

- No contract changes needed. The plan's S17 open item ("whether tools can be registered at runtime") is resolved: yes.
- M17 and M18 commands appear as tools with no MCP work, as long as their args records use `[CommandArg]`. A property without the attribute is not in the tool's schema (same as the CLI).
- Optional later: structured content/output schema from the result records, if a client wants it.

## README draft section

```markdown
## Use it from an MCP client

`stem-splitter mcp` runs a stdio MCP server with one tool per command (`library_list`, `split`, `status`, `stem_mute`, and so on). Tools that control the player need the Stem Splitter app, or `stem-splitter host`, to be running; the rest work without it.

Add it to Claude Code:

    claude mcp add stem-splitter -- stem-splitter mcp

Other clients: run `stem-splitter mcp` as a stdio server (command `stem-splitter`, argument `mcp`). Logs go to stderr and to `mcp.log` in the logs folder.
```

Review Materials: none
