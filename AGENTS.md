# Public API documentation

For published applications and DLLs, give every public type, constructor, property, method, and event a concise, one-line XML `<summary>` describing its behavior. Document positional record parameters so generated properties receive IntelliSense descriptions. Place XML comments before attributes, and document protected members exposed to derived classes.

Keep XML documentation generation enabled and include the generated XML alongside published assemblies and in NuGet packages. Missing public API documentation (CS1591) is a build error. Run the solution build and existing smoke checks before merging.
