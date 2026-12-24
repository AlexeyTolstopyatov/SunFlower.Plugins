using Sunflower.Le.Headers;
using Sunflower.Le.Headers.Lx;
using Sunflower.Le.Models;
using EntryBundle = Sunflower.Le.Headers.EntryBundle;

namespace Sunflower.Le.Services;

public class LxDumpManager : UnsafeManager
{
    public MzHeader MzHeader { get; }
    public LxHeader LxHeader { get; }
    public ExportRecord[] ResidentNames { get; }
    public ExportRecord[] NonResidentNames { get; }
    public EntryBundle[] EntryBundles { get; }
    public FileObject[] Objects { get; }
    public ObjectPage[] Pages { get; }
    public FixupRecord[] FixupRecords { get; }
    public FixupPageRecord[] FixupPageOffsets { get; }
    public ImportRecord[] ImportRecords { get; }
    public Resource[] Resources { get; }
    
    private readonly uint _offset;

    private uint Offset(uint addr) => _offset + addr;
    
    public LxDumpManager(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var reader = new BinaryReader(stream);

        MzHeader = Fill<MzHeader>(reader);
        if (MzHeader.e_sign is not 0x5a4d and 0x4d5a)
            throw new NotSupportedException("Doesn't have MZ magic");

        _offset = MzHeader.e_lfanew;
        stream.Position = MzHeader.e_lfanew;
        LxHeader = Fill<LxHeader>(reader);
        
        if (LxHeader.e32_magic != 0x584c && LxHeader.e32_magic != 0x4c58)
            throw new NotSupportedException("Doesn't have 'LX' magic");
        
        var namesTables = new NamesTablesManager(reader, Offset(LxHeader.e32_restab), LxHeader.e32_nrestab);
        var importNames = new ImportNamesManager(reader, Offset(LxHeader.e32_impmod), LxHeader.e32_impmodcnt);
        var entryTable = new EntryTableManager(reader, Offset(LxHeader.e32_enttab), namesTables.ResidentNames, namesTables.NonResidentNames, importNames.ImportingModules, Offset(LxHeader.e32_impproc));
        var objectTable = new LxObjectsManager(reader, Offset(LxHeader.e32_objtab), LxHeader.e32_objcnt);
        var pagesTable = new LxPagesManager(reader, Offset(LxHeader.e32_objmap), LxHeader.e32_mpages);
        var fixupPageOffsets = new FixupPagesManager(reader, Offset(LxHeader.e32_fpagetab), LxHeader.e32_mpages).GetFixupPageOffsets();
        var fixupRecords = new FixupRecordsManager().ReadFixupRecordsTable(reader, Offset(LxHeader.e32_frectab), fixupPageOffsets);
        
        var pageFileOffsets = pagesTable.Pages
            .Select(p => LxHeader.e32_datapage + ((long)p.PageOffset << (int)LxHeader.e32_pageshift))
            .ToList();

        var expandedFixupRecords = FixupChainExpander.Expand(
            fixupRecords, reader, pageFileOffsets);
        var imports = new ImportsByFixupsManager().GetImportsByFixups(reader, expandedFixupRecords, importNames.ImportingModules.ToArray(), Offset(LxHeader.e32_impproc));
        
        Objects = [..objectTable.Objects];
        Pages = [..pagesTable.Pages];
        
        var resourceManager = new ResourceManager(reader, Offset(LxHeader.e32_rsrctab), LxHeader.e32_rsrccnt,
            GetPhysicalOffset);
        
        NonResidentNames = [..namesTables.NonResidentNames];
        ResidentNames = [..namesTables.ResidentNames];
        EntryBundles = [..entryTable.EntryBundles];
        FixupPageOffsets = [..fixupPageOffsets];
        FixupRecords = [..expandedFixupRecords];
        ImportRecords = [..imports];
        Resources = resourceManager.Resources;
        
        reader.Close();
    }

    internal long GetPhysicalOffset(ushort objectNumber, long rva)
    {
        // file_offset = page_data_off + offset_in_page;
        // 0: Legal physical page (preload/demand). File offset = data_pages_offset + (PAGE_DATA_OFFSET << page_offset_shift).
        // 1: Iterated data page. File offset = object_iter_pages_offset + (PAGE_DATA_OFFSET << page_offset_shift).
        if (Pages.Length == 0 || Objects.Length == 0) 
            return 0;
        if (objectNumber == 0)
            return 0;
        
        var pageNumber = Objects[objectNumber - 1].PageMapIndex;
        var pageOffset = Pages[(int)pageNumber - 1].PageOffset;
        
        return LxHeader.e32_datapage + (pageOffset << (int)LxHeader.e32_pageshift) + rva;
    }
}