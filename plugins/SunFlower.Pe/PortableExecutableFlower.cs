//
// CoffeeLake (C) 2026-*
// 
// The PortableExecutableFlower.cs represents pure PE32/+ dumping plugin
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com
//
using Sunflower.Abstractions;
using Sunflower.Pe.Headers;
using Sunflower.Pe.Models;
using Sunflower.Pe.Services;
using Directory = Sunflower.Pe.Models.Directory;

namespace Sunflower.Pe;

[Flower(FlowerTarget.Data, "md")]
[FlowerVersionContract(5, 0, 0)]
public class PortableExecutableFlower : IFlower
{
    private PeDumpManager? _manager;
    
    [Seed(
        name: "Portable Executable Header",
        description: "COFF header or file header is a mandatory structure in all `PE` modules\r\n" +
                     "The File Header is a structure that holds some information about the PE file."
    )]
    public PeFileHeader FileHeader { get; set; }
    
    [Seed(
        name: "Portable Executable Optional Header",
        description: "The Optional Header is the most important header of the NT headers, \r\n" +
                     "the PE loader looks for specific information provided by that header to be able " +
                     "to load and run the executable.\r\n" +
                     "It’s called the optional header because some file types like object files don’t have it, \r\n" +
                     "however this header is essential for image files."
    )]
    public PeOptionalHeader OptionalHeader { get; set; }

    [Seed(
        name: "Data Directory Table",
        description: "Data Directories are the pieces of data located somewhere in any section of the PE."
    )] 
    public Directory[] Directories { get; set; } = [];
    
    [Seed(
        name: "Section Table",
        description: "Sections are the containers of the actual data of the executable file,\r\n " +
                     "they occupy the rest of the PE file after the headers, " +
                     "precisely after the section headers."
    )]
    public PeSection[] Sections { get; set; } = [];

    [Seed(
        name: "ImageDetails Anomalies",
        description: "Structural inconsistencies detected while parsing (raw data beyond the file,\r\n" +
                     "overlapping sections, entry point outside any section, undersized headers).\r\n" +
                     "An empty list means the image looks canonical."
    )]
    public string[] Anomalies { get; set; } = [];

    [Seed(
        name: "Rich Header",
        description: "The Rich header is written by the Microsoft linker between the DOS stub and the PE\r\n" +
                     "signature. It records every compiler/linker tool version used to build the image,\r\n" +
                     "XOR-encoded with a key that doubles as a checksum of the DOS header.\r\n" +
                     "Absent in MinGW, Borland and pure .NET (Roslyn) images - which is itself a fingerprint."
    )]
    public RichHeaderModel RichHeader { get; set; } = new();

    [Seed(
        name: "Toolkit Table",
        description: "Iterated tooklit records from Rich header table of given program"
    )]
    public RichToolkitCollection ToolkitTable { get; set; } = [];

    [Seed(
        name: "Export Directory",
        description: "The export symbol information begins with the export directory table,\r\n " +
                     "which describes the remainder of the export symbol information.\r\n " +
                     "The export directory table contains address information that is used\r\n " +
                     "to resolve imports to the entry points within this image."
    )]
    public PeImageExportDirectory ExportDirectory { get; set; }
    
    [Seed(
        name: "Exports",
        description: "Module entry points"
    )]
    public ExportFunction[] Exports { get; set; } = [];
    
    [Seed(
        name: "Static Imports",
        description: "The import directory table contains address information\r\n" +
                     "that is used to resolve fixup references to the entry points within a DLL image. \r\n" +
                     "The import directory table consists of an array of import directory entries, " +
                     "one entry for each DLL to which the image refers.\r\n" +
                     "The last directory entry is empty, which indicates the end of the directory table.\r\n"
    )]
    public ImportFunction[] Imports { get; set; } = [];

    [Seed]
    public SeedNode DelayImports { get; set; } = Seed.Text("Not present.");

    [Seed]
    public SeedNode BoundImports { get; set; } = Seed.Text("Not present.");

    [Seed(
        name: "TLS Directory",
        description: "Thread Local Storage (data directory #9). Its fields are Virtual Addresses,\r\n" +
                     "not RVAs. The callback array is the important part for a disassembler: those\r\n" +
                     "callbacks run BEFORE the entry point, so they are additional code entry points."
    )]
    public TlsDirectoryModel TlsDirectory { get; set; } = new();
    
    public Task CreateAsync(string filePath) => Task.Run(() =>
    {
        // TODO: reminder of data directories + resources
        // TODO: Managed CLR executables
        // TODO: Golang executables
        _manager = new(filePath);
        
        PeExportsManager exportsManager = new(_manager.ImageDetails, filePath);
        PeImportsManager importsManager = new(_manager.ImageDetails, filePath);
        PeDelayImportsManager delayImportsManager = new(_manager.ImageDetails, filePath);
        PeBoundImportsManager boundImportsManager = new(_manager.ImageDetails, filePath);
        PeTlsManager tlsManager = new(_manager.ImageDetails, filePath);

        exportsManager.Dump();
        importsManager.Dump();
        delayImportsManager.Dump();
        boundImportsManager.Dump();
        tlsManager.Dump();
        
        FileHeader = _manager.FileHeader;
        OptionalHeader = _manager.OptionalHeader;
        Directories = _manager.Directories;
        Sections = _manager.PeSections;
        Anomalies = [.._manager.Anomalies];
        RichHeader = _manager.RichHeader;
        ToolkitTable = [.._manager.RichHeader.Items];
        ExportDirectory = exportsManager.ExportTable.ExportDirectory;
        Exports = exportsManager.ExportTable.Functions.ToArray();
        Imports = importsManager.ImportNameTable.Modules
            .SelectMany(x => x.Functions)
            .ToArray();

        if (delayImportsManager.DelayImportTable.Modules.Count > 0)
        {
            var di = delayImportsManager.DelayImportTable.Modules.Select(GetDelayImportDescriptors).ToArray();
            DelayImports = Seed.Section("Delayed Imports", [
                Seed.Text(
                    "Delay-loaded imports (data directory 13). These DLLs are not resolved at\r\n" +
                    "process start: the image reaches them through a helper on first use, so they\r\n" +
                    "are an extra set of call targets for a disassembler. A non-zero descriptor\r\n" +
                    "time stamp means the ImportAddressTable was bound ahead of time."
                ),
                ..di
            ]);
        }

        if (boundImportsManager.BoundImportTable.Modules.Count > 0)
        {
            var bi = boundImportsManager.BoundImportTable.Modules.Select(GetBoundImportDescriptors).ToArray();
            BoundImports = Seed.Section("Bound Imports", [
                Seed.Text(
                    "Bound imports (data directory #11). The list of DLLs this image was linked\r\n" +
                    "against with a recorded time/date stamp: the loader may skip rewriting the ImportAddressTable\r\n" +
                    "when the on-disk library still matches. It makes the expected dependency\r\n" +
                    "versions explicit and exposes transitive forwarder references."
                ),
                ..bi
            ]);
        }
        
        TlsDirectory = tlsManager.TlsDirectory;
    });

    private static SeedNode GetBoundImportDescriptors(BoundImportModule bim) =>
        Seed.Section($"{bim.Name} | Bound Import", [
            SeedNode.NewDataTable(FlowerReflection.DictionaryDataTable(bim)),
            SeedNode.NewDataTable(FlowerReflection.ListToDataTable(bim.Forwarders))
        ]);

    private static SeedNode GetDelayImportDescriptors(DelayImportModule dim) =>
        Seed.Section($"{dim.Name} | Delay Import", [
            SeedNode.NewDataTable(FlowerReflection.DictionaryDataTable(dim)),
            SeedNode.NewDataTable(FlowerReflection.ListToDataTable(dim.Functions))
        ]);
    
    [FlowerConvert("VA -> RVA", Description = "Portable Executable: virtual address to relative virtual address (RVA = VA - ImageBase)")]
    public Task<ulong> VaToRva([FlowerInput] ulong va) =>
        Task.FromResult(va - _manager!.ImageDetails.ImageBase64);

    [FlowerConvert("RVA -> VA", Description = "Portable Executable: relative virtual address to virtual address (VA = RVA + ImageBase)")]
    public Task<ulong> RvaToVa([FlowerInput] ulong rva) =>
        Task.FromResult(rva + _manager!.ImageDetails.ImageBase64);

    [FlowerConvert("RVA -> File Offset", Description = "Portable Executable: relative virtual address to raw file offset")]
    public Task<long> RvaToFileOffset([FlowerInput] ulong rva) =>
        Task.FromResult(RvaToOffset(rva));

    [FlowerConvert("File Offset -> RVA", Description = "Portable Executable: raw file offset to relative virtual address")]
    public Task<ulong> FileOffsetToRva([FlowerInput] ulong fileOffset) =>
        Task.FromResult(OffsetToRva(fileOffset));

    [FlowerConvert("VA -> File Offset", Description = "Portable Executable: virtual address to raw file offset")]
    public Task<long> VaToFileOffset([FlowerInput] ulong va) =>
        Task.FromResult(RvaToOffset(va - _manager!.ImageDetails.ImageBase64));

    [FlowerConvert("File Offset -> VA", Description = "Portable Executable: raw file offset to virtual address")]
    public Task<ulong> FileOffsetToVa([FlowerInput] ulong fileOffset) =>
        Task.FromResult(OffsetToRva(fileOffset) + _manager!.ImageDetails.ImageBase64);

    private long RvaToOffset(ulong rva)
    {
        foreach (var s in _manager!.PeSections)
        {
            var span = Math.Max(s.VirtualSize, s.SizeOfRawData);
            if (rva >= s.VirtualAddress && rva < s.VirtualAddress + span)
            {
                var delta = rva - s.VirtualAddress;
                if (delta >= s.SizeOfRawData)
                    return -1; // virtual-only padding (.bss has no on-disk bytes)
                return (long)(s.PointerToRawData + delta);
            }
        }
        return (long)rva; // headers map 1:1
    }

    private ulong OffsetToRva(ulong fileOffset)
    {
        foreach (var s in _manager!.PeSections)
        {
            if (fileOffset >= s.PointerToRawData && fileOffset < s.PointerToRawData + s.SizeOfRawData)
                return s.VirtualAddress + (fileOffset - s.PointerToRawData);
        }
        return fileOffset; // headers map 1:1
    }


    public string Name => "PE Generate MDBook";
}