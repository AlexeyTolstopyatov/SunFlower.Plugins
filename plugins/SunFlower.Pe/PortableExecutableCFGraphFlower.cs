using Sunflower.Abstractions;
using Sunflower.Abstractions;
using Sunflower.Dasm;
using Sunflower.Dasm.Managed;
using Sunflower.Graphix;
using Sunflower.Pe.Headers;
using Sunflower.Pe.Models;
using Sunflower.Pe.Services;

namespace Sunflower.Pe;

[Flower(FlowerTarget.Graph, "fgr")]
[FlowerVersionContract(5, 0, 0)]
public class PortableExecutableCFGraphFlower : IFlower
{
    [Seed(name: "Control Flow Graph",
          description: "Basic blocks grouped by procedure, with cross-procedure calls, " +
                        "imports, and unresolved indirect targets.")]
    public FlowerGraph Graph { get; private set; } =
        new(GraphType.InstructionBlock, [], [], []);

    public string Name => "PE Try Build CF Graph";

    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var dump = new PeDumpManager(filePath);
        var importDump = new PeImportsManager(dump.ImageDetails, filePath);
        var exportDump = new PeExportsManager(dump.ImageDetails, filePath);
        var relocDump = new PeBaseRelocationManager(dump.ImageDetails, filePath);

        importDump.Dump();

        var decoder = new PeDecoderService(filePath, dump, importDump, exportDump, relocDump);

        var analysed = decoder.GetAnalysedIrArray();

        // Pull label map and function seeds AFTER analysis
        var labels = decoder.GetLabelMapByVa();
        var seeds  = decoder.GetFunctionSeeds();

        // Group into per-section slices for FlowGraphBuilder
        var slices = analysed
            .GroupBy(a => a.VirtualAddress - (ulong)a.Instr.Offset)   // SectionVa = Va - Offset
            .Select(g => new FunctionSlice
            {
                SectionVa = g.Key,
                Instructions = g.OrderBy(a => a.VirtualAddress).Select(a => a.Instr).ToList(),
            })
            .ToList();

        // VA -> preprocessed instruction text where operands already substituted
        var textByVa = analysed.ToDictionary(
            a => a.VirtualAddress,
            a =>
            {
                var ops = string.Join(", ",
                    a.Operands.Select(o => o.Text).Where(t => t.Length > 0));
                return ops.Length > 0 ? $"{a.Instr.Mnemonic} {ops}" : a.Instr.Mnemonic;
            });

        Graph = FlowGraphBuilder.Build(new FlowGraphOptions
        {
            ImageBase = dump.ImageDetails.ImageBase,
            ImageEnd  = dump.ImageDetails.ImageBase + dump.ImageDetails.SizeOfImage,
            Slices    = slices,
            FunctionSeeds = seeds,
            Names         = labels,
            Imports       = decoder.GetIatMap(),
            ResolveIndirectTarget = t => t is ManagedMemoryTarget m
                ? TryParseVa(m.Memory.RawText)
                : null,
            Architecture  = decoder._targetArchitecture,
            FormatInstruction = (va, instr) =>
                textByVa.TryGetValue(va, out var text) ? text : null,
        });
    });
    
    private static ulong? TryParseVa(string memText)
    {
        if (string.IsNullOrEmpty(memText)) return null;
        var idx = memText.LastIndexOf("0x", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        var start = idx + 2;
        var end = start;
        while (end < memText.Length && Uri.IsHexDigit(memText[end])) end++;
        if (end == start) return null;

        return ulong.TryParse(memText[start..end],
            System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;
    }
}