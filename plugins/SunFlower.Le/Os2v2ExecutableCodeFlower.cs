// CoffeeLake (C) 2026-*
//
// LX code-bytes highlight. Runs the LX decoder and emits a byte-range overlay
// covering every reachable instruction in the executable objects.

using Sunflower.Abstractions;
using Sunflower.Le.Services;

namespace Sunflower.Le;

[Flower(FlowerTarget.Highlight)]
[FlowerVersionContract(5, 0, 0)]
public class Os2v2ExecutableCodeFlower : IFlower
{
    private const string CodeCategory = "code";

    [Seed(
        name: "Code Bytes",
        description: "File ranges of reachable instructions across executable objects.")]
    public FlowerHighlight Highlight { get; private set; } =
        new FlowerHighlight([], []);

    public string Name => "LX Show Code Bytes";

    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var dump = new LxDumpManager(filePath);
        var decoder = DecoderServiceFactory.Create(filePath, dump);

        var segments = decoder.GetCodeRanges()
            .Select(r => new HighlightSegment(r.FileOffset, r.FileOffset + r.Length, CodeCategory, CodeCategory))
            .ToArray();

        Highlight = FlowerHighlightBuilder.Build(
            new[] { new HighlightLegendEntry(CodeCategory, "Code (instructions)") },
            segments);
    });
}
