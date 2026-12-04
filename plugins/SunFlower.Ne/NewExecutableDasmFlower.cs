// CoffeeLake (C) 2026-*
// 
// The NewExecutableDasmFlower.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using SunFlower.Abstractions;
using SunFlower.Ne.Services;

namespace SunFlower.Ne;

[Flower(FlowerTarget.Code, "x86")]
[FlowerVersionContract(5, 0, 0)]
public class NewExecutableDasmFlower : IFlower
{
    [Seed] 
    public string[] ProgramText { get; private set; } = [];

    // [Static] // <-- Allocate AppContext image memory to hold for the next "Graph: Build from binary source" command?
    // [Seed("Program Text from {fctx}")]
    // public ManagedInstructionDescriptor[] ProgramDescriptors = [];
    
    public Task CreateAsync(string filePath)
    {
        var dump = new NeDumpManager(filePath);
        var decoder = new NeDecoderService(filePath, dump, dump.TargetCpu);

        ProgramText = decoder.Decode();

        return Task.CompletedTask;
    }

    public string Name => "Decode New Executable Image (x86 only)";
}