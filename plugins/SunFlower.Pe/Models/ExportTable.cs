using Sunflower.Pe.Headers;

namespace Sunflower.Pe.Models;

public class ExportTable
{
    public PeImageExportDirectory ExportDirectory { get; set; }
    public List<ExportFunction> Functions { get; set; } = [];
}

public class ExportFunction
{
    public string Name { get; set; } = string.Empty;
    public uint Ordinal { get; set; }
    public ulong Address { get; set; }
}