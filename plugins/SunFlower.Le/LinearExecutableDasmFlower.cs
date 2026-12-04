// CoffeeLake (C) 2026-*
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using SunFlower.Abstractions;
using SunFlower.Le.Services;

namespace SunFlower.Le;

[Flower(FlowerTarget.Code, "x86")]
[FlowerVersionContract(5, 0, 0)]
public class LinearExecutableDasmFlower : IFlower
{
    [Seed] 
    public string[] Result { get; private set; } = [];
    
    public async Task CreateAsync(string filePath)
    {
        await Task.Run(() =>
        {
            var dumpManager = new LeDumpManager(filePath);
            
            var disassembler = DecoderServiceFactory.Create(filePath, dumpManager);

            Result = disassembler.Disassemble();
        });
    }
    
    public string Name => "LE Try Disassemble MS OS/2 Image";
}