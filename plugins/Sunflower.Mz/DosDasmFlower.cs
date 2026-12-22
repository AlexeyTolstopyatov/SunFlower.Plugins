// CoffeeLake (C) 2026-*
// 
// The DosDasmFlower.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using Sunflower.Abstractions;
using Sunflower.Dasm;
using Sunflower.Mz.Services;

namespace Sunflower.Mz;

[Flower(FlowerTarget.Code, "asm")]
[FlowerVersionContract(5,0,0)]
public class DosDasmFlower : IFlower
{
    [Seed] 
    public string[] Result = [];
    
    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        var decoderFactory = new DecoderFactory(IsaType.I286);
        Result = decoderFactory.Decode(filePath);
    });

    public string Name => "MZ/COM Try Disassemble MS-DOS Image";
}