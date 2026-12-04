// CoffeeLake (C) 2026-*
//
// ELF control-flow graph plugin: basic blocks grouped by procedure,
// with cross-procedure calls, GOT/PLT imports, and indirect jumps.

using Sunflower.Abstractions;
using SunFlower.Abstractions;
using Sunflower.Dasm;
using Sunflower.Graphix;
using SunFlower.Elf.Services;

namespace SunFlower.Elf;

[Flower(FlowerTarget.Graph, "fgr")]
[FlowerVersionContract(5, 0, 0)]
public class ElfControlFlowGraphFlower : IFlower
{
    [Seed(name: "Control Flow Graph",
          description: "Basic blocks grouped by procedure with resolved symbols, " +
                        "GOT/PLT imports, and indirect targets.")]
    public FlowerGraph Graph { get; private set; } =
        new(GraphType.InstructionBlock, [], [], []);
    
    public string Name => "ELF Control Flow Graph";

    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var dump = new ElfDumpManager(filePath);
        var decoder = new ElfDecoderService(filePath, dump);
        
        var analysed = decoder.GetAnalysedIrArray();
        if (analysed.Length == 0)
            return;

        var labels = decoder.GetLabelMapByVa();
        var seeds  = decoder.GetFunctionSeeds();
        var got    = decoder.GetGotMap();

        // Group by section VA (VirtualAddress - Offset = section.Address)
        var slices = analysed
            .GroupBy(a => a.VirtualAddress - (ulong)a.Instr.Offset)
            .Select(g => new FunctionSlice
            {
                SectionVa    = g.Key,
                Instructions = g.OrderBy(a => a.VirtualAddress).Select(a => a.Instr).ToList(),
            })
            .ToList();

        // Pre-formatted text for each instruction VA
        var textByVa = analysed.ToDictionary(
            a => a.VirtualAddress,
            a =>
            {
                var ops = string.Join(", ",
                    a.Operands.Select(o => o.Text).Where(t => t.Length > 0));
                return ops.Length > 0 ? $"{a.Instr.Mnemonic} {ops}" : a.Instr.Mnemonic;
            });

        var imageEnd = dump.Sections
            .Where(s => s.IsAllocated)
            .Select(s => s.Address + s.Size)
            .DefaultIfEmpty(0UL)
            .Max();

        Graph = FlowGraphBuilder.Build(new FlowGraphOptions
        {
            ImageBase = 0,
            ImageEnd  = imageEnd,
            Slices    = slices,
            FunctionSeeds = seeds,
            Names         = labels,
            Imports       = got,
            ResolveIndirectTarget = _ => null,
            Architecture  = decoder.TargetArchitecture,
            FormatInstruction = (va, _) =>
                textByVa.TryGetValue(va, out var text) ? text : null,
        });
    });
}