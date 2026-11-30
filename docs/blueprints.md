# PNG, JPEG and C# project blueprints

[Українська](uk/blueprints.md) · [README](../README.md)

Install `Sunmeat.Lens.Roslyn` to analyze C# and work with project blueprints. Install `Sunmeat.Lens.Raster` to add PNG and JPEG export. The raster module uses Svg.Skia and SkiaSharp. Linux rendering uses Fontconfig and the fonts installed on the host. Its PNG and JPEG exporters use the same vector diagram as SVG, including theme colors, arrowheads and wrapped member text.

Call `SavePng`, `SaveJpeg`, or `SaveRaster`. The last method selects the codec from `.png`, `.jpg`, or `.jpeg`. Set `LensRasterOptions.Scale` from 0.25× to 8×. The default 3× triples both dimensions of the SVG viewport. JPEG quality defaults to 96 and accepts integers from 1 to 100. Image size is bounded to 16,384 pixels on each side and 64 megapixels overall. Render a smaller selection or lower the scale for very large class graphs.

## Blueprint files

A project blueprint uses the `.lens.json` convention, `"schema": "sunmeat-lens-project"` and `"schemaVersion": 1`. It describes the project name, target framework and source files. File entries can use `source` for a complete C# file or `namespace`, `usings` and `types` for structured declarations. Each structured type exposes its name, kind, access, modifiers, base types, generic parameters, constraints and member declarations. Members can include bodies. Methods are reproduced from captured or supplied declarations.

`FromFiles` uses the selected file names. `FromDirectory` preserves directory layout and applies the source scanner's scope rules. Complete captured source includes implementation text, so check the blueprint before sharing it. `Analyze` can turn either representation into a class diagram. Save diagram nodes and edges with `diagram.Save("classes.diagram.json")`.

`LoadJson` validates the schema, portable file paths and C# syntax. `GenerateProject` writes a new .NET SDK project with explicit compile inputs. It rejects duplicate paths and existing destinations. Optional values include `outputType`, `allowUnsafe`, `defines` and fixed `packages`. Generation writes project and source files. Building or restoring the generated project is a separate action. The safe analysis frontend reports unresolved package symbols until they are available in its analysis scope. [Schema](project-blueprint.schema.json) · [Prepared preset](../examples/BlueprintDemo/gallery.lens.json)

## Playground commands

~~~sh
dotnet run -c Release --project examples/LensPlayground -- --diagram examples/EducationalDemo/Gallery.cs artifacts/gallery
dotnet run -c Release --project examples/LensPlayground -- --blueprint artifacts/gallery/project.lens.json artifacts/recreated-gallery
dotnet build artifacts/recreated-gallery
~~~

The demo command also produces PNG, JPEG, graph JSON, an editable project preset and a generated example project. [Playground](../README.md)
