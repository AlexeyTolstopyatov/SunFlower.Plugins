// CoffeeLake (C) 2026-*
//
// Decodes PE (IA-32) code sections into an assembly listing.
// Mirrors Sunflower.Le.LinearExecutableDasmFlower but for the PE format.

using Sunflower.Abstractions;
using Sunflower.Pe.Services;

namespace Sunflower.Pe;

[Flower(FlowerTarget.Code, "asm")]
[FlowerVersionContract(5, 0, 0)]
public class PortableExecutableDasmFlower : IFlower
{
    [Seed]
    public string[] Result { get; private set; } = [];
    
    public async Task CreateAsync(
        [FlowerInput("src", "Full File Path")] string filePath,
        [FlowerInput("dbg", "Custom Debug Database Full Path")] string? dbgPath
    )
    {
        await Task.Run(() =>
        {
            var dump = new PeDumpManager(filePath);
            var imports = new PeImportsManager(dump.ImageDetails, filePath);
            var exports = new PeExportsManager(dump.ImageDetails, filePath);
            var relocs = new PeBaseRelocationManager(dump.ImageDetails, filePath);
            
            imports.Dump();
            exports.Dump();

            var decoder = new PeDecoderService(filePath, dump, imports, exports, relocs);
            Result = decoder.GetProgramText();
        });
    }

    public string Name => "PE Try Disassemble Program Image";
}
