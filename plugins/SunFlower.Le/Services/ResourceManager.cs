// CoffeeLake (C) 2026-*
// 
// The ResourceManager.cs represents <what?>
// 
// @local_machine: atvlg
// @creator: atolstopyatov2017@vk.com

using Sunflower.Abstractions;
using Sunflower.Le.Headers;
using Sunflower.Le.Models;

namespace Sunflower.Le.Services;

public class ResourceManager : BinaryReaderExtension
{
    public Resource[] Resources { get; private set; }

    private readonly Dictionary<ResourceType, string> _descriptors = new()
    {
        { ResourceType.Pointer, "Mouse Pointer shape" },
        { ResourceType.Bitmap, "Raster picture" },
        { ResourceType.Menu, "PM Window Menu Template" },
        { ResourceType.Dialog, "PM Window Dialog Template" },
        { ResourceType.String, "String tables" },
        { ResourceType.FontDirectory, "" },
        { ResourceType.Font, "OS/2 Proportional font" },
        { ResourceType.AcceleratorTable, "Accelerator tables (`HACCEL`)" },
        { ResourceType.Data, "Binary data" },
        { ResourceType.Message, "Culture info. Might be stripped into `.MSG` file" },
        { ResourceType.DialogInclude, "Dialog Include file name" },
        { ResourceType.VKeys, "Key to VKey tables" },
        { ResourceType.Keys, "UGL Key Table" },
        { ResourceType.Chars, "Glyph to character table" },
        { ResourceType.DisplayInfo, "Screen display information" },
        { ResourceType.FuncKeyArea, "Function key area short form" },
        { ResourceType.LongFuncKeyArea, "Function key area long form" },
        { ResourceType.HelpTable, "Help table for Carry Manager" },
        { ResourceType.HelpSubTable, "" },
        { ResourceType.DbcsFontDriverDirectory, "DBCS uniq/font driver directory" },
        { ResourceType.DbcsFontDriver, "DBCS uniq/font driver" }
    };
    /// <summary>
    /// Accepts the initialized and set binary reader instance to compute all
    /// resource structure, table location, count of registered
    /// resource entries and function pointer to recompute file offsets 
    /// </summary>
    /// <param name="reader">initialized binary reader instance</param>
    /// <param name="offset">location of the table</param>
    /// <param name="count">count of registered resources</param>
    /// <param name="foc">"Compute file offset" delegate</param>
    public ResourceManager(BinaryReader reader, long offset, long count, Func<ushort, long, long> foc)
    {
        if (count == 0)
        {
            Resources = [];
            return;
        }
        var resources = new List<Resource>();
        reader.BaseStream.Position = offset;
        
        for (var i = 0; i < count; ++i)
        {
            var hdr = ReadType<ResourceHeader>(reader);
            resources.Add(new Resource(hdr, foc(hdr.ObjectNumber, hdr.Offset), _descriptors[hdr.Type]));
        }

        Resources = resources.ToArray();
    }
}