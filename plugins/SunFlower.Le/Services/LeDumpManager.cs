using Sunflower.Le.Headers;
using Sunflower.Le.Headers.Le;
using Sunflower.Le.Models;
using Entry = Sunflower.Le.Headers.Entry;
using EntryBundle = Sunflower.Le.Headers.EntryBundle;
using ObjectPage = Sunflower.Le.Models.Le.ObjectPage;

namespace Sunflower.Le.Services;

public class LeDumpManager : UnsafeManager
{
    public MzHeader MzHeader { get; }
    public LeHeader LeHeader { get; }
    public ExportRecord[] ResidentNames { get; }
    public ExportRecord[] NonResidentNames { get; }
    public EntryBundle[] EntryBundles { get; }
    public FileObject[] Objects { get; }
    public ObjectPage[] Pages { get; }
    public FixupRecord[] FixupRecords { get; }
    public FixupPageRecord[] FixupPageOffsets { get; }
    public Resource[] Resources { get; }
    public ImportRecord[] ImportRecords { get; }
    public readonly ObjectPageOffsetPair[] ObjectsOffsets;
    public VxdHeader VxdHeader { get; set; }
    public VxdDescriptionBlock VxdDescriptionBlock { get; set; }
    public VxdResources VxdResources { get; set; }
    public int VxdDescriptorBlockBundleIndex { get; private set; }
    public int VxdDescriptorBlockEntryIndex { get; private set;}
    public bool IsDriver { get; private set; }
    private readonly uint _offset;

    private uint Offset(uint addr) => _offset + addr;
    
    public LeDumpManager(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var reader = new BinaryReader(stream);
        // LE programs are follow by old standard: unprotected executable code (MZ program)
        // follows first. Fully protected-mode executables will be later (since OS/2 3+) in LX programs
        MzHeader = Fill<MzHeader>(reader);
        if (MzHeader.e_sign is not 0x5a4d and 0x4d5a)
            throw new NotSupportedException("Doesn't have MZ magic");
        
        _offset = MzHeader.e_lfanew;
        stream.Position = MzHeader.e_lfanew;
        
        LeHeader = Fill<LeHeader>(reader);
        // LX executables are incompatible with next definitions. Split them. 
        if (LeHeader.e32_magic != 0x454c && LeHeader.e32_magic != 0x4c45)
            throw new NotSupportedException("Doesn't have 'LE' magic");
        // I'm not done for variuos architectures. Supported only LE byte/word ordering 
        if (LeHeader.e32_worder != 0 || LeHeader.e32_border != 0)
            throw new NotSupportedException($"The W={LeHeader.e32_worder:X2}|B={LeHeader.e32_border} ordering rules are unsupported!");
        
        var namesTables = new NamesTablesManager(reader, Offset(LeHeader.e32_restab), LeHeader.e32_nrestab);
        var importNames = new ImportNamesManager(reader, Offset(LeHeader.e32_impmod), LeHeader.e32_impmodcnt);
        var entryTable = new EntryTableManager(reader, Offset(LeHeader.e32_enttab), namesTables.ResidentNames, namesTables.NonResidentNames, importNames.ImportingModules, Offset(LeHeader.e32_impproc));
        var objectTable = new LeObjectsManager(reader, Offset(LeHeader.e32_objtab), LeHeader.e32_objcnt);
        var pagesTable = new LePagesManager(reader, Offset(LeHeader.e32_objmap), LeHeader.e32_mpages);
        
        var fixupPageOffsets = new FixupPagesManager(reader, Offset(LeHeader.e32_fpagetab), LeHeader.e32_mpages).GetFixupPageOffsets();
        var fixupRecords = new FixupRecordsManager().ReadFixupRecordsTable(reader, Offset(LeHeader.e32_frectab), fixupPageOffsets);
        
        var pageFileOffsets = pagesTable.Pages
            .Select(p => (long)(LeHeader.e32_datapage + (p.Page.LongPageIndex - 1) * LeHeader.e32_pagesize))
            .ToList();
        
        Objects = [..objectTable.Objects];
        Pages = [..pagesTable.Pages];

        var expandedFixupRecords = FixupChainExpander.Expand(fixupRecords, reader, pageFileOffsets);
        var imports = new ImportsByFixupsManager().GetImportsByFixups(reader, expandedFixupRecords, [..importNames.ImportingModules], Offset(LeHeader.e32_impproc));
        var resourceManager =
            new ResourceManager(reader, Offset(LeHeader.e32_rsrctab), LeHeader.e32_rsrccnt, GetPhysicalOffset);
        NonResidentNames = [..namesTables.NonResidentNames];
        ResidentNames = [..namesTables.ResidentNames];
        EntryBundles = [..entryTable.EntryBundles];
        FixupPageOffsets = [..fixupPageOffsets];
        
        FixupRecords = [..expandedFixupRecords];
        ImportRecords = [..imports];
        // Load all memory pages offsets
        ObjectsOffsets = GetObjectsOffsets();
        Resources = resourceManager.Resources;
        
        // after all I need Driver information
        if (LeHeader.e32_winresoff == 0)
        {
            IsDriver = false;
            reader.Close();
            return;
        }

        IsDriver = true;
        CollectVirtualDriverMetadata(reader);
        
        reader.Close();
    }
    
    // EntryBundles represents complex structure where bundles are not indexed.
    private Entry? DescriptionBlockEntryOrNull()
    {
        // Index of an entry point (1-based). By this index I'm going 
        // to compute <Entry>. Also, I'm sure about that, given Resource->Ordinal field
        // are not refers to the unused entry. (for else, we can't define public API for a driver)
        var ordinal = 0;
        // Iterate all entries here, I want to find Resource->Ordinal and ordinal match.
        for (var i = 0; i < EntryBundles.Length; i++)
        {
            var bundle = EntryBundles[i];

            VxdDescriptorBlockBundleIndex = i;

            foreach (var entry in bundle.Entries)
            {
                if (++ordinal == VxdResources.Ordinal)
                {
                    return entry;
                }
            }
        }

        return null;
    }
    /// <summary>
    /// The most suffering procedure ever made 
    /// </summary>
    /// <param name="reader"></param>
    /// <exception cref="Exception"></exception>
    private void CollectVirtualDriverMetadata(BinaryReader reader)
    {
        // ReDim main structure by LE program header. I'm going to isolate this data
        // and try to extract next Windows Driver embeddings
        VxdHeader = new VxdHeader
        {
            e32_major_ddk = LeHeader.Dev386_DDK_Version_1,
            e32_minor_ddk = LeHeader.Dev386_DDK_Version_2,
            e32_devid = LeHeader.Dev386_Device_ID,
            e32_winresoff = LeHeader.e32_winresoff,
            e32_winreslen = LeHeader.e32_winreslen
        };
        // Read the first bytes of compiled resource (*.res) offset.
        // It will be needed for me, because I don't know what entry point are represents
        // public driver API. No manuals and articles in the Internet, where I've found it.
        // That's why I've decided to follow this idea:
        reader.BaseStream.Position = LeHeader.e32_winresoff;
        VxdResources = Fill<VxdResources>(reader);
        // Remember of it, because GetPhysicalOffset requires explicit
        // object# for given entry point
        ushort objectNumber = 0;
        // Now we get the Ordinal of "procedure" (hehe, I meant description block metadata)
        // And I'm going to accept challenge - find the address of DDB block by given ordinal
        long ExtractEntryOffset(Entry entry)
        {
            // Despite the fact that entry point might be in various typed bundle
            // I'm expecting once thing. Those virtual/file address. It depends on object number.
            // If object# = 0, address of entrypoint sets to global scope -> will be raw file pointer
            // Otherwise: I need to proceed virtual address by memory pages locations.
            // 
            // Applying ObjectsOffsets here, I'm going to return raw file pointer from the inside  
            var offset = entry.Type switch
            {
                EntryBundleType._16Bit => ((Entry16Bit)entry).Offset,
                EntryBundleType._32Bit => ((Entry32Bit)entry).Offset,
                EntryBundleType._286CallGate => ((Entry286CallGate)entry).Offset,
                EntryBundleType.Forwarder => ((EntryForwarder)entry).OffsetOrOrdinal, // f___ing unbelievable thing
                _ => throw new Exception($"Given entry type is {entry.Type}")
            };
            
            return objectNumber == 0 
                ? offset 
                : GetPhysicalOffset(objectNumber, offset);
        }
        // Now I've done. Object number is updated. Entry extracted or null.
        // Last action what we need -> apply it
        var ddbEntry = DescriptionBlockEntryOrNull();
        
        if (ddbEntry is null)
        {
            // Last chance to dance. If we're lookin at the .386 virtual driver
            // the Windows resource block is missing.
            // Then we don't know any information about device block location. But...
            // If we know the VxD header exists -> DDB exists too.
            //
            // By default, we see the @1 entry point => look the first bundle and first item in the bundle  
            ddbEntry = EntryBundles[0].Entries[0]; 
        }
        var offset = ExtractEntryOffset(ddbEntry);
        
        reader.BaseStream.Position = offset;
        VxdDescriptionBlock = Fill<VxdDescriptionBlock>(reader);
        VxdDescriptorBlockEntryIndex = ddbEntry.Ordinal - 1;
    }
    
    private ObjectPageOffsetPair[] GetObjectsOffsets()
    {
        // I've decided after hundred years of suffering by various archived docs
        // page_offset := e32_datapage + (page# - 1) * e32_pagesize
        var pages = Pages.Select(x => x.Page).ToArray();
        var firstPageOffset = LeHeader.e32_datapage;
        var pageSize = LeHeader.e32_pagesize;

        return [..pages.Select(page => new ObjectPageOffsetPair(page.LongPageIndex, firstPageOffset + (page.LongPageIndex - 1) * pageSize))];
    }

    internal long GetPhysicalOffset(ushort objectIndex, long rva)
    {
        if (objectIndex < 1 || objectIndex > Objects.Length)
        {
            Console.WriteLine($"object#{objectIndex}. Out of bounds ({Objects.Length})");
            return -1;
        }

        var obj = Objects[objectIndex - 1];
        var pageOffset = ObjectsOffsets[obj.PageMapIndex - 1].Offset;
        
        return pageOffset + rva;
    }
}