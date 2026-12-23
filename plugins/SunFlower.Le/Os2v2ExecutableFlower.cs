// CoffeeLake (C) 2026-*
// 
// The Os2v2ExecutableFlower.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using Sunflower.Abstractions;
using Sunflower.Le.Headers;
using Sunflower.Le.Services;

//
// CoffeeLake (C) 2026-*
// 
// This flower extracts all Linear executable layout and presents it
// in data types/structures. Supports
//      - LE header
//      - Objects
//      - Module Pages
//      - Entry table
//      - Non/Resident names
//      - Fixup pages
//      - Fixup records
//      - Import fixup symbols
// Not supports an extraction of resources from resource objects!
// Uses to correctly disassembly a program module image
//
// The LinearExecutableFlower.cs demonstrates a Sunflower 5 plugins API which makes  
// a focus on the subject details, not sunflower data types and internal loader processes  
// 
// It might be the same with WPF manifest files which declares basics of Windowed application
// (.NET assembly) to embed them into Win32 resources but seemed to be more comfortable
// than IFlowerSeed API.
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com
//
using Sunflower.Le.Headers.Lx;
using Sunflower.Le.Models;
using Entry = Sunflower.Le.Models.Entry;
using Object = Sunflower.Le.Headers.Lx.Object;

namespace Sunflower.Le;

[Flower(FlowerTarget.Data, "md")]
[FlowerVersionContract(5, 0, 0)]
public class Os2v2ExecutableFlower : IFlower
{
    private LxDumpManager? _manager;
    
    [Seed(
        name: "Linear Executable Header",
        description: "Linear Executable is an executable file format in the EXE family. " +
                     "It was used by 32-bit OS/2, by some DOS extenders, " +
                     "This format is exactly IBM modified solution and a successor to `LE` " +
                     "(i.e. Microsoft of version Linear Executable)"
    )]
    public LxHeader Header { get; private set; }

    [Seed(
        name: "Objects",
        description:  "Objects defines a sections of code and data, what require to be placed" +
                      "in specific memory allocation while module is loading."
    )]
    public Object[] Objects { get; private set; } = [];

    [Seed(
        name: "Pages",
        description: "The Object page table provides information about a logical \n " +
                     "page in an object. A logical page may be an enumerated \n " +
                     "page, a pseudo page or an iterated page. "
    )]
    public ObjectPage[] Pages { get; private set; } = [];

    [Seed]
    public SeedNode EntryTable { get; private set; } = Seed.Text("Not presented\n");

    [Seed(
        name: "Non-Resident Names",
        description: "Non-resident  names are not kept in memory \r\n" +
                     "and are read from the EXE file when a dynamic link reference\r\n" +
                     "is made. Exported entry point names that are infrequently\r\n" +
                     "dynamicaly linked to by name or are commonly referenced\r\n" +
                     "by ordinal number should be placed in the \n non-resident name table.\r\n" +
                     "The trade off made for references by name is performance vs memory usage.\r\n\r\n"
    )]
    public ExportRecord[] NonResidentNames { get; private set; } = [];

    [Seed(
        name: "Resident Names",
        description: "The resident name table is kept resident in system memory \r\n" +
                     "while the module is loaded. It is intended to contain  the \r\n " +
                     "exported entry point names that are frequently dynamicaly \r\n " +
                     "linked to by name."
    )]
    public ExportRecord[] ResidentNames { get; private set; } = [];

    [Seed(
        name: "Runtime Imports",
        description: "Resolved symbols from relocation records which are tells operating system \n" +
                     "to load extern code from another module during this module run-time"
    )]
    public ImportRecord[] ImportNames { get; private set; } = [];

    [Seed(
        name: "Resource Table",
        description: "The resource table is an array of resource table entries. \n" +
                     "Each resource table entry contains a \n`type ID` and `name ID`. \n" +
                     "These entries are used to locate resource objects contained in the \n" +
                     "Object table. The number of entries in the resource table is defined by the Resource Table \n" +
                     "Count located in the linear EXE header. More than one resource may be contained within a \n" +
                     "single object. Resource table entries are in a sorted order, (ascending, by Resource Name \n" +
                     "ID within the Resource Type ID). This allows the `DosGetResource` API function to use a \n" +
                     "binary search when looking up a resource in a 32-bit module instead of the linear search \n" +
                     "being used in the current 16-bit module.\n")] 
    public Resource[] Resources { get; private set; } = [];
    
    public async Task CreateAsync(string filePath)
    {
        await Task.Run(async () =>
        {
            _manager = new(filePath);
            Header = _manager.LxHeader;
            Pages = _manager.Pages;
            Objects = _manager.Objects
                .Select(x => new Object(x))
                .ToArray();
            
            var bundles = new List<SeedNode>();
            bundles.Add(SeedNode.NewText(
                "Entry table is a huge structure divided by entry point bundles"
            ));
            for (var i = 0; i < _manager.EntryBundles.Length; ++i)
            {
                bundles.Add(await CollectEntryBundleNode(_manager.EntryBundles[i], i + 1));
            }

            EntryTable = Seed.Section("Entry Point Table", bundles);

            Resources = _manager.Resources;
            ResidentNames = _manager.ResidentNames;
            NonResidentNames = _manager.NonResidentNames;
            ImportNames = _manager.ImportRecords;
        });
    }

    [FlowerConvert(
        "Module Ptr -> File Offset",
        "Convert module far pointer based on registered module memory pages into raw file offset"
    )]
    public Task<long> ObjectOffsetToFileOffset(
        [FlowerInput] ushort objectNumber,
        [FlowerInput] long offset
    ) => Task.FromResult(_manager?.GetPhysicalOffset(objectNumber, offset) ?? 0);

    /// <summary>
    /// Compiles given entry bundle 
    /// </summary>
    /// <returns></returns>
    private static Task<SeedNode> CollectEntryBundleNode(EntryBundle bundle, int bundleOrdinal)
    {
        // Entry bundle section describes an entry bundle depending on registered type
        var description = bundle.Type switch
        {
            EntryBundleType._16Bit => SeedNode.NewText(
                "This bundle represents a collection of procedures or plain structures\n" +
                "which are located in 16-bit object.\n"
            ),
            EntryBundleType._32Bit => SeedNode.NewText(
                "This bundle represents a collection of procedures or data types\n" +
                "which are located in 32-bit object.\n"
            ),
            EntryBundleType._286CallGate => SeedNode.NewText(
                "This bundle represents a collection of procedures or data which have\n" +
                "higher I/O privileges and will be executed under x86 protection ring 2.\n"
            ),
            EntryBundleType.Forwarder => SeedNode.NewText(
                "This bundle presents a records about next program module redirects.\n " +
                "Those entry points aren't located in objects.\n"
            ),
            EntryBundleType.Unused => SeedNode.NewText(
                "No entry points here."
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(bundle))
        };
        
        var bundlePart = SeedNode.NewDataTable(FlowerReflection.DictionaryDataTable(bundle));
        var dataTable = bundle.Type switch
        {
            EntryBundleType._16Bit => FlowerReflection.ListToDataTable(bundle.Entries.Cast<Entry16Bit>()),
            EntryBundleType._32Bit => FlowerReflection.ListToDataTable(bundle.Entries.Cast<Entry32Bit>()),
            EntryBundleType._286CallGate => FlowerReflection.ListToDataTable(bundle.Entries.Cast<Entry286CallGate>()),
            EntryBundleType.Forwarder => FlowerReflection.ListToDataTable(bundle.Entries.Cast<EntryForwarder>()),
            EntryBundleType.Unused => FlowerReflection.ListToDataTable(Array.Empty<Entry>()),
            _ => throw new ArgumentOutOfRangeException(nameof(bundle))
        };
        
        var entPart = SeedNode.NewDataTable(dataTable);
        var node = Seed.Section($"Entry Bundle #{bundleOrdinal}", bundle.Type == EntryBundleType.Unused 
            ? [bundlePart, description] 
            : [bundlePart, description, entPart] );
        
        return Task.FromResult(node);
    }
    public string Name => "LX Generate MDBook";
}