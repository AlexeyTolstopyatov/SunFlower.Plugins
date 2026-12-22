// CoffeeLake (C) 2026-*
//
// NE code-bytes highlight. Runs the NE decoder and emits a byte-range overlay
// covering every reachable instruction in the .CODE segments.

using Sunflower.Abstractions;
using Sunflower.Ne.Services;

namespace Sunflower.Ne;

[Flower(FlowerTarget.Highlight)]
[FlowerVersionContract(5, 0, 0)]
public class NewExecutableCodeFlower : IFlower
{
    private const string CodeCategory = "code";

    [Seed(
        name: "Code Bytes",
        description: "File ranges of reachable instructions across .CODE segments.")]
    public FlowerHighlight Highlight { get; private set; } =
        new FlowerHighlight([], []);

    public string Name => "NE Show Code Bytes";

    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var dump = new NeDumpManager(filePath);
        var decoder = new NeDecoderService(filePath, dump, dump.TargetCpu);

        var segments = decoder.GetCodeRanges()
            .Select(r => new HighlightSegment(r.FileOffset, r.FileOffset + r.Length, CodeCategory, CodeCategory))
            .ToArray();

        Highlight = FlowerHighlightBuilder.Build(
            new[] { new HighlightLegendEntry(CodeCategory, "Code (instructions)") },
            segments);
    });
}
