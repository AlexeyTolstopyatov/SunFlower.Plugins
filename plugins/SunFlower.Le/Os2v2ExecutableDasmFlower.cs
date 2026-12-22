// CoffeeLake (C) 2026-*
// 
// The Os2v2ExecutableDasmFlower.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using Sunflower.Abstractions;
using Sunflower.Le.Services;

namespace Sunflower.Le;

[Flower(FlowerTarget.Code, "asm")]
[FlowerVersionContract(5, 0, 0)]
public class Os2v2ExecutableDasmFlower : IFlower
{
    [Seed] // < emty constructor
    public string[] PseudoCode { get; private set; } = [];

    public Task CreateAsync(string filePath)
    {
        var dumpManager = new LxDumpManager(filePath);
        var disassembler = DecoderServiceFactory.Create(filePath, dumpManager);
        
        PseudoCode = disassembler.Disassemble();
        
        return Task.CompletedTask;
    }

    public string Name => "LX Try Disassemble IBM OS/2 Image";
}