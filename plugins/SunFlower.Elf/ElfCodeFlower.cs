// CoffeeLake (C) 2026-*
//
// ELF code-bytes highlight. Runs the ELF decoder and emits a byte-range overlay
// covering every reachable instruction in the executable sections.

using Sunflower.Abstractions;
using Sunflower.Elf.Services;

namespace Sunflower.Elf;

[Flower(FlowerTarget.Highlight)]
[FlowerVersionContract(5, 0, 0)]
public class ElfCodeFlower : IFlower
{
    private const string CodeCategory = "code";

    [Seed(
        name: "Code Bytes",
        description: "File ranges of reachable instructions across executable sections.")]
    public FlowerHighlight Highlight { get; private set; } =
        new FlowerHighlight([], []);

    public string Name => "ELF Show Code Bytes";

    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var dump = new ElfDumpManager(filePath);
        var decoder = new ElfDecoderService(filePath, dump);

        var segments = decoder.GetCodeRanges()
            .Select(r => new HighlightSegment(r.FileOffset, r.FileOffset + r.Length, CodeCategory, CodeCategory))
            .ToArray();

        Highlight = FlowerHighlightBuilder.Build(
            new[] { new HighlightLegendEntry(CodeCategory, "Code (instructions)") },
            segments);
    });
}
