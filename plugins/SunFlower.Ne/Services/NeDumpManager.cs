using Sunflower.Dasm;
using Sunflower.Ne.Headers;
using Sunflower.Ne.Models;

namespace Sunflower.Ne.Services;

public class NeDumpManager : UnsafeManager
{
    public string FilePath { get; set; } = "";
    public MzHeader MzHeader { get; set; }
    public NeHeader NeHeader { get; set; }
    /// <summary>
    /// Processed EntryBundles of NE image
    /// </summary>
    public List<NeEntryBundle> EntryBundles { get; set; } = [];
    /// <summary>
    /// Importing names and procedures model
    /// </summary>
    public Dictionary<string, List<Import>> ImportModels { get; set; } = [];
    /// <summary>
    /// Exporting procedure names with implicit set ordinal in ".def" project file
    /// </summary>
    public List<Name> NonResidentNames { get; set; } = [];
    /// <summary>
    /// Module references table
    /// </summary>
    public List<ushort> ModuleReferences { get; set; } = [];
    /// <summary>
    /// Processed per-segment records collection
    /// </summary>
    public List<SegmentModel> Segments { get; set; } = [];
    /// <summary>
    /// Exporting procedures without implicit ordinal in ".def" file declared
    /// </summary>
    public List<Name> ResidentNames { get; set; } = [];

    /// <summary>
    /// Segmented EXE header offset
    /// </summary>
    private uint _offset;
    /// <summary>
    /// Target Instruction Architecture Set for Win16 and 16-bit OS/2 executable image
    /// is Protected Intel 80286 by default. But some images may contain program text
    /// which uses 80386 instruction set. 
    /// </summary>
    public IsaType TargetCpu = IsaType.I286;

    /// <returns> Raw file address </returns>
    private uint Offset(uint address)
    {
        return _offset + address;
    }

    public NeDumpManager(string path)
    {
        Initialize(path);
    }

    private void Initialize(string path)
    {
        FilePath = path;
        FileStream stream = new(path, FileMode.Open, FileAccess.Read);
        BinaryReader reader = new(stream);

        MzHeader = Fill<MzHeader>(reader);

        if (MzHeader.e_sign != 0x5a4d && MzHeader.e_sign != 0x4d5a)
            throw new InvalidOperationException("Doesn't have DOS/2 signature");

        _offset = MzHeader.e_lfanew;
        stream.Position = _offset;

        NeHeader = Fill<NeHeader>(reader);

        if (NeHeader.NE_ID != 0x454e && NeHeader.NE_ID != 0x4e45)
            throw new InvalidOperationException("Doesn't have 'NE' signature");

        // Extract target CPU instruction set from the program flags bitmask
        // #define INSTRUC86 1<<4    //8086 instructions
        // #define INSTRU286 1<<5    //80286 instructions
        // #define INSTRU386 1<<6    //80386 instructions
        // #define INSTRUx87 1<<7    //80x87 (FPU) instructions (OS FPU fixups might be presented :D!!!!!)

        if ((NeHeader.NE_Flags & (1 << 4)) != 0)
            TargetCpu = IsaType.I286; // <-- Делаю ставку на то, что компиляторы любят обманывать. Лучше расширить ISA 
        
        
        var segments = new NeSegmentTableManager(reader,
            Offset(NeHeader.NE_SegmentsTable),
            NeHeader.NE_SegmentsCount,
            NeHeader.NE_Alignment);

        var exports = new NeNamesTablesManager(reader, new ExportOffsets(
            Offset(NeHeader.NE_ResidentNamesTable),
            NeHeader.NE_NonResidentNamesTable,
            NeHeader.NE_NonResidentNamesCount
        ));

        var imports = new NeImportNamesManager(reader, new ImportOffsets(
            Offset(NeHeader.NE_ImportModulesTable),
            Offset(NeHeader.NE_ModReferencesTable),
            NeHeader.NE_ModReferencesCount
        ),
        segments.SegmentModels);

        var entries = new NeEntryTableManager(reader,
            Offset(NeHeader.NE_EntryTable),
            NeHeader.NE_EntriesCount,
            exports.NonResidentNames,
            exports.ResidentNames);

        Segments = segments.SegmentModels;
        EntryBundles = entries.EntryBundles;
        ResidentNames = exports.ResidentNames;
        NonResidentNames = exports.NonResidentNames;
        ModuleReferences = imports.ModuleReferences;
        ImportModels = imports.ImportModels;

        reader.Close();
    }

    public long GetFileOffset(ushort segmentNumber, long offset)
    {
        if (segmentNumber < 1)
            return 0L;
        
        return Segments[segmentNumber].FileOffset * (1 << NeHeader.NE_Alignment) + offset;
    }
}