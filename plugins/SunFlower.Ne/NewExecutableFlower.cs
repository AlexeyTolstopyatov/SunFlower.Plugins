//
// CoffeeLake (C) 2026-*
// 
// The NewExecutableFlower.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com
//
using Sunflower.Abstractions;
using Sunflower.Ne.Headers;
using Sunflower.Ne.Models;
using Sunflower.Ne.Services;

namespace Sunflower.Ne;

[Flower(FlowerTarget.Data, ".md")]
[FlowerVersionContract(5, 0, 0)]
public class NewExecutableFlower : IFlower
{
    private NeDumpManager? _manager;
    
    [Seed(
        name: "New Executable Header",
        description: "The segmented New Executable is a deprecated module format\r\n" +
                     "which was used in 16-bit operating systems like \r\n" +
                     "Multitasking MS-DOS 4.0, Microsoft Windows 1.x, 2.x, 3.x, IBM OS/2 1.x" +
                     "was introduced in 1985."
    )]
    public NeHeader Header { get; private set; }
    [Seed(
        name: "Segment Table",
        description: "Segment table stores information about program\r\n" +
                     "code and data segments which will be loaded in memory\r\n"
    )]
    public SegmentModel[] Segments { get; private set; } = [];
    
    [Seed(
        name: "Entry Table",
        description: "This table contains bundles of entry-point definitions.\r\n" +
                     "Bundling is done to save space in the entry table.\r\n" +
                     "The entry table is accessed by an ordinal value.\r\n"
    )]
    public EntryTableModel[] Entries { get; private set; } = [];
   
    [Seed(
        name: "Resident Names",
        description: "The resident-name table follows the resource table, \r\n" +
                     "and contains this module's name string and resident exported procedure name strings. \r\n" +
                     "The first string in this table is this module's name."
    )]
    public Name[] ResidentNames { get; private set; } = [];
    [Seed(
        name: "Non Resident Names",
        description: "The nonresident-name table follows the entry table and contains a module description \r\n" +
                     "and nonresident exported procedure name strings. \r\n" +
                     "The first string in this table is a module description."
    )]
    public Name[] NonResidentNames { get; private set; } = [];
    [Seed(
        name: "Runtime Imports",
        description: "Records in this table are runtime import relocations which operating system" +
                     "needs to fix up while module is loading."
    )]
    public Import[] Imports { get; private set; } = [];
    
    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        _manager = new NeDumpManager(filePath);

        Header = _manager.NeHeader;
        Segments = _manager.Segments.ToArray();
        
        Entries = _manager.EntryBundles
            .SelectMany(x => x.EntryPoints)
            .Where(x => x.Type != "Unused")
            .ToArray();
        
        ResidentNames = _manager.ResidentNames.ToArray();
        NonResidentNames = _manager.NonResidentNames.ToArray();
        Imports = _manager.ImportModels
            .SelectMany(x => x.Value)
            .ToArray();
    });
    
    [FlowerConvert("Segment Far -> File Offset", "Convert NE segment pointers to file offsets")]
    public Task<long> SegmentPointerToFileOffset(
        [FlowerInput] ushort segmentNumber,
        [FlowerInput] long offset
    ) => Task.FromResult(_manager?.GetFileOffset(segmentNumber, offset) ?? 0);

    
    public string Name => "NE Generate MDBook";
}