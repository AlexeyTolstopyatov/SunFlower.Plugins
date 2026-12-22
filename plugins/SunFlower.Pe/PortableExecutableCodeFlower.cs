// CoffeeLake (C) 2026-*
//
// PE code-bytes highlight. Runs the PE decoder and emits a byte-range overlay
// covering every reachable instruction in the executable sections, which the
// client paints on the open hex tab (used single-color for sunflower 5.0)

using Sunflower.Abstractions;
using Sunflower.Pe.Services;

namespace Sunflower.Pe;

[Flower(FlowerTarget.Highlight)]
[FlowerVersionContract(5, 0, 0)]
public class PortableExecutableCodeFlower : IFlower
{
    private const string CodeCategory = "code";

    [Seed(
        name: "Code Bytes",
        description: "File ranges of reachable instructions across executable sections.")]
    public FlowerHighlight Highlight { get; private set; } =
        new([], []);

    public string Name => "PE Show Code Bytes";

    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var dump = new PeDumpManager(filePath);
        var imports = new PeImportsManager(dump.ImageDetails, filePath);
        var exports = new PeExportsManager(dump.ImageDetails, filePath);
        var relocs = new PeBaseRelocationManager(dump.ImageDetails, filePath);

        imports.Dump();
        exports.Dump();

        var decoder = new PeDecoderService(filePath, dump, imports, exports, relocs);
        
        var segments = decoder.GetCodeRanges()
            .Select(r => new HighlightSegment(r.FileOffset, r.FileOffset + r.Length, CodeCategory, CodeCategory))
            .ToArray();

        Highlight = FlowerHighlightBuilder.Build(
            [new HighlightLegendEntry(CodeCategory, "Code (instructions)")],
            segments);
    });
}
