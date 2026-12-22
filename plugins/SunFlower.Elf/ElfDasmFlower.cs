// CoffeeLake (C) 2026-*
//
//

using Sunflower.Abstractions;
using Sunflower.Elf.Services;

namespace Sunflower.Elf;

[Flower(FlowerTarget.Code, "asm")]
[FlowerVersionContract(5, 0, 0)]
public class ElfDasmFlower : IFlower
{
    [Seed]
    public string[] Result { get; private set; } = [];

    public async Task CreateAsync(string filePath)
    {
        await Task.Run(() =>
        {
            var dump = new ElfDumpManager(filePath);
            var decoder = new ElfDecoderService(filePath, dump);
            Result = decoder.Disassemble();
        });
    }

    public string Name => "ELF Try Disassemble Program Image";
}