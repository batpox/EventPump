# Public API documentation

For published applications and DLLs, give every public type, constructor, property, method, and event a concise, one-line XML `<summary>` describing its behavior. Document positional record parameters so generated properties receive IntelliSense descriptions. Place XML comments before attributes, and document protected members exposed to derived classes.

Keep XML documentation generation enabled and include the generated XML alongside published assemblies and in NuGet packages. Missing public API documentation (CS1591) is a build error. Run the solution build and existing smoke checks before merging.

## Performance and allocation strategy

Size storage by peak concurrent demand. Keep the simple API and make expensive optional behavior explicit. Put work that depends on configuration at setup or subscription time. Keep the standard path compatible.

| Area | Development target |
| --- | --- |
| Simulation | Zero recurring engine allocations on measured, warmed paths within reserved capacity. |
| Local messaging | Reuse routes and handler snapshots. Provide typed delivery for high-rate producers. |
| Remote messaging | Bound pending work. Specify acknowledgment, ordering, overflow, timeout and shutdown behavior. |
| Logging | Bound memory, flush by volume and age, expose loss counters and avoid formatting disabled diagnostics. |
| Visualization | Measure responsiveness separately. Coalesce replaceable state only. |
| Configuration and discovery | Prefer clear lifecycles, reliable recovery and actionable errors. |

For each new hot path, document object ownership, recurring allocations, capacity growth, contention and failure behavior. Do not reuse objects after handing ownership to application code. Preserve deterministic ordering and durable defaults. Never silently weaken guarantees to make a benchmark faster.

Add allocation regression tests after warmup and separately benchmark time, memory, collections and tail latency. Include concurrent producers, subscription changes, overload, cancellation, sink or network failure, recovery and shutdown where applicable. Record runtime, OS, CPU, configuration and workload. Run long soaks on representative hardware before claiming sustained throughput. External code can still allocate and trigger process-wide GC.

Use the standalone .NET 10 BenchmarkDotNet project described in [performance guidance](docs/Performance.md). Keep benchmark dependencies outside shipping libraries. Run the relevant tests in Release and report measured results separately from estimates.

## IntelliSense for public APIs

Give each public and protected type and member a concise XML summary. Use `<inheritdoc/>` for an unchanged inherited contract. In fluent chains, explain what the call changes, when it takes effect and any ordering constraints. Mention units, defaults, side effects, ownership, exceptions and return values when they matter to a caller. Avoid restating the signature, file headers and revision histories.

Build libraries with XML documentation enabled. Check the XML beside each shipped DLL in every target framework and verify representative tooltips from a consuming project. Fix missing documentation at its source rather than suppressing CS1591.
