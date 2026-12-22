// CoffeeLake (C) 2026-*
//
// MZ/COM code-bytes highlight. Runs the DOS decoder and emits a byte-range overlay
// covering every reachable instruction.

using Sunflower.Abstractions;
using Sunflower.Dasm;
using Sunflower.Mz.Services;

namespace Sunflower.Mz;

[Flower(FlowerTarget.Highlight)]
[FlowerVersionContract(5, 0, 0)]
public class DosCodeFlower : IFlower
{
    private const string CodeCategory = "code";

    [Seed(
        name: "Code Bytes",
        description: "File ranges of reachable instructions.")]
    public FlowerHighlight Highlight { get; private set; } =
        new FlowerHighlight([], []);

    public string Name => "MZ/COM Show Code Bytes";

    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var factory = new DecoderFactory(IsaType.I286);
        var ranges = factory.DecodeRanges(filePath);

        var segments = ranges
            .Select(r => new HighlightSegment(r.FileOffset, r.FileOffset + r.Length, CodeCategory, CodeCategory))
            .ToArray();

        Highlight = FlowerHighlightBuilder.Build(
            new[] { new HighlightLegendEntry(CodeCategory, "Code (instructions)") },
            segments);
    });
}
