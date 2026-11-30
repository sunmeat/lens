# Input limits and privacy

[Українська](uk/security.md) · [README](../README.md)

The PE frontend opens only the named file and reads ECMA-335 metadata with `PEReader`. Lens never loads that input as an executable assembly. Metadata analysis bounds signature sizes and encoded counts before decoding. Unsupported enum attribute arguments can retain bounded hexadecimal metadata. Assembly references are recorded by identity without probing dependencies. Access or format errors return partial models with stable diagnostics.

The source frontend reads regular input text and project XML. XML DTDs are prohibited. Project discovery confines file references to the supplied project or solution root and skips symbolic links and reparse points. The scanner never invokes MSBuild, restore, plugins, analyzers, generators, external commands or build scripts. For inputs controlled by a process that can modify the filesystem during scanning, use a read-only snapshot and process-level resource isolation.

Object inspection skips static values and untrusted getters by default. Standard array, list, dictionary and hash-set enumeration is bounded. Opting in to getters, arbitrary sequences or `ILensAnalyzer` callbacks executes application code. Redaction checks explicit sensitivity attributes and common secret-related member and string-key names. Inspect and share snapshots only within the appropriate data boundary. Attribute values, literal constants, names and paths can be sensitive.

Default limits are 10,000 types, 100,000 members, 2,000 object nodes, depth 5, 50 items per collection, 128 MiB per PE, 2 MiB per source file and 1,000 source/project/solution inputs in one analysis. Source analyses also cap total input at 64 MiB and discovery at 40,000 entries per scanned root. Type graphs retain up to 50,000 distinct relationships. Diagrams show up to 100 nodes by default, with a configurable maximum of 500 and an edge budget of 2,500. The HTML type list shows the first 2,000 modeled types with bounded member details and a 64-node diagram preview.

Generated HTML escapes dynamic markup, uses text-only DOM operations for interactive values, and declares a content policy that excludes network resources. SVG uses XML escaping and literal RGB palette colors. Standard SVG output contains neither scripts nor external dependencies. Lens makes no telemetry or hosted rendering requests. [Private disclosure](../SECURITY.md)
